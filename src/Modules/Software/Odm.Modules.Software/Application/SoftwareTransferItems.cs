using Odm.Modules.Software.Domain;
using Odm.SharedKernel.Transfer;

namespace Odm.Modules.Software.Application;

/// <summary>A PSADT version in an export bundle; the ZIP is stored as <see cref="SoftwareTransferPaths.File"/>.</summary>
public sealed record PackageVersionTransferItem(string? Version, string? Notes, string? Sha256, long SizeBytes, DateTimeOffset? UploadedAt);

/// <summary>
/// A package in an export bundle: settings, required packages (by name) and, for PSADT, all versions with their files.
/// Secrets are referenced by name only; their values never leave the instance.
/// </summary>
public sealed record PackageTransferItem(
    string? Name, string? Description, string? Kind, PackageSpecDto? Spec, List<string>? DependsOn,
    List<PackageVersionTransferItem>? Versions);

/// <summary>Entry of a profile: package by name, pinned version by its label.</summary>
public sealed record ProfileItemTransferItem(string? Package, string? VersionPolicy, string? PinnedVersion);

public sealed record ProfileTransferItem(string? Name, string? Description, List<ProfileItemTransferItem>? Items);

public sealed record SoftwareTransferSection(List<PackageTransferItem>? Packages, List<ProfileTransferItem>? Profiles);

public static class SoftwareTransferPaths
{
    public static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static string File(string sha256) => $"files/{sha256}.zip";
}

/// <summary>Comparison of profile entries (package name, version policy, pinned version label), pure.</summary>
public static class ProfileTransferComparison
{
    public sealed record Entry(string Package, VersionPolicy Policy, string? PinnedVersion);

    public static bool Same(IReadOnlyList<Entry> a, IReadOnlyList<Entry> b) =>
        a.Count == b.Count && a.Zip(b).All(p =>
            string.Equals(p.First.Package, p.Second.Package, StringComparison.OrdinalIgnoreCase) &&
            p.First.Policy == p.Second.Policy &&
            (p.First.Policy != VersionPolicy.Pinned || p.First.PinnedVersion == p.Second.PinnedVersion));

    /// <summary>Validates the entries of a bundle profile; returns the parsed entries or an error.</summary>
    public static (IReadOnlyList<Entry> Entries, string? Error) Parse(List<ProfileItemTransferItem>? items, int maxItems)
    {
        var list = items ?? [];
        if (list.Count == 0) return ([], "A profile needs at least one package.");
        if (list.Count > maxItems) return ([], $"A profile may contain at most {maxItems} packages.");

        var entries = new List<Entry>();
        foreach (var item in list)
        {
            var package = item.Package?.Trim() ?? "";
            if (package.Length == 0) return ([], "A profile entry has no package.");

            var policy = VersionPolicy.Latest;
            if (!string.IsNullOrWhiteSpace(item.VersionPolicy) &&
                (!Enum.TryParse(item.VersionPolicy, true, out policy) || !Enum.IsDefined(policy)))
            {
                return ([], "Invalid version policy.");
            }

            if (policy == VersionPolicy.Pinned && string.IsNullOrWhiteSpace(item.PinnedVersion))
            {
                return ([], $"A pinned version is missing for '{package}'.");
            }

            entries.Add(new Entry(package, policy, policy == VersionPolicy.Pinned ? item.PinnedVersion!.Trim() : null));
        }

        if (entries.Select(e => e.Package.ToLowerInvariant()).Distinct().Count() != entries.Count)
        {
            return ([], "Each package may appear only once.");
        }

        return (entries, null);
    }

    public static IReadOnlyList<TransferRef> Requires(IEnumerable<string> packageNames) =>
        packageNames.Select(n => new TransferRef(TransferKinds.Package, n)).ToList();
}
