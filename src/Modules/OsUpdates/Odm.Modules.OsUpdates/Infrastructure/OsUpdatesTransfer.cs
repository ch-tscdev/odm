using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Odm.Modules.OsUpdates.Application;
using Odm.Modules.OsUpdates.Domain;
using Odm.Modules.OsUpdates.Endpoints;
using Odm.SharedKernel.Contracts;
using Odm.SharedKernel.Transfer;

namespace Odm.Modules.OsUpdates.Infrastructure;

/// <summary>
/// Update policies and maintenance windows in export bundles, with their group targets (by group name). Direct device
/// targets are not exported: devices differ between instances. On import the group targets of an object are replaced
/// by those of the bundle; device targets stay.
/// </summary>
internal sealed class OsUpdatesTransfer(OsUpdatesDbContext db, IDeviceDirectory directory) : ITransferSection
{
    public string Section => "osUpdates";

    public int Order => 20;

    public async Task<IReadOnlyList<TransferEntry>> ListAsync(CancellationToken ct)
    {
        var targets = await GroupTargetsAsync(ct);
        var policies = await db.Policies.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var windows = await db.Windows.AsNoTracking().OrderBy(w => w.Name).ToListAsync(ct);
        return policies
            .Select(p => new TransferEntry(TransferKinds.Policy, p.Name, p.Description, Requires(targets, AssignmentScope.Policy, p.Id)))
            .Concat(windows.Select(w => new TransferEntry(TransferKinds.Window, w.Name, null, Requires(targets, AssignmentScope.Window, w.Id))))
            .ToList();
    }

    public async Task<JsonElement?> ExportAsync(IReadOnlySet<string> selectedKeys, ITransferWriter writer, CancellationToken ct)
    {
        var targets = await GroupTargetsAsync(ct);
        var policies = (await db.Policies.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct))
            .Where(p => selectedKeys.Contains(TransferRef.KeyOf(TransferKinds.Policy, p.Name)))
            .Select(p => new PolicyTransferItem(p.Name, p.Description, p.Mode.ToString(), p.Reboot.ToString(),
                GroupNames(targets, AssignmentScope.Policy, p.Id)))
            .ToList();
        var windows = (await db.Windows.AsNoTracking().OrderBy(w => w.Name).ToListAsync(ct))
            .Where(w => selectedKeys.Contains(TransferRef.KeyOf(TransferKinds.Window, w.Name)))
            .Select(w => new WindowTransferItem(w.Name, DayNames(w.Days), w.StartMinutes, w.DurationMinutes, w.TimeZoneId,
                GroupNames(targets, AssignmentScope.Window, w.Id)))
            .ToList();

