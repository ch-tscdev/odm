namespace Odm.Modules.OsUpdates.Application;

/// <summary>An update policy in an export bundle; Groups are the names of the groups it is assigned to.</summary>
public sealed record PolicyTransferItem(string? Name, string? Description, string? Mode, string? Reboot, List<string>? Groups);

/// <summary>A maintenance window in an export bundle; Groups are the names of the groups it is assigned to.</summary>
public sealed record WindowTransferItem(
    string? Name, List<string>? Days, int StartMinutes, int DurationMinutes, string? TimeZoneId, List<string>? Groups);

public sealed record OsUpdatesTransferSection(List<PolicyTransferItem>? Policies, List<WindowTransferItem>? Windows);
