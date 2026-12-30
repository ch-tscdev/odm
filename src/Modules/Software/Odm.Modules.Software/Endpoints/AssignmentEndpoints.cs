using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Odm.Modules.Software.Application;
using Odm.Modules.Software.Domain;
using Odm.Modules.Software.Infrastructure;
using Odm.SharedKernel;
using Odm.SharedKernel.Contracts;

namespace Odm.Modules.Software.Endpoints;

internal static class AssignmentEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var assignments = endpoints.MapGroup("/software/assignments").WithTags("Software").RequireAuthorization();

        assignments.MapGet("/", async (Guid packageId, SoftwareDbContext db, IDeviceDirectory directory, CancellationToken ct) =>
        {
            var rows = await db.Assignments.AsNoTracking()
                .Where(a => a.PackageId == packageId)
                .OrderBy(a => a.CreatedAt)
                .ToListAsync(ct);

            var deviceIds = rows.Where(a => a.TargetKind == TargetKind.Device && Guid.TryParse(a.Target, out _))
                .Select(a => Guid.Parse(a.Target)).ToList();
            var devices = await directory.GetManyAsync(deviceIds, ct);

            var now = DateTimeOffset.UtcNow;
            return Results.Ok(rows.Select(a =>
            {
                var plan = RolloutPlan.Parse(a.RolloutJson);
                return new AssignmentDto(
                    a.Id, a.PackageId, a.TargetKind.ToString(), a.Target,
                    a.TargetKind == TargetKind.Device && Guid.TryParse(a.Target, out var id) && devices.TryGetValue(id, out var d) ? d.Name : null,
                    a.VersionPolicy.ToString(), a.PinnedVersionId, a.CreatedAt,
                    AssignmentTargets.ToDto(plan), AssignmentTargets.ToStatus(plan, a.CreatedAt, now), a.Intent.ToString());
            }));
        });

        assignments.MapPost("/", async (
                AssignmentRequest request, SoftwareDbContext db, IDeviceDirectory directory,
                DeploymentTrigger trigger, CancellationToken ct) =>
            {
                if (!Enum.TryParse<VersionPolicy>(request.VersionPolicy, true, out var policy) || !Enum.IsDefined(policy))
                {
                    return Invalid("versionPolicy", "Invalid version policy.");
                }

                if (!TryParseIntent(request.Intent, out var intent))
                {
                    return Invalid("intent", "Invalid action.");
                }

                var (kind, target, errorField, targetError) =
                    await AssignmentTargets.ParseAsync(request.TargetKind, request.Target, directory, ct);
                if (targetError is not null)
                {
                    return Invalid(errorField!, targetError);
                }

                var (rollout, rolloutError) = await AssignmentTargets.ParseRolloutAsync(request.Rollout, directory, ct);
                if (rolloutError is not null)
                {
                    return Invalid("rollout", rolloutError);
                }

                var package = await db.Packages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == request.PackageId, ct);
                if (package is null)
                {
                    return Results.NotFound();
                }

                // For repo packages the pinned version is in the package configuration, not in the assignment.
                if (package.Kind.HasRevisions())
                {
                    policy = VersionPolicy.Latest;
                }

                var pinError = await ValidatePinAsync(db, request.PackageId, policy, request.PinnedVersionId, ct);
                if (pinError is not null)
                {
                    return Invalid("pinnedVersionId", pinError);
                }

                var normalized = target.ToLowerInvariant();
                if (await db.Assignments.AnyAsync(
                        a => a.PackageId == request.PackageId && a.TargetKind == kind && a.Target == normalized, ct))
                {
                    return Results.Conflict();
                }

                var assignment = Assignment.Create(request.PackageId, kind, target, policy, request.PinnedVersionId, rollout, intent);
                db.Assignments.Add(assignment);
                await db.SaveChangesAsync(ct);
                trigger.Request();

                return Results.Created($"/api/software/assignments/{assignment.Id}",
                    new AssignmentDto(assignment.Id, assignment.PackageId, kind.ToString(), assignment.Target, null,
                        policy.ToString(), assignment.PinnedVersionId, assignment.CreatedAt,
                        AssignmentTargets.ToDto(rollout),
                        AssignmentTargets.ToStatus(rollout, assignment.CreatedAt, DateTimeOffset.UtcNow), intent.ToString()));
            })
            .RequireAuthorization(Policies.Operator);

        assignments.MapPut("/{id:guid}", async (
                Guid id, UpdateAssignmentRequest request, SoftwareDbContext db, IDeviceDirectory directory,
                DeploymentTrigger trigger, CancellationToken ct) =>
            {
                if (!Enum.TryParse<VersionPolicy>(request.VersionPolicy, true, out var policy) || !Enum.IsDefined(policy))
                {
                    return Invalid("versionPolicy", "Invalid version policy.");
                }

                var assignment = await db.Assignments.SingleOrDefaultAsync(a => a.Id == id, ct);
                if (assignment is null)
                {
                    return Results.NotFound();
                }

                if (!TryParseIntent(request.Intent ?? assignment.Intent.ToString(), out var newIntent))
                {
                    return Invalid("intent", "Invalid action.");
                }

                var assignedPackage = await db.Packages.AsNoTracking().SingleAsync(p => p.Id == assignment.PackageId, ct);
                if (assignedPackage.Kind.HasRevisions() && policy == VersionPolicy.Pinned)
                {
                    return Invalid("versionPolicy", "For repository packages the version is set in the package configuration.");
                }

                var pinError = await ValidatePinAsync(db, assignment.PackageId, policy, request.PinnedVersionId, ct);
                if (pinError is not null)
                {
                    return Invalid("pinnedVersionId", pinError);
                }

                var (rollout, rolloutError) = await AssignmentTargets.ParseRolloutAsync(request.Rollout, directory, ct);
                if (rolloutError is not null)
                {
                    return Invalid("rollout", rolloutError);
                }

                assignment.ChangePolicy(policy, request.PinnedVersionId);
                assignment.SetIntent(newIntent);
                assignment.SetRollout(rollout);
                await db.SaveChangesAsync(ct);
                trigger.Request();
                return Results.NoContent();
            })
            .RequireAuthorization(Policies.Operator);

        assignments.MapDelete("/{id:guid}", async (Guid id, SoftwareDbContext db, DeploymentTrigger trigger, CancellationToken ct) =>
            {
                var deleted = await db.Assignments.Where(a => a.Id == id).ExecuteDeleteAsync(ct);
                trigger.Request();
                return deleted == 0 ? Results.NotFound() : Results.NoContent();
            })
            .RequireAuthorization(Policies.Operator);

        var installations = endpoints.MapGroup("/software/installations").WithTags("Software").RequireAuthorization();

        installations.MapGet("/", async (Guid packageId, SoftwareDbContext db, IDeviceDirectory directory, CancellationToken ct) =>
        {
            var package = await db.Packages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == packageId, ct);
            if (package is null)
            {
                return Results.NotFound();
            }

            var rows = await db.Installations.AsNoTracking()
                .Where(i => i.PackageId == packageId)
                .OrderByDescending(i => i.UpdatedAt)
                .Take(500)
                .ToListAsync(ct);

            var versions = await VersionLabels.LoadAsync(db.Versions.Where(v => v.PackageId == packageId), ct);
            var devices = await directory.GetManyAsync(rows.Select(i => i.DeviceId).ToList(), ct);

            return Results.Ok(rows.Select(i => new InstallationDto(
                i.Id, i.DeviceId,
                devices.TryGetValue(i.DeviceId, out var device) ? device.Name : null,
                i.PackageId, package.Name,
                versions.GetValueOrDefault(i.TargetVersionId),
                VersionLabels.Installed(i, versions),
                i.Status.ToString(), i.Attempts, i.Message, i.UpdatedAt, i.Removal)));
        });

        installations.MapGet("/by-device", async (Guid deviceId, SoftwareDbContext db, IDeviceDirectory directory, CancellationToken ct) =>
        {
            var device = await directory.GetAsync(deviceId, ct);
            if (device is null)
            {
                return Results.NotFound();
            }

            var rows = await db.Installations.AsNoTracking()
                .Where(i => i.DeviceId == deviceId)
                .OrderBy(i => i.UpdatedAt)
                .Take(500)
                .ToListAsync(ct);

            var packageIds = rows.Select(i => i.PackageId).Distinct().ToList();
            var versions = await VersionLabels.LoadAsync(db.Versions.Where(v => packageIds.Contains(v.PackageId)), ct);

            var edges = (await db.Dependencies.AsNoTracking().Select(d => new { d.PackageId, d.DependsOnId }).ToListAsync(ct))
                .ToLookup(d => d.PackageId, d => d.DependsOnId);
            var statusByPackage = rows.ToDictionary(i => i.PackageId, i => i.Status);
            var onDevice = packageIds.ToHashSet();
            var staying = rows.Where(i => !i.Removal && i.Status != InstallStatus.Removed).Select(i => i.PackageId).ToList();

            // Packages on the device and everything they require (which may be missing on the device).
            var relevant = packageIds.SelectMany(id => DependencyRules.Closure(id, edges)).Concat(packageIds).Distinct().ToList();
            var packages = await db.Packages.AsNoTracking().Where(p => relevant.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            var names = packages.ToDictionary(p => p.Key, p => p.Value.Name);
            var withVersion = (await db.Versions.AsNoTracking().Where(v => relevant.Contains(v.PackageId))
                .Select(v => v.PackageId).Distinct().ToListAsync(ct)).ToHashSet();
            bool Applies(Guid id) => packages.TryGetValue(id, out var p) && DistroFamily.Applies(p.Kind, p.Spec, device);

            return Results.Ok(rows.Select(i => new InstallationDto(
                i.Id, i.DeviceId, device.Name,
                i.PackageId, names.GetValueOrDefault(i.PackageId, "?"),
                versions.GetValueOrDefault(i.TargetVersionId),
                VersionLabels.Installed(i, versions),
                i.Status.ToString(), i.Attempts, i.Message, i.UpdatedAt, i.Removal,
                i.Status == InstallStatus.Pending && !i.Removal
                    // Waiting installations: which required packages are not installed yet?
                    ? DependencyRules.Closure(i.PackageId, edges)
                        .Where(d => statusByPackage.TryGetValue(d, out var s) && s != InstallStatus.Installed)
                        .Select(d => names.GetValueOrDefault(d, "?")).Order().ToList()
                    : null,
                DependencyRules.NeededBy(i.PackageId, staying, edges).Select(d => names.GetValueOrDefault(d, "?")).Order().ToList(),
                i.Removal
                    ? null
                    : DependencyRules.Skipped(i.PackageId, edges, onDevice, Applies, withVersion)
                        .Select(s => new SkippedDependencyDto(names.GetValueOrDefault(s.Id, "?"), s.Reason))
                        .OrderBy(s => s.Name).ToList())));
        });

        installations.MapPost("/{id:guid}/retry", async (Guid id, SoftwareDbContext db, DeploymentTrigger trigger, CancellationToken ct) =>
            {
                var installation = await db.Installations.SingleOrDefaultAsync(i => i.Id == id, ct);
                if (installation is null)
                {
                    return Results.NotFound();
                }

                installation.Retry(DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(ct);
                trigger.Request();
                return Results.NoContent();
            })
            .RequireAuthorization(Policies.Operator);
    }

    private static bool TryParseIntent(string? value, out AssignmentIntent intent)
    {
        intent = AssignmentIntent.Install;
        return value is null ||
               (Enum.TryParse(value, true, out intent) && Enum.IsDefined(intent));
    }

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static async Task<string?> ValidatePinAsync(
        SoftwareDbContext db, Guid packageId, VersionPolicy policy, Guid? pinnedVersionId, CancellationToken ct)
    {
        if (policy != VersionPolicy.Pinned)
        {
            return null;
        }

        if (pinnedVersionId is null)
        {
            return "A version must be chosen for a pinned version.";
        }

        var exists = await db.Versions.AnyAsync(v => v.Id == pinnedVersionId && v.PackageId == packageId, ct);
        return exists ? null : "The chosen version does not belong to this package.";
    }
}