        return policies.Count == 0 && windows.Count == 0
            ? null
            : JsonSerializer.SerializeToElement(new OsUpdatesTransferSection(policies, windows), TransferBundle.Json);
    }

    public async Task<IReadOnlyList<TransferPreviewEntry>> PreviewAsync(JsonElement section, ITransferReader reader, CancellationToken ct)
    {
        var content = Read(section);
        var targets = await GroupTargetsAsync(ct);
        var policies = TransferPlanner.ByName(await db.Policies.AsNoTracking().ToListAsync(ct), p => p.Name);
        var windows = TransferPlanner.ByName(await db.Windows.AsNoTracking().ToListAsync(ct), w => w.Name);
        return (content.Policies ?? []).Select(p => PreviewPolicy(p, policies, targets))
            .Concat((content.Windows ?? []).Select(w => PreviewWindow(w, windows, targets)))
            .ToList();
    }

    public async Task<IReadOnlyList<TransferResultEntry>> ImportAsync(
        JsonElement section, IReadOnlySet<string> selectedKeys, ITransferReader reader, CancellationToken ct)
    {
        var content = Read(section);
        var results = new List<TransferResultEntry>();
        var targets = await GroupTargetsAsync(ct);
        var groupIds = await directory.GetGroupIdsByNameAsync(ct);
        var policies = TransferPlanner.ByName(await db.Policies.ToListAsync(ct), p => p.Name);
        var windows = TransferPlanner.ByName(await db.Windows.ToListAsync(ct), w => w.Name);

        foreach (var item in content.Policies ?? [])
        {
            var name = item.Name?.Trim() ?? "";
            if (!selectedKeys.Contains(TransferRef.KeyOf(TransferKinds.Policy, name)))
            {
                continue;
            }

            var preview = PreviewPolicy(item, policies, targets);
            if (Settled(preview, results))
            {
                continue;
            }

            PolicyEndpoints.TryParse(ToRequest(item), out var parsedName, out var mode, out var reboot, out _);
            var created = !policies.TryGetValue(name.ToLowerInvariant(), out var policy);
            if (created)
            {
                policy = UpdatePolicy.Create(parsedName, item.Description, mode, reboot);
                db.Policies.Add(policy);
                policies[name.ToLowerInvariant()] = policy;
            }
            else
            {
                policy!.Update(parsedName, item.Description, mode, reboot);
            }

            var missing = await ReplaceGroupTargetsAsync(AssignmentScope.Policy, policy.Id, item.Groups, groupIds, ct);
            results.Add(Result(TransferKinds.Policy, name, created, missing));
        }

        foreach (var item in content.Windows ?? [])
        {
            var name = item.Name?.Trim() ?? "";
            if (!selectedKeys.Contains(TransferRef.KeyOf(TransferKinds.Window, name)))
            {
                continue;
            }

            var preview = PreviewWindow(item, windows, targets);
            if (Settled(preview, results))
            {
                continue;
            }

            WindowEndpoints.TryParse(ToRequest(item), out var parsedName, out var days, out _);
            var created = !windows.TryGetValue(name.ToLowerInvariant(), out var window);
            if (created)
            {
                window = MaintenanceWindow.Create(parsedName, days, item.StartMinutes, item.DurationMinutes, item.TimeZoneId!);
                db.Windows.Add(window);
                windows[name.ToLowerInvariant()] = window;
            }
            else
            {
                window!.Update(parsedName, days, item.StartMinutes, item.DurationMinutes, item.TimeZoneId!);
            }

            var missing = await ReplaceGroupTargetsAsync(AssignmentScope.Window, window.Id, item.Groups, groupIds, ct);
            results.Add(Result(TransferKinds.Window, name, created, missing));
        }

        await db.SaveChangesAsync(ct);
        return results;
    }

    /// <summary>Blocked and unchanged objects are done without changes (result added).</summary>
    private static bool Settled(TransferPreviewEntry preview, List<TransferResultEntry> results)
    {
        if (preview.State == TransferState.Blocked)
        {
            results.Add(new TransferResultEntry(preview.Kind, preview.Name, TransferOutcomes.Failed, preview.Problems[0].Detail));
            return true;
        }

        if (preview.State == TransferState.Unchanged)
        {
            results.Add(new TransferResultEntry(preview.Kind, preview.Name, TransferOutcomes.Unchanged));
            return true;
        }

        return false;
    }

    private static TransferResultEntry Result(string kind, string name, bool created, IReadOnlyList<string> missingGroups) =>
        new(kind, name, created ? TransferOutcomes.Created : TransferOutcomes.Updated,
            missingGroups.Count == 0 ? null : $"Groups not found: {string.Join(", ", missingGroups)}");

    /// <summary>Replaces the group targets; returns the names that do not exist here.</summary>
    private async Task<IReadOnlyList<string>> ReplaceGroupTargetsAsync(
        AssignmentScope scope, Guid parentId, List<string>? names, IReadOnlyDictionary<string, Guid> groupIds, CancellationToken ct)
    {
        var old = await db.Assignments
            .Where(a => a.Scope == scope && a.ParentId == parentId && a.TargetKind == TargetKind.Group)
            .ToListAsync(ct);
        db.Assignments.RemoveRange(old);

        var missing = new List<string>();
        foreach (var name in (names ?? []).Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (groupIds.TryGetValue(name.ToLowerInvariant(), out var groupId))
            {
                db.Assignments.Add(OsAssignment.Create(scope, parentId, TargetKind.Group, groupId));
            }
            else
            {
                missing.Add(name);
            }
        }

        return missing;
    }

    private static TransferPreviewEntry PreviewPolicy(
        PolicyTransferItem item, IReadOnlyDictionary<string, UpdatePolicy> existing, GroupTargets targets)
    {
        var name = item.Name?.Trim() ?? "";
        var requires = RequiredGroups(item.Groups);
        if (!PolicyEndpoints.TryParse(ToRequest(item), out var parsedName, out var mode, out var reboot, out var errors))
        {
            return Blocked(TransferKinds.Policy, name, requires, errors!);
        }

        if (!existing.TryGetValue(name.ToLowerInvariant(), out var policy))
        {
            return new TransferPreviewEntry(TransferKinds.Policy, name, TransferState.New, requires, [], []);
        }

        var changes = new List<TransferNote>();
        if (policy.Name != parsedName) changes.Add(new TransferNote("name", parsedName));
        if (policy.Description != (string.IsNullOrWhiteSpace(item.Description) ? null : item.Description.Trim()))
            changes.Add(new TransferNote("description"));
        if (policy.Mode != mode) changes.Add(new TransferNote("mode"));
        if (policy.Reboot != reboot) changes.Add(new TransferNote("reboot"));
        if (!TransferPlanner.SameNames(GroupNames(targets, AssignmentScope.Policy, policy.Id), item.Groups ?? []))
            changes.Add(new TransferNote("targets"));
        return new TransferPreviewEntry(
            TransferKinds.Policy, name, changes.Count == 0 ? TransferState.Unchanged : TransferState.Changed, requires, changes, []);
    }

    private static TransferPreviewEntry PreviewWindow(
        WindowTransferItem item, IReadOnlyDictionary<string, MaintenanceWindow> existing, GroupTargets targets)
    {
        var name = item.Name?.Trim() ?? "";
        var requires = RequiredGroups(item.Groups);
        if (!WindowEndpoints.TryParse(ToRequest(item), out var parsedName, out var days, out var errors))
        {
            return Blocked(TransferKinds.Window, name, requires, errors!);
        }

        if (!existing.TryGetValue(name.ToLowerInvariant(), out var window))
        {
            return new TransferPreviewEntry(TransferKinds.Window, name, TransferState.New, requires, [], []);
        }

        var changes = new List<TransferNote>();
        if (window.Name != parsedName) changes.Add(new TransferNote("name", parsedName));
        if (window.Days != days || window.StartMinutes != item.StartMinutes || window.DurationMinutes != item.DurationMinutes ||
            window.TimeZoneId != item.TimeZoneId)
            changes.Add(new TransferNote("schedule"));
        if (!TransferPlanner.SameNames(GroupNames(targets, AssignmentScope.Window, window.Id), item.Groups ?? []))
            changes.Add(new TransferNote("targets"));
        return new TransferPreviewEntry(
            TransferKinds.Window, name, changes.Count == 0 ? TransferState.Unchanged : TransferState.Changed, requires, changes, []);
    }

    private static TransferPreviewEntry Blocked(string kind, string name, IReadOnlyList<TransferRef> requires, Dictionary<string, string[]> errors) =>
        new(kind, name, TransferState.Blocked, requires, [], [new TransferNote("invalid", string.Join(" ", errors.SelectMany(e => e.Value)))]);

    private static PolicyRequest ToRequest(PolicyTransferItem item) => new(item.Name, item.Description, item.Mode, item.Reboot);

    private static WindowRequest ToRequest(WindowTransferItem item) =>
        new(item.Name, item.Days, item.StartMinutes, item.DurationMinutes, item.TimeZoneId);

    private static List<TransferRef> RequiredGroups(List<string>? names) =>
        (names ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => new TransferRef(TransferKinds.Group, n.Trim())).ToList();

    private static List<string> DayNames(WeekDays days) =>
        Enum.GetValues<WeekDays>().Where(d => d != WeekDays.None && days.HasFlag(d)).Select(d => d.ToString()).ToList();

    /// <summary>Group targets per policy/window, as group names.</summary>
    private sealed record GroupTargets(IReadOnlyDictionary<(AssignmentScope, Guid), List<string>> Names);

    private async Task<GroupTargets> GroupTargetsAsync(CancellationToken ct)
    {
        var rows = await db.Assignments.AsNoTracking().Where(a => a.TargetKind == TargetKind.Group).ToListAsync(ct);
        var ids = rows.Select(a => Guid.TryParse(a.Target, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToList();
        var names = await directory.GetGroupNamesAsync(ids, ct);
        var result = new Dictionary<(AssignmentScope, Guid), List<string>>();
        foreach (var row in rows)
        {
            if (Guid.TryParse(row.Target, out var id) && names.TryGetValue(id, out var name))
            {
                if (!result.TryGetValue((row.Scope, row.ParentId), out var list))
                {
                    result[(row.Scope, row.ParentId)] = list = [];
                }

                list.Add(name);
            }
        }

        return new GroupTargets(result);
    }

    private static List<string> GroupNames(GroupTargets targets, AssignmentScope scope, Guid parentId) =>
        targets.Names.TryGetValue((scope, parentId), out var names) ? names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList() : [];

    private static List<TransferRef> Requires(GroupTargets targets, AssignmentScope scope, Guid parentId) =>
        GroupNames(targets, scope, parentId).Select(n => new TransferRef(TransferKinds.Group, n)).ToList();

    private static OsUpdatesTransferSection Read(JsonElement section) =>
        section.Deserialize<OsUpdatesTransferSection>(TransferBundle.Json) ?? new OsUpdatesTransferSection([], []);
}
