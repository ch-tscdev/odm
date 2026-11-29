using System.Security.Claims;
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

/// <summary>
/// Agent: scripts of a script package for the job it is running. Only for a running installation job of the calling
/// device, and only the revision that job was issued for. Secret references stay unresolved; the agent fetches their
/// values separately (/agent/v1/secrets/resolve).
/// </summary>
internal static class AgentScriptEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/agent/v1/scripts/{jobId:guid}", async (
                Guid jobId, ClaimsPrincipal principal, SoftwareDbContext db, IDeviceRegistry devices, CancellationToken ct) =>
            {
                var deviceId = Guid.Parse(principal.FindFirstValue("device_id")!);
                if (!await devices.IsApprovedAsync(deviceId, ct))
                {
                    return Results.NotFound();
                }

                var installation = await db.Installations.AsNoTracking().SingleOrDefaultAsync(
                    i => i.JobId == jobId && i.DeviceId == deviceId && i.Status == InstallStatus.Running, ct);
                if (installation is null)
                {
                    return Results.NotFound();
                }

                var kind = await db.Packages.AsNoTracking()
                    .Where(p => p.Id == installation.PackageId)
                    .Select(p => (PackageKind?)p.Kind)
                    .SingleOrDefaultAsync(ct);
                if (kind != PackageKind.Script)
                {
                    return Results.NotFound();
                }

                var snapshot = await db.Versions.AsNoTracking()
                    .Where(v => v.Id == installation.JobVersionId)
                    .Select(v => v.SpecSnapshot)
                    .SingleOrDefaultAsync(ct);
                var spec = PackageSpec.Parse(snapshot);
                if (spec.InstallScript is null || spec.UninstallScript is null || spec.DetectScript is null)
                {
                    return Results.NotFound();
                }

                return Results.Ok(new JobScriptsDto(spec.InstallScript, spec.UninstallScript, spec.DetectScript));
            })
            .WithTags("Agent")
            .RequireAuthorization(Policies.Agent);
    }
}
