using Odm.Modules.Devices.Domain;
using Odm.SharedKernel.Transfer;

namespace Odm.Modules.Devices.Application;

/// <summary>A group in an export bundle: its definition (rules), never its members.</summary>
public sealed record GroupTransferItem(
    string? Name, string? Description, string? MatchMode, List<GroupRuleDto>? Rules, bool IsCatchAll = false,
    bool CountsForCatchAll = true)
{
    public static GroupTransferItem From(DeviceGroup g) => new(
        g.Name, g.Description, g.MatchMode.ToString(),
        g.Rules.Select(r => new GroupRuleDto(r.Field.ToString(), r.Operator.ToString(), r.Value)).ToList(),
        g.IsCatchAll, g.CountsForCatchAll);

    public GroupRequest ToRequest() => new(Name, Description, MatchMode, Rules, IsCatchAll, CountsForCatchAll);
}

public sealed record GroupsTransferSection(List<GroupTransferItem>? Groups);

public static class GroupTransferComparison
{
    /// <summary>Differences between a group on this instance and the validated group of a bundle.</summary>
    public static IReadOnlyList<TransferNote> Changes(DeviceGroup existing, GroupInput incoming)
    {
        var changes = new List<TransferNote>();
        if (existing.Name != incoming.Name) changes.Add(new TransferNote("name", incoming.Name));
        if (existing.Description != (string.IsNullOrWhiteSpace(incoming.Description) ? null : incoming.Description.Trim()))
            changes.Add(new TransferNote("description"));
        if (existing.MatchMode != incoming.MatchMode) changes.Add(new TransferNote("matchMode"));
        if (existing.IsCatchAll != incoming.IsCatchAll || existing.CountsForCatchAll != incoming.CountsForCatchAll)
            changes.Add(new TransferNote("catchAll"));

        var same = existing.Rules.Count == incoming.Rules.Count &&
                   existing.Rules.Zip(incoming.Rules).All(p =>
                       p.First.Field == p.Second.Field && p.First.Operator == p.Second.Operator && p.First.Value == p.Second.Value);
        if (!same) changes.Add(new TransferNote("rules"));
        return changes;
    }
}
