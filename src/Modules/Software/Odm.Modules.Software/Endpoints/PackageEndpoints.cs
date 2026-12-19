using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odm.Modules.Software.Application;
using Odm.Modules.Software.Domain;
using Odm.Modules.Software.Infrastructure;
using Odm.SharedKernel;

namespace Odm.Modules.Software.Endpoints;

internal static partial class PackageEndpoints
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,63}$")]
    internal static partial Regex VersionPattern();

    /// <summary>Validates the requested direct dependencies of a package (null = none).</summary>
    private static async Task<(List<Guid> Ids, string? Error)> CheckDependenciesAsync(
        SoftwareDbContext db, Guid packageId, List<Guid>? requested, CancellationToken ct)
    {
        var ids = (requested ?? []).Distinct().ToList();
        if (ids.Count == 0)
        {
            return (ids, null);
        }

        var existing = (await db.Packages.AsNoTracking().Select(p => p.Id).ToListAsync(ct)).ToHashSet();
        var edges = (await db.Dependencies.AsNoTracking()
                .Where(d => d.PackageId != packageId)
                .Select(d => new { d.PackageId, d.DependsOnId })
                .ToListAsync(ct))
            .ToLookup(d => d.PackageId, d => d.DependsOnId);
        return (ids, DependencyRules.Validate(packageId, ids, existing, edges));
    }

    public static void Map(IEndpointRouteBuilder endpoints, long maxPackageBytes)
    {
        var group = endpoints.MapGroup("/software/packages").WithTags("Software").RequireAuthorization();

        group.MapGet("/", async (SoftwareDbContext db, CancellationToken ct) =>
        {
            var packages = await db.Packages.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
            var versions = await db.Versions.AsNoTracking()
                .Select(v => new { v.PackageId, v.Version, v.SpecSnapshot, v.UploadedAt })
                .ToListAsync(ct);

            var result = packages.Select(p =>
            {
                var own = versions.Where(v => v.PackageId == p.Id).OrderByDescending(v => v.UploadedAt).ToList();
                return new PackageDto(p.Id, p.Name, p.Description, p.Kind.ToString(), p.CreatedAt,
                    own.FirstOrDefault() is { } latest ? VersionLabels.Display(latest.Version, latest.SpecSnapshot) : null,
                    own.Count, ToDto(p.Spec));
            });
            return Results.Ok(result);
        });

        group.MapGet("/{id:guid}", async (Guid id, SoftwareDbContext db, CancellationToken ct) =>
        {
            var package = await db.Packages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
            if (package is null)
            {
                return Results.NotFound();
            }

            var versions = await db.Versions.AsNoTracking()
                .Where(v => v.PackageId == id)
                .OrderByDescending(v => v.UploadedAt)
                .ToListAsync(ct);

            var required = await (from d in db.Dependencies.AsNoTracking()
                                  join p in db.Packages.AsNoTracking() on d.DependsOnId equals p.Id
                                  where d.PackageId == id
                                  orderby p.Name
                                  select new PackageRefDto(p.Id, p.Name)).ToListAsync(ct);

            return Results.Ok(new PackageDetailDto(
                package.Id, package.Name, package.Description, package.Kind.ToString(), package.CreatedAt,
                ToDto(package.Spec),
                versions.Select(v => new VersionDto(v.Id, v.Version, v.SizeBytes, v.Sha256, v.Notes, v.UploadedAt)).ToList(),
                required));
        });

        group.MapPost("/", async (CreatePackageRequest request, SoftwareDbContext db, CancellationToken ct) =>
            {
                var name = request.Name?.Trim() ?? "";
                if (name.Length is 0 or > 128 || request.Description is { Length: > 1024 })
                {
                    return Invalid("name", "Name is required (at most 128 characters), description at most 1024 characters.");
                }

                if (!Enum.TryParse<PackageKind>(request.Kind ?? nameof(PackageKind.Psadt), true, out var kind) || !Enum.IsDefined(kind))
                {
                    return Invalid("kind", "Unknown package kind.");
                }

                var secrets = await KnownSecretsAsync(db, ct);
                if (!PackageSpecValidator.TryValidate(kind, request.Spec, secrets, out var spec, out var errors))
                {
                    return Results.ValidationProblem(errors);
                }

                var lowered = name.ToLower();
                if (await db.Packages.AnyAsync(p => p.Name.ToLower() == lowered, ct))
                {
                    return Results.Conflict();
                }

                var package = SoftwarePackage.Create(name, request.Description, kind, spec);
                var (dependencyIds, dependencyError) = await CheckDependenciesAsync(db, package.Id, request.DependsOn, ct);
                if (dependencyError is not null)
                {
                    return Invalid("dependsOn", dependencyError);
                }

                db.Packages.Add(package);
                db.Dependencies.AddRange(dependencyIds.Select(d => PackageDependency.Create(package.Id, d)));

                // Repo packages have no file: the first revision makes them directly assignable.
                if (kind.HasRevisions())
                {
                    db.Versions.Add(PackageVersion.CreateRevision(package.Id, RevisionLabel(spec, 1), spec));
                }

                await db.SaveChangesAsync(ct);
                return Results.Created($"/api/software/packages/{package.Id}",
                    new PackageDto(package.Id, package.Name, package.Description, package.Kind.ToString(), package.CreatedAt,
                        null, 0, ToDto(spec)));
            })
            .RequireAuthorization(Policies.Operator);

        // Change description and settings. For repo packages this creates a new revision,
        // so that all assigned devices are reconciled to the new configuration.
        group.MapPut("/{id:guid}", async (
                Guid id, UpdatePackageRequest request, SoftwareDbContext db, DeploymentTrigger trigger, CancellationToken ct) =>
            {
                if (request.Description is { Length: > 1024 })
                {
                    return Invalid("description", "At most 1024 characters.");
                }

                var package = await db.Packages.SingleOrDefaultAsync(p => p.Id == id, ct);
                if (package is null)
                {
                    return Results.NotFound();
                }

                var newName = request.Name?.Trim();
                if (newName is not null && newName != package.Name)
                {
                    if (newName.Length is 0 or > 128)
                    {
                        return Invalid("name", "Name is required (at most 128 characters).");
                    }

                    var lowered = newName.ToLower();
                    if (await db.Packages.AnyAsync(p => p.Id != id && p.Name.ToLower() == lowered, ct))
                    {
                        return Results.Conflict();
                    }

                    package.Rename(newName);
                }

                var secrets = await KnownSecretsAsync(db, ct);
                if (!PackageSpecValidator.TryValidate(package.Kind, request.Spec, secrets, out var spec, out var errors))
                {
                    return Results.ValidationProblem(errors);
                }

                if (package.Kind.HasPlatformSetting())
                {
                    // The platform cannot be changed afterwards: PSADT versions and scripts are written for one platform.
                    spec = spec with { Platform = package.Spec.Platform };
                }

                if (request.DependsOn is not null)
                {
                    var (dependencyIds, dependencyError) = await CheckDependenciesAsync(db, id, request.DependsOn, ct);
                    if (dependencyError is not null)
                    {
                        return Invalid("dependsOn", dependencyError);
                    }

                    await db.Dependencies.Where(d => d.PackageId == id).ExecuteDeleteAsync(ct);
                    db.Dependencies.AddRange(dependencyIds.Select(d => PackageDependency.Create(id, d)));
                }

                var changed = package.SpecJson != spec.ToJson();
                package.Update(request.Description, spec);

                if (changed && package.Kind.HasRevisions())
                {
                    var count = await db.Versions.CountAsync(v => v.PackageId == id, ct);
                    db.Versions.Add(PackageVersion.CreateRevision(id, RevisionLabel(spec, count + 1), spec));
                }

                await db.SaveChangesAsync(ct);
                trigger.Request();
                return Results.NoContent();
            })
            .RequireAuthorization(Policies.Operator);

        // Delete the package including versions, assignments and installation entries. Software already installed stays on the devices.
        group.MapDelete("/{id:guid}", async (
                Guid id, SoftwareDbContext db, IPackageStorage storage, ILogger<SoftwareModule> logger, CancellationToken ct) =>
            {
                var package = await db.Packages.SingleOrDefaultAsync(p => p.Id == id, ct);
                if (package is null)
                {
                    return Results.NotFound();
                }

                var keys = await db.Versions
                    .Where(v => v.PackageId == id && v.ObjectKey != null)
                    .Select(v => v.ObjectKey!)
                    .ToListAsync(ct);

                // Other packages no longer need the deleted one.
                await db.Dependencies.Where(d => d.DependsOnId == id).ExecuteDeleteAsync(ct);
                db.Packages.Remove(package);
                await db.SaveChangesAsync(ct);

                foreach (var key in keys)
                {
                    try
                    {
                        await storage.DeleteAsync(key, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "Object {Key} could not be deleted from storage.", key);
                    }
                }

                return Results.NoContent();
            })
            .RequireAuthorization(Policies.Operator);

        // Delete a single PSADT version (database row and ZIP in storage), unless something still relies on it.
        group.MapDelete("/{id:guid}/versions/{versionId:guid}", async (
                Guid id, Guid versionId, SoftwareDbContext db, IPackageStorage storage, ILogger<SoftwareModule> logger,
                CancellationToken ct) =>
            {
                var package = await db.Packages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
                var version = await db.Versions.SingleOrDefaultAsync(v => v.Id == versionId && v.PackageId == id, ct);
                if (package is null || version is null)
                {
                    return Results.NotFound();
                }

                if (package.Kind != PackageKind.Psadt)
                {
                    return Invalid("version", "Only versions of PSADT packages can be deleted.");
                }

                var newestId = await db.Versions.AsNoTracking()
                    .Where(v => v.PackageId == id)
                    .OrderByDescending(v => v.UploadedAt)
                    .Select(v => v.Id)
                    .FirstAsync(ct);
                var pinned = await db.Assignments.AnyAsync(a => a.PinnedVersionId == versionId, ct)
                             || await db.ProfileItems.AnyAsync(i => i.PinnedVersionId == versionId, ct);
                var inUse = await db.Installations.AnyAsync(i =>
                    (i.JobVersionId == versionId && i.Status == InstallStatus.Running) ||
                    (i.TargetVersionId == versionId && (i.Status == InstallStatus.Pending || i.Status == InstallStatus.Running || i.Status == InstallStatus.Failed)), ct);
                var installed = await db.Installations.CountAsync(i => i.InstalledVersionId == versionId, ct);

                var reason = VersionDeletionRules.BlockReason(newestId == versionId, pinned, inUse, installed);
                if (reason is not null)
                {
                    return Results.ValidationProblem(
                        new Dictionary<string, string[]> { ["version"] = [reason] }, statusCode: StatusCodes.Status409Conflict);
                }

                var key = version.ObjectKey;
                db.Versions.Remove(version);
                await db.SaveChangesAsync(ct);

                if (key is not null)
                {
                    try
                    {
                        await storage.DeleteAsync(key, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "Object {Key} could not be deleted from storage.", key);
                    }
                }

                return Results.NoContent();
            })
            .RequireAuthorization(Policies.Operator);

        // Download of a PSADT version (e.g. to build the next version from it), in two steps: the signed-in operator
        // requests a short-lived link (recorded in the audit log), the browser then fetches the file natively.
        group.MapPost("/{id:guid}/versions/{versionId:guid}/download-link", async (
                Guid id, Guid versionId, SoftwareDbContext db, PackageDownloadTokens tokens, CancellationToken ct) =>
            {
                var version = await db.Versions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId && v.PackageId == id, ct);
                if (version?.ObjectKey is null)
                {
                    return Results.NotFound();
                }

                var (token, expiresAt) = tokens.Create(versionId);
                return Results.Ok(new DownloadLinkDto(
                    $"/software/packages/{id}/versions/{versionId}/download?token={Uri.EscapeDataString(token)}", expiresAt));
            })
            .RequireAuthorization(Policies.Operator);

        // No session here: the signed link from the step above is the authorization.
        endpoints.MapGet("/software/packages/{id:guid}/versions/{versionId:guid}/download", async (
                Guid id, Guid versionId, string? token, HttpResponse response, SoftwareDbContext db, IPackageStorage storage,
                PackageDownloadTokens tokens, CancellationToken ct) =>
            {
                if (!tokens.IsValid(token, versionId))
                {
                    return Results.NotFound();
                }

                var package = await db.Packages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
                var version = await db.Versions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId && v.PackageId == id, ct);
                if (package is null || version?.ObjectKey is null)
                {
                    return Results.NotFound();
                }

                var stream = await storage.OpenReadAsync(version.ObjectKey, ct);
                response.ContentLength = version.SizeBytes;
                response.Headers.CacheControl = "no-store";
                return Results.Stream(stream, "application/zip", PackageDownloadTokens.FileName(package.Name, version.Version));
            })
            .WithTags("Software")
            .AllowAnonymous();

        group.MapPost("/{id:guid}/versions", async (
                Guid id, HttpRequest http, SoftwareDbContext db, IPackageStorage storage,
                DeploymentTrigger trigger, CancellationToken ct) =>
            {
                // Kestrel limits requests to 30 MB by default; for packages the limit is configurable.
                var sizeFeature = http.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
                if (sizeFeature is { IsReadOnly: false })
                {
                    sizeFeature.MaxRequestBodySize = maxPackageBytes + 1024 * 1024;
                }

                if (!http.HasFormContentType)
                {
                    return Invalid("file", "multipart/form-data erwartet.");
                }

                var form = await http.ReadFormAsync(ct);
                var version = form["version"].ToString().Trim();
                var notes = form["notes"].ToString();
                var file = form.Files["file"];

                var errors = new Dictionary<string, string[]>();
                if (!VersionPattern().IsMatch(version)) errors["version"] = ["Version: 1-64 Zeichen (Buchstaben, Ziffern, . _ + -)."];
                if (notes.Length > 1024) errors["notes"] = ["At most 1024 characters."];
                if (file is null || file.Length == 0) errors["file"] = ["The ZIP file is missing."];
                else if (file.Length > maxPackageBytes) errors["file"] = ["The file exceeds the allowed size."];
                if (errors.Count > 0)
                {
                    return Results.ValidationProblem(errors);
                }

                var package = await db.Packages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
                if (package is null)
                {
                    return Results.NotFound();
                }

                if (package.Kind != PackageKind.Psadt)
                {
                    return Invalid("file", "Only PSADT packages have files; repository packages are changed through their settings.");
                }

                if (await db.Versions.AnyAsync(v => v.PackageId == id && v.Version == version, ct))
                {
                    return Results.Conflict();
                }

                // Buffer locally first: checksum and ZIP check need the whole file, S3 needs the length.
                var temp = Path.GetTempFileName();
                try
                {
                    await using (var target = File.Create(temp))
                    {
                        await file!.CopyToAsync(target, ct);
                    }

                    var zipError = PsadtZip.Validate(temp, package.Spec.IsLinuxPlatform);
                    if (zipError is not null)
                    {
                        return Invalid("file", zipError);
                    }

                    string sha256;
                    await using (var stream = File.OpenRead(temp))
                    {
                        sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
                    }

                    var versionId = Guid.CreateVersion7();
                    var key = $"packages/{id:N}/{versionId:N}.zip";
                    await storage.PutFileAsync(key, temp, ct);

                    try
                    {
                        var entity = PackageVersion.Create(versionId, id, version, key, file.Length, sha256, notes);
                        db.Versions.Add(entity);
                        await db.SaveChangesAsync(ct);
                        trigger.Request(); // assignments with "latest version" should be updated immediately

                        return Results.Created($"/api/software/packages/{id}",
                            new VersionDto(entity.Id, entity.Version, entity.SizeBytes, entity.Sha256, entity.Notes, entity.UploadedAt));
                    }
                    catch
                    {
                        await storage.DeleteAsync(key, CancellationToken.None); // leave no orphaned object behind
                        throw;
                    }
                }
                finally
                {
                    File.Delete(temp);
                }
            })
            .RequireAuthorization(Policies.Operator)
            // Bearer token instead of cookies: no CSRF risk, so antiforgery is not needed here.
            .DisableAntiforgery();
    }

    internal static async Task<HashSet<string>> KnownSecretsAsync(SoftwareDbContext db, CancellationToken ct) =>
        (await db.Secrets.AsNoTracking().Select(s => s.Name).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

    internal static string RevisionLabel(PackageSpec spec, int number) => $"{spec.Version ?? "latest"} (r{number})";

    internal static PackageSpecDto ToDto(PackageSpec s) =>
        new(s.Identifier, s.Version, s.Scope, s.Source, s.Remote, s.Channel, s.Classic, s.Arguments, s.Platform, s.Environment,
            s.InstallScript, s.UninstallScript, s.DetectScript);

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
