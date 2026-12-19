using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Odm.Modules.Devices.Application;
using Odm.Modules.Devices.Domain;
using Odm.SharedKernel.Transfer;

namespace Odm.Modules.Devices.Infrastructure;

/// <summary>Groups in export bundles. Matched by name; the members follow from the rules on the target instance.</summary>
internal sealed class GroupTransfer(DevicesDbContext db) : ITransferSection
{
    public string Section => "devices";

    public int Order => 0;

    public async Task<IReadOnlyList<TransferEntry>> ListAsync(CancellationToken ct) =>
        (await db.Groups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(ct))
        .Select(g => new TransferEntry(TransferKinds.Group, g.Name, g.Description, []))
        .ToList();

    public async Task<JsonElement?> ExportAsync(IReadOnlySet<string> selectedKeys, ITransferWriter writer, CancellationToken ct)
    {
        var groups = (await db.Groups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(ct))
            .Where(g => selectedKeys.Contains(TransferRef.KeyOf(TransferKinds.Group, g.Name)))
            .Select(GroupTransferItem.From)
            .ToList();
        return groups.Count == 0
            ? null
            : JsonSerializer.SerializeToElement(new GroupsTransferSection(groups), TransferBundle.Json);
    }

    public async Task<IReadOnlyList<TransferPreviewEntry>> PreviewAsync(JsonElement section, ITransferReader reader, CancellationToken ct)
    {
        var existing = await ExistingAsync(ct);
        return Read(section).Select(item => Preview(item, existing)).ToList();
    }

    public async Task<IReadOnlyList<TransferResultEntry>> ImportAsync(
        JsonElement section, IReadOnlySet<string> selectedKeys, ITransferReader reader, CancellationToken ct)
    {
        var results = new List<TransferResultEntry>();
        var existing = await ExistingAsync(ct, tracking: true);
        foreach (var item in Read(section))
        {
            var name = item.Name?.Trim() ?? "";
            if (!selectedKeys.Contains(TransferRef.KeyOf(TransferKinds.Group, name)))
            {
                continue;
            }

            var preview = Preview(item, existing);
            if (preview.State == TransferState.Blocked)
            {
                results.Add(new TransferResultEntry(TransferKinds.Group, name, TransferOutcomes.Failed, preview.Problems[0].Detail));
                continue;
            }

            if (preview.State == TransferState.Unchanged)
            {
                results.Add(new TransferResultEntry(TransferKinds.Group, name, TransferOutcomes.Unchanged));
                continue;
            }

            GroupRequestParser.TryParse(item.ToRequest(), requireName: true, out var input, out _);
            if (existing.TryGetValue(name.ToLowerInvariant(), out var group))
            {
                group.Update(input!.Name, input.Description, input.MatchMode, input.Rules, input.IsCatchAll, input.CountsForCatchAll);
                results.Add(new TransferResultEntry(TransferKinds.Group, name, TransferOutcomes.Updated));
            }
            else
            {
                var created = DeviceGroup.Create(
                    input!.Name, input.Description, input.MatchMode, input.Rules, input.IsCatchAll, input.CountsForCatchAll);
                db.Groups.Add(created);
                existing[name.ToLowerInvariant()] = created;
                results.Add(new TransferResultEntry(TransferKinds.Group, name, TransferOutcomes.Created));
            }
        }

        await db.SaveChangesAsync(ct);
        return results;
    }

    private static TransferPreviewEntry Preview(GroupTransferItem item, IReadOnlyDictionary<string, DeviceGroup> existing)
    {
        var name = item.Name?.Trim() ?? "";
        if (!GroupRequestParser.TryParse(item.ToRequest(), requireName: true, out var input, out var errors))
        {
            return new TransferPreviewEntry(TransferKinds.Group, name, TransferState.Blocked, [], [],
                [new TransferNote("invalid", string.Join(" ", errors.SelectMany(e => e.Value)))]);
        }

        if (!existing.TryGetValue(name.ToLowerInvariant(), out var group))
        {
            return new TransferPreviewEntry(TransferKinds.Group, name, TransferState.New, [], [], []);
        }

        var changes = GroupTransferComparison.Changes(group, input!);
        return new TransferPreviewEntry(
            TransferKinds.Group, name, changes.Count == 0 ? TransferState.Unchanged : TransferState.Changed, [], changes, []);
    }

    private async Task<Dictionary<string, DeviceGroup>> ExistingAsync(CancellationToken ct, bool tracking = false)
    {
        var query = tracking ? db.Groups : db.Groups.AsNoTracking();
        return TransferPlanner.ByName(await query.ToListAsync(ct), g => g.Name);
    }

    private static List<GroupTransferItem> Read(JsonElement section) =>
        section.Deserialize<GroupsTransferSection>(TransferBundle.Json)?.Groups ?? [];
}
