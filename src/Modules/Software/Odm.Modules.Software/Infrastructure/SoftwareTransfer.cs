using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Odm.Modules.Software.Application;
using Odm.Modules.Software.Domain;
using Odm.Modules.Software.Endpoints;
using Odm.SharedKernel.Transfer;

namespace Odm.Modules.Software.Infrastructure;

/// <summary>
/// Packages (settings, dependencies, PSADT versions with their files) and profiles in export bundles. Matched by name.
/// Assignments and installation state are not part of a bundle: they belong to the instance.
/// </summary>
internal sealed class SoftwareTransfer(
    SoftwareDbContext db,
    IPackageStorage storage,
    DeploymentTrigger trigger,
    IOptions<SoftwareOptions> options,
    ILogger<SoftwareTransfer> logger) : ITransferSection
{
    public string Section => "software";

    public int Order => 10;

    private long MaxPackageBytes => Math.Max(1, options.Value.MaxPackageMegabytes) * 1024L * 1024;

    public async Task<IReadOnlyList<TransferEntry>> ListAsync(CancellationToken ct)
    {
        var state = await LoadAsync(tracking: false, ct);
        var packages = state.Packages.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p => new TransferEntry(TransferKinds.Package, p.Name, p.Description,
                state.DependencyNames(p.Id).Select(n => new TransferRef(TransferKinds.Package, n)).ToList()));
        var profiles = state.Profiles.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p => new TransferEntry(TransferKinds.Profile, p.Name, p.Description,
                ProfileTransferComparison.Requires(state.ProfileEntries(p.Id).Select(e => e.Package))));
        return packages.Concat(profiles).ToList();
    }

    public async Task<JsonElement?> ExportAsync(IReadOnlySet<string> selectedKeys, ITransferWriter writer, CancellationToken ct)
    {
        var state = await LoadAsync(tracking: false, ct);
        var packages = new List<PackageTransferItem>();
        foreach (var package in state.Packages.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!selectedKeys.Contains(TransferRef.KeyOf(TransferKinds.Package, package.Name)))
            {
                continue;
            }

            List<PackageVersionTransferItem>? versions = null;
            if (package.Kind == PackageKind.Psadt)
            {
                versions = [];
                foreach (var version in state.VersionsOf(package.Id).Where(v => v.ObjectKey is not null && SoftwareTransferPaths.IsSha256(v.Sha256)))
                {
                    var key = version.ObjectKey!;
                    await writer.AddFileAsync(SoftwareTransferPaths.File(version.Sha256!), c => storage.OpenReadAsync(key, c), ct);
                    versions.Add(new PackageVersionTransferItem(version.Version, version.Notes, version.Sha256, version.SizeBytes, version.UploadedAt));
                }
            }

            packages.Add(new PackageTransferItem(package.Name, package.Description, package.Kind.ToString(),
                PackageEndpoints.ToDto(package.Spec), state.DependencyNames(package.Id), versions));
        }

        var profiles = state.Profiles.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Where(p => selectedKeys.Contains(TransferRef.KeyOf(TransferKinds.Profile, p.Name)))
            .Select(p => new ProfileTransferItem(p.Name, p.Description, state.ProfileEntries(p.Id)
                .Select(e => new ProfileItemTransferItem(e.Package, e.Policy.ToString(), e.PinnedVersion)).ToList()))
            .ToList();

        return packages.Count == 0 && profiles.Count == 0
            ? null
            : JsonSerializer.SerializeToElement(new SoftwareTransferSection(packages, profiles), TransferBundle.Json);
    }

    public async Task<IReadOnlyList<TransferPreviewEntry>> PreviewAsync(JsonElement section, ITransferReader reader, CancellationToken ct)
    {
        var content = Read(section);
        var state = await LoadAsync(tracking: false, ct);
        var bundleVersions = BundleVersions(content);
        return (content.Packages ?? []).Select(p => PreviewPackage(p, state, reader).Entry)
            .Concat((content.Profiles ?? []).Select(p => PreviewProfile(p, state, bundleVersions)))
            .ToList();
    }

    public async Task<IReadOnlyList<TransferResultEntry>> ImportAsync(
        JsonElement section, IReadOnlySet<string> selectedKeys, ITransferReader reader, CancellationToken ct)
    {
        var content = Read(section);
        var results = new List<TransferResultEntry>();
        var state = await LoadAsync(tracking: true, ct);
        var bundleVersions = BundleVersions(content);
        var imported = new List<(PackageTransferItem Item, SoftwarePackage Package, int Index)>();

        // 1. Packages: create or update settings (repo packages get a new revision when the settings change).
        foreach (var item in content.Packages ?? [])
        {
            var name = item.Name?.Trim() ?? "";
            if (!selectedKeys.Contains(TransferRef.KeyOf(TransferKinds.Package, name)))
            {
                continue;
            }

            var preview = PreviewPackage(item, state, reader);
            if (preview.Entry.State == TransferState.Blocked)
            {
                results.Add(new TransferResultEntry(TransferKinds.Package, name, TransferOutcomes.Failed, Describe(preview.Entry.Problems[0])));
                continue;
            }

            if (preview.Entry.State == TransferState.Unchanged)
            {
                results.Add(new TransferResultEntry(TransferKinds.Package, name, TransferOutcomes.Unchanged));
                continue;
            }

            var spec = preview.Spec!;
            if (state.Packages.TryGetValue(name.ToLowerInvariant(), out var package))
            {
                if (package.Name != name)
                {
                    package.Rename(name);
                }

                var changed = package.Spec.ToJson() != spec.ToJson();
                package.Update(item.Description, spec);
                if (changed && package.Kind.HasRevisions())
                {
                    var count = state.VersionsOf(package.Id).Count;
                    db.Versions.Add(PackageVersion.CreateRevision(package.Id, PackageEndpoints.RevisionLabel(spec, count + 1), spec));
                }

                results.Add(new TransferResultEntry(TransferKinds.Package, name, TransferOutcomes.Updated));
            }
            else
            {
                package = SoftwarePackage.Create(name, item.Description, preview.Kind, spec);
                db.Packages.Add(package);
                state.Packages[name.ToLowerInvariant()] = package;
                if (package.Kind.HasRevisions())
                {
                    db.Versions.Add(PackageVersion.CreateRevision(package.Id, PackageEndpoints.RevisionLabel(spec, 1), spec));
                }

                results.Add(new TransferResultEntry(TransferKinds.Package, name, TransferOutcomes.Created));
            }

            imported.Add((item, package, results.Count - 1));
        }

        await db.SaveChangesAsync(ct);

        // 2. Dependencies by name, now that all imported packages exist.
        var packageIds = state.Packages.Values.Select(p => p.Id).ToHashSet();
        foreach (var (item, package, index) in imported)
        {
            var (ids, missing) = Resolve(item.DependsOn, state);
            var edges = (await db.Dependencies.AsNoTracking().Where(d => d.PackageId != package.Id)
                    .Select(d => new { d.PackageId, d.DependsOnId }).ToListAsync(ct))
                .ToLookup(d => d.PackageId, d => d.DependsOnId);
            var error = DependencyRules.Validate(package.Id, ids, packageIds, edges);
            if (error is not null)
            {
                results[index] = results[index] with { Outcome = TransferOutcomes.Failed, Message = $"Dependencies: {error}" };
                continue;
            }

            await db.Dependencies.Where(d => d.PackageId == package.Id).ExecuteDeleteAsync(ct);
            db.Dependencies.AddRange(ids.Select(d => PackageDependency.Create(package.Id, d)));
            await db.SaveChangesAsync(ct);
            if (missing.Count > 0)
            {
                results[index] = results[index] with { Message = $"Required packages not found: {string.Join(", ", missing)}" };
            }
        }

        // 3. PSADT versions that this instance does not have yet (checksum and ZIP checked again).
        foreach (var (item, package, index) in imported.Where(i => i.Package.Kind == PackageKind.Psadt))
        {
            var known = state.VersionsOf(package.Id).Select(v => v.Version).ToHashSet(StringComparer.Ordinal);
            foreach (var version in (item.Versions ?? []).Where(v => !known.Contains(v.Version?.Trim() ?? "")))
            {
                var error = await ImportVersionAsync(package, version, reader, ct);
                if (error is not null)
                {
                    results[index] = results[index] with
                    {
                        Outcome = TransferOutcomes.Failed,
                        Message = $"Version {version.Version}: {error}"
                    };
                    break;
                }
            }
        }

        // 4. Profiles (packages and pinned versions by name/label on this instance).
        state = await LoadAsync(tracking: true, ct);
        foreach (var item in content.Profiles ?? [])
        {
            var name = item.Name?.Trim() ?? "";
            if (!selectedKeys.Contains(TransferRef.KeyOf(TransferKinds.Profile, name)))
            {
                continue;
            }

            var preview = PreviewProfile(item, state, bundleVersions);
            if (preview.State == TransferState.Blocked)
            {
                results.Add(new TransferResultEntry(TransferKinds.Profile, name, TransferOutcomes.Failed, Describe(preview.Problems[0])));
                continue;
            }

            if (preview.State == TransferState.Unchanged)
            {
                results.Add(new TransferResultEntry(TransferKinds.Profile, name, TransferOutcomes.Unchanged));
                continue;
            }

            results.Add(await ImportProfileAsync(item, name, state, ct));
        }

        trigger.Request();
        return results;
    }

    private async Task<TransferResultEntry> ImportProfileAsync(ProfileTransferItem item, string name, State state, CancellationToken ct)
    {
        var (entries, _) = ProfileTransferComparison.Parse(item.Items, ProfileEndpoints.MaxItems);
        var created = !state.Profiles.TryGetValue(name.ToLowerInvariant(), out var profile);
        profile ??= SoftwareProfile.Create(name, item.Description);

        var items = new List<ProfileItem>();
        foreach (var (entry, position) in entries.Select((e, i) => (e, i)))
        {
            if (!state.Packages.TryGetValue(entry.Package.ToLowerInvariant(), out var package))
            {
                return new TransferResultEntry(TransferKinds.Profile, name, TransferOutcomes.Failed, $"Package '{entry.Package}' not found.");
            }

            var policy = package.Kind.HasRevisions() ? VersionPolicy.Latest : entry.Policy;
            Guid? pinned = null;
            if (policy == VersionPolicy.Pinned)
            {
                pinned = state.VersionsOf(package.Id).FirstOrDefault(v => v.Version == entry.PinnedVersion)?.Id;
                if (pinned is null)
                {
                    return new TransferResultEntry(TransferKinds.Profile, name, TransferOutcomes.Failed,
                        $"Version '{entry.PinnedVersion}' of '{entry.Package}' not found.");
                }
            }

            items.Add(ProfileItem.Create(profile.Id, package.Id, position, policy, pinned));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (created)
        {
            db.Profiles.Add(profile);
        }
        else
        {
            if (profile.Name != name)
            {
                profile.Rename(name);
            }

            profile.Update(item.Description);
            await db.ProfileItems.Where(i => i.ProfileId == profile.Id).ExecuteDeleteAsync(ct);
        }

        db.ProfileItems.AddRange(items);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        state.Profiles[name.ToLowerInvariant()] = profile;
        return new TransferResultEntry(TransferKinds.Profile, name, created ? TransferOutcomes.Created : TransferOutcomes.Updated);
    }

    /// <summary>Copies one PSADT version from the bundle to the storage; returns an error or null.</summary>
    private async Task<string?> ImportVersionAsync(
        SoftwarePackage package, PackageVersionTransferItem version, ITransferReader reader, CancellationToken ct)
    {
        var label = version.Version?.Trim() ?? "";
        var temp = Path.GetTempFileName();
        try
        {
            await reader.CopyFileAsync(SoftwareTransferPaths.File(version.Sha256!), temp, MaxPackageBytes, ct);
            string sha256;
            await using (var stream = File.OpenRead(temp))
            {
                sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
            }

            if (sha256 != version.Sha256)
            {
                return "The file does not match its checksum.";
            }

            var zipError = PsadtZip.Validate(temp, package.Spec.IsLinuxPlatform);
            if (zipError is not null)
            {
                return zipError;
            }

            var versionId = Guid.CreateVersion7();
            var key = $"packages/{package.Id:N}/{versionId:N}.zip";
            await storage.PutFileAsync(key, temp, ct);
            try
            {
                db.Versions.Add(PackageVersion.Create(
                    versionId, package.Id, label, key, new FileInfo(temp).Length, sha256, version.Notes, version.UploadedAt));
                await db.SaveChangesAsync(ct);
                return null;
            }
            catch
            {
                await storage.DeleteAsync(key, CancellationToken.None); // leave no orphaned object behind
                throw;
            }
        }
        catch (InvalidDataException ex)
        {
            return ex.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not DbUpdateException)
        {
            logger.LogWarning(ex, "Version {Version} of {Package} could not be imported.", label, package.Name);
            return "The file could not be stored.";
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private sealed record PackagePreview(TransferPreviewEntry Entry, PackageKind Kind, PackageSpec? Spec);

    private static PackagePreview PreviewPackage(PackageTransferItem item, State state, ITransferReader reader)
    {
        var name = item.Name?.Trim() ?? "";
        var requires = (item.DependsOn ?? []).Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => new TransferRef(TransferKinds.Package, n.Trim())).ToList();

        PackagePreview Blocked(string code, string? detail, PackageKind kind = PackageKind.Psadt) =>
            new(new TransferPreviewEntry(TransferKinds.Package, name, TransferState.Blocked, requires, [], [new TransferNote(code, detail)]), kind, null);

        if (name.Length is 0 or > 128 || item.Description is { Length: > 1024 })
        {
            return Blocked("invalid", "Name is required (at most 128 characters), description at most 1024 characters.");
        }

        if (!Enum.TryParse<PackageKind>(item.Kind, true, out var kind) || !Enum.IsDefined(kind))
        {
            return Blocked("invalid", $"Unknown package kind '{item.Kind}'.");
        }

        var dto = item.Spec ?? new PackageSpecDto(null, null, null, null, null, null, false, null);
        var missingSecrets = SecretReferences
            .Extract($"{dto.Arguments}\n{dto.Environment}\n{dto.InstallScript}\n{dto.UninstallScript}\n{dto.DetectScript}")
            .Where(s => !state.Secrets.Contains(s))
            .ToList();
        if (missingSecrets.Count > 0)
        {
            return Blocked("missingSecret", string.Join(", ", missingSecrets), kind);
        }

        if (!PackageSpecValidator.TryValidate(kind, dto, state.Secrets, out var spec, out var errors))
        {
            return Blocked("invalid", string.Join(" ", errors.SelectMany(e => e.Value)), kind);
        }

        List<PackageVersionTransferItem> versions = kind == PackageKind.Psadt ? item.Versions ?? [] : [];
        foreach (var version in versions)
        {
            if (!PackageEndpoints.VersionPattern().IsMatch(version.Version?.Trim() ?? "") || !SoftwareTransferPaths.IsSha256(version.Sha256))
            {
                return Blocked("invalid", $"Invalid version entry '{version.Version}'.", kind);
            }

            if (!reader.HasFile(SoftwareTransferPaths.File(version.Sha256!)))
            {
                return Blocked("fileMissing", version.Version, kind);
            }
        }

        if (!state.Packages.TryGetValue(name.ToLowerInvariant(), out var existing))
        {
            return new PackagePreview(
                new TransferPreviewEntry(TransferKinds.Package, name, TransferState.New, requires,
                    versions.Count > 0 ? new List<TransferNote> { new("versions", versions.Count.ToString()) } : new List<TransferNote>(), []),
                kind, spec);
        }

        if (existing.Kind != kind)
        {
            return Blocked("kindMismatch", existing.Kind.ToString(), kind);
        }

        if (kind.HasPlatformSetting() && existing.Spec.IsLinuxPlatform != spec.IsLinuxPlatform)
        {
            return Blocked("platformMismatch", existing.Spec.IsLinuxPlatform ? "Linux" : "Windows", kind);
        }

        var have = state.VersionsOf(existing.Id).GroupBy(v => v.Version, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Sha256, StringComparer.Ordinal);
        var newVersions = 0;
        foreach (var version in versions)
        {
            if (have.TryGetValue(version.Version!.Trim(), out var sha))
            {
                if (sha != version.Sha256)
                {
                    return Blocked("versionConflict", version.Version, kind);
                }
            }
            else
            {
                newVersions++;
            }
        }

        var changes = new List<TransferNote>();
        if (existing.Name != name) changes.Add(new TransferNote("name", name));
        if (existing.Description != (string.IsNullOrWhiteSpace(item.Description) ? null : item.Description.Trim()))
            changes.Add(new TransferNote("description"));
        if (existing.Spec.ToJson() != spec.ToJson()) changes.Add(new TransferNote("settings"));
        if (!TransferPlanner.SameNames(state.DependencyNames(existing.Id), requires.Select(r => r.Name)))
            changes.Add(new TransferNote("dependencies"));
        if (newVersions > 0) changes.Add(new TransferNote("versions", newVersions.ToString()));

        return new PackagePreview(
            new TransferPreviewEntry(TransferKinds.Package, name, changes.Count == 0 ? TransferState.Unchanged : TransferState.Changed,
                requires, changes, []),
            kind, spec);
    }

    private static TransferPreviewEntry PreviewProfile(
        ProfileTransferItem item, State state, IReadOnlyDictionary<string, HashSet<string>> bundleVersions)
    {
        var name = item.Name?.Trim() ?? "";
        var (entries, error) = ProfileTransferComparison.Parse(item.Items, ProfileEndpoints.MaxItems);
        var requires = ProfileTransferComparison.Requires(entries.Select(e => e.Package));
        if (name.Length is 0 or > 128 || item.Description is { Length: > 1024 })
        {
            error = "Name is required (at most 128 characters), description at most 1024 characters.";
        }

        if (error is not null)
        {
            return new TransferPreviewEntry(TransferKinds.Profile, name, TransferState.Blocked, requires, [], [new TransferNote("invalid", error)]);
        }

        // A pinned version must exist here or come with the bundle.
        foreach (var entry in entries.Where(e => e.Policy == VersionPolicy.Pinned))
        {
            var here = state.Packages.TryGetValue(entry.Package.ToLowerInvariant(), out var package) &&
                       state.VersionsOf(package.Id).Any(v => v.Version == entry.PinnedVersion);
            var inBundle = bundleVersions.TryGetValue(entry.Package.ToLowerInvariant(), out var labels) && labels.Contains(entry.PinnedVersion!);
            if (!here && !inBundle)
            {
                return new TransferPreviewEntry(TransferKinds.Profile, name, TransferState.Blocked, requires, [],
                    [new TransferNote("versionMissing", $"{entry.Package} {entry.PinnedVersion}")]);
            }
        }

        if (!state.Profiles.TryGetValue(name.ToLowerInvariant(), out var profile))
        {
            return new TransferPreviewEntry(TransferKinds.Profile, name, TransferState.New, requires, [], []);
        }

        var changes = new List<TransferNote>();
        if (profile.Name != name) changes.Add(new TransferNote("name", name));
        if (profile.Description != (string.IsNullOrWhiteSpace(item.Description) ? null : item.Description.Trim()))
            changes.Add(new TransferNote("description"));
        if (!ProfileTransferComparison.Same(state.ProfileEntries(profile.Id), entries)) changes.Add(new TransferNote("items"));
        return new TransferPreviewEntry(
            TransferKinds.Profile, name, changes.Count == 0 ? TransferState.Unchanged : TransferState.Changed, requires, changes, []);
    }

    private static (List<Guid> Ids, List<string> Missing) Resolve(List<string>? names, State state)
    {
        var ids = new List<Guid>();
        var missing = new List<string>();
        foreach (var name in (names ?? []).Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (state.Packages.TryGetValue(name.ToLowerInvariant(), out var package)) ids.Add(package.Id);
            else missing.Add(name);
        }

        return (ids, missing);
    }

    /// <summary>PSADT version labels per package (lower-case name) that the bundle brings along.</summary>
    private static Dictionary<string, HashSet<string>> BundleVersions(SoftwareTransferSection content) =>
        TransferPlanner.ByName(content.Packages ?? [], p => p.Name ?? "")
            .ToDictionary(p => p.Key, p => (p.Value.Versions ?? []).Select(v => v.Version?.Trim() ?? "").ToHashSet(StringComparer.Ordinal));

    private static string Describe(TransferNote note) => note.Detail is null ? note.Code : $"{note.Code}: {note.Detail}";

    private static SoftwareTransferSection Read(JsonElement section) =>
        section.Deserialize<SoftwareTransferSection>(TransferBundle.Json) ?? new SoftwareTransferSection([], []);

    /// <summary>Everything the section compares against, loaded once.</summary>
    private sealed class State
    {
        public required Dictionary<string, SoftwarePackage> Packages { get; init; }
        public required Dictionary<string, SoftwareProfile> Profiles { get; init; }
        public required List<PackageVersion> Versions { get; init; }
        public required List<PackageDependency> Dependencies { get; init; }
        public required List<ProfileItem> ProfileItems { get; init; }
        public required HashSet<string> Secrets { get; init; }

        public List<PackageVersion> VersionsOf(Guid packageId) =>
            Versions.Where(v => v.PackageId == packageId).OrderBy(v => v.UploadedAt).ToList();

        public List<string> DependencyNames(Guid packageId)
        {
            var names = Packages.Values.ToDictionary(p => p.Id, p => p.Name);
            return Dependencies.Where(d => d.PackageId == packageId && names.ContainsKey(d.DependsOnId))
                .Select(d => names[d.DependsOnId]).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public List<ProfileTransferComparison.Entry> ProfileEntries(Guid profileId)
        {
            var packages = Packages.Values.ToDictionary(p => p.Id);
            var labels = Versions.ToDictionary(v => v.Id, v => v.Version);
            return ProfileItems.Where(i => i.ProfileId == profileId && packages.ContainsKey(i.PackageId))
                .OrderBy(i => i.Position)
                .Select(i => new ProfileTransferComparison.Entry(
                    packages[i.PackageId].Name, i.VersionPolicy,
                    i.PinnedVersionId is { } pinned && labels.TryGetValue(pinned, out var label) ? label : null))
                .ToList();
        }
    }

    private async Task<State> LoadAsync(bool tracking, CancellationToken ct)
    {
        var packages = tracking ? await db.Packages.ToListAsync(ct) : await db.Packages.AsNoTracking().ToListAsync(ct);
        var profiles = tracking ? await db.Profiles.ToListAsync(ct) : await db.Profiles.AsNoTracking().ToListAsync(ct);
        return new State
        {
            Packages = TransferPlanner.ByName(packages, p => p.Name),
            Profiles = TransferPlanner.ByName(profiles, p => p.Name),
            Versions = await db.Versions.AsNoTracking().ToListAsync(ct),
            Dependencies = await db.Dependencies.AsNoTracking().ToListAsync(ct),
            ProfileItems = await db.ProfileItems.AsNoTracking().ToListAsync(ct),
            Secrets = await PackageEndpoints.KnownSecretsAsync(db, ct)
        };
    }
}
