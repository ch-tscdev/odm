using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Odm.SharedKernel;
using Odm.SharedKernel.Contracts;
using Odm.SharedKernel.Transfer;

namespace Odm.Host;

/// <summary>
/// Export and import of groups, packages, profiles, update policies and maintenance windows between ODM instances.
/// The sections live in the modules (<see cref="ITransferSection"/>); this class combines them into one bundle.
/// Import is admin-only (packages run as SYSTEM/root on every device) and always goes through a preview.
/// </summary>
internal static class TransferEndpoints
{
    private static readonly string[] KindOrder =
        [TransferKinds.Group, TransferKinds.Package, TransferKinds.Profile, TransferKinds.Policy, TransferKinds.Window];

    public sealed record TransferItemRequest(string? Kind, string? Name);

    public sealed record ExportRequest(List<TransferItemRequest>? Items);

    public sealed record PreviewDto(string? OdmVersion, DateTimeOffset? ExportedAt, IReadOnlyList<TransferPreviewEntry> Entries);

    public sealed record ImportResultDto(IReadOnlyList<TransferResultEntry> Results);

    public static void Map(IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/transfer").WithTags("Transfer").RequireAuthorization(Policies.Operator);

        group.MapGet("/catalog", async ([FromServices] IEnumerable<ITransferSection> sections, CancellationToken ct) =>
            Results.Ok(Sort(await CatalogAsync(sections, ct))));

        group.MapPost("/export", async (ExportRequest request, [FromServices] IEnumerable<ITransferSection> sections, IAuditLog audit, CancellationToken ct) =>
        {
            var keys = (request.Items ?? [])
                .Where(i => !string.IsNullOrWhiteSpace(i.Kind) && !string.IsNullOrWhiteSpace(i.Name))
                .Select(i => TransferRef.KeyOf(i.Kind!, i.Name!))
                .ToHashSet();
            if (keys.Count == 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["items"] = ["Select at least one object."] });
            }

            var temp = Path.GetTempFileName();
            var stream = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
            try
            {
                var now = DateTimeOffset.UtcNow;
                await TransferBundle.WriteAsync(stream, OdmVersion(), now, Ordered(sections), keys, ct);
                stream.Position = 0;
                await audit.RecordAsync(new AuditEvent("transfer.export", "success", Details: $"{keys.Count} objects"), ct);
                return Results.File(stream, "application/zip", $"odm-export-{now:yyyyMMdd-HHmm}.zip");
            }
            catch
            {
                await stream.DisposeAsync();
                throw;
            }
        });

        group.MapPost("/preview", async (HttpRequest http, [FromServices] IEnumerable<ITransferSection> sections, CancellationToken ct) =>
            await WithBundleAsync(http, ct, async (zip, _) =>
            {
                var manifest = TransferBundle.ReadManifest(zip);
                var entries = await PreviewAsync(manifest, zip, Ordered(sections), ct);
                return Results.Ok(new PreviewDto(manifest.OdmVersion, manifest.ExportedAt, entries));
            }))
            .RequireAuthorization(Policies.Admin)
            .DisableAntiforgery();

        group.MapPost("/import", async (HttpRequest http, [FromServices] IEnumerable<ITransferSection> sections, IAuditLog audit, CancellationToken ct) =>
            await WithBundleAsync(http, ct, async (zip, form) =>
            {
                List<TransferItemRequest>? items;
                try
                {
                    items = JsonSerializer.Deserialize<List<TransferItemRequest>>(form["selection"].ToString(), TransferBundle.Json);
                }
                catch (JsonException)
                {
                    items = null;
                }

                var selected = (items ?? [])
                    .Where(i => !string.IsNullOrWhiteSpace(i.Kind) && !string.IsNullOrWhiteSpace(i.Name))
                    .Select(i => TransferRef.KeyOf(i.Kind!, i.Name!))
                    .ToHashSet();
                if (selected.Count == 0)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["selection"] = ["Select at least one object."] });
                }

                var ordered = Ordered(sections);
                var manifest = TransferBundle.ReadManifest(zip);
                var preview = await PreviewAsync(manifest, zip, ordered, ct);
                var existing = (await CatalogAsync(ordered, ct)).Select(e => TransferRef.KeyOf(e.Kind, e.Name)).ToHashSet();
                var (accepted, rejected) = TransferPlanner.ResolveSelection(preview, selected, existing);

                var results = new List<TransferResultEntry>(rejected);
                var reader = TransferBundle.Reader(zip);
                foreach (var section in ordered)
                {
                    if (manifest.Sections.TryGetValue(section.Section, out var json))
                    {
                        results.AddRange(await section.ImportAsync(json, accepted, reader, ct));
                    }
                }

                var failed = results.Count(r => r.Outcome == TransferOutcomes.Failed);
                await audit.RecordAsync(new AuditEvent("transfer.import", failed == 0 ? "success" : "failed",
                    Details: $"{results.Count(r => r.Outcome == TransferOutcomes.Created)} created, " +
                             $"{results.Count(r => r.Outcome == TransferOutcomes.Updated)} updated, {failed} failed" +
                             (manifest.OdmVersion is null ? "" : $", from ODM {manifest.OdmVersion}")), ct);
                return Results.Ok(new ImportResultDto(Sort(results, r => r.Kind, r => r.Name)));
            }))
            .RequireAuthorization(Policies.Admin)
            .DisableAntiforgery();
    }

    private static async Task<IReadOnlyList<TransferPreviewEntry>> PreviewAsync(
        TransferBundle.Manifest manifest, ZipArchive zip, IReadOnlyList<ITransferSection> sections, CancellationToken ct)
    {
        var reader = TransferBundle.Reader(zip);
        var entries = new List<TransferPreviewEntry>();
        foreach (var section in sections)
        {
            if (manifest.Sections.TryGetValue(section.Section, out var json))
            {
                entries.AddRange(await section.PreviewAsync(json, reader, ct));
            }
        }

        var existing = (await CatalogAsync(sections, ct)).Select(e => TransferRef.KeyOf(e.Kind, e.Name)).ToHashSet();
        return Sort(TransferPlanner.CheckRequirements(entries, existing), e => e.Kind, e => e.Name);
    }

    /// <summary>
    /// Reads the uploaded bundle (multipart field "file") into a temporary file and opens it. Bundles can hold many PSADT
    /// packages, so the request size limit is lifted here (admins only).
    /// </summary>
    private static async Task<IResult> WithBundleAsync(
        HttpRequest http, CancellationToken ct, Func<ZipArchive, IFormCollection, Task<IResult>> action)
    {
        if (http.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = null;
        }

        if (!http.HasFormContentType)
        {
            return Invalid("file", "multipart/form-data expected.");
        }

        http.HttpContext.Features.Set<IFormFeature>(new FormFeature(http, new FormOptions { MultipartBodyLengthLimit = long.MaxValue }));
        var form = await http.ReadFormAsync(ct);
        var file = form.Files["file"];
        if (file is null || file.Length == 0)
        {
            return Invalid("file", "The export file is missing.");
        }

        var temp = Path.GetTempFileName();
        try
        {
            await using (var target = File.Create(temp))
            {
                await file.CopyToAsync(target, ct);
            }

            ZipArchive zip;
            try
            {
                zip = ZipFile.OpenRead(temp);
            }
            catch (InvalidDataException)
            {
                return Invalid("file", "The file is not a valid ZIP archive.");
            }

            using (zip)
            {
                try
                {
                    return await action(zip, form);
                }
                catch (InvalidDataException ex)
                {
                    return Invalid("file", ex.Message);
                }
                catch (JsonException)
                {
                    return Invalid("file", "The export contains invalid data.");
                }
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static async Task<List<TransferEntry>> CatalogAsync([FromServices] IEnumerable<ITransferSection> sections, CancellationToken ct)
    {
        var all = new List<TransferEntry>();
        foreach (var section in sections)
        {
            all.AddRange(await section.ListAsync(ct));
        }

        return all;
    }

    private static List<ITransferSection> Ordered(IEnumerable<ITransferSection> sections) => sections.OrderBy(s => s.Order).ToList();

    private static List<TransferEntry> Sort(List<TransferEntry> entries) => Sort(entries, e => e.Kind, e => e.Name);

    private static List<T> Sort<T>(IEnumerable<T> items, Func<T, string> kind, Func<T, string> name) =>
        items.OrderBy(i => Array.IndexOf(KindOrder, kind(i)) is var index and >= 0 ? index : KindOrder.Length)
            .ThenBy(name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string OdmVersion()
    {
        var version = typeof(TransferEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? typeof(TransferEndpoints).Assembly.GetName().Version?.ToString(3) ?? "?";
        var plus = version.IndexOf('+');
        return plus > 0 ? version[..plus] : version;
    }

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
