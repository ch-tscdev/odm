using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Odm.SharedKernel.Transfer;

/// <summary>
/// Export bundle: a ZIP with <c>manifest.json</c> (format, version, sections) and the files the sections add
/// (PSADT packages under <c>files/</c>).
/// </summary>
public static class TransferBundle
{
    public const string Format = "odm-transfer";
    public const int FormatVersion = 1;
    public const string ManifestName = "manifest.json";
    private const long MaxManifestBytes = 64L * 1024 * 1024;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Writes the bundle to <paramref name="target"/> (left open).</summary>
    public static async Task WriteAsync(
        Stream target, string odmVersion, DateTimeOffset exportedAt, IReadOnlyList<ITransferSection> sections,
        IReadOnlySet<string> selectedKeys, CancellationToken ct)
    {
        using var zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true);
        var writer = new Writer(zip);
        var content = new JsonObject();
        foreach (var section in sections)
        {
            if (await section.ExportAsync(selectedKeys, writer, ct) is { } json)
            {
                content[section.Section] = JsonNode.Parse(json.GetRawText());
            }
        }

        var manifest = new JsonObject
        {
            ["format"] = Format,
            ["formatVersion"] = FormatVersion,
            ["odmVersion"] = odmVersion,
            ["exportedAt"] = exportedAt.ToString("O"),
            ["sections"] = content
        };

        var entry = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await JsonSerializer.SerializeAsync(stream, manifest, Json, ct);
    }

    public sealed record Manifest(string? OdmVersion, DateTimeOffset? ExportedAt, IReadOnlyDictionary<string, JsonElement> Sections);

    /// <summary>Reads and checks the manifest; throws <see cref="InvalidDataException"/> for anything that is not a bundle.</summary>
    public static Manifest ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("The file is not an ODM export (manifest.json is missing).");
        if (entry.Length > MaxManifestBytes)
        {
            throw new InvalidDataException("manifest.json is too large.");
        }

        JsonElement root;
        try
        {
            using var stream = entry.Open();
            using var document = JsonDocument.Parse(stream);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new InvalidDataException("manifest.json is not valid JSON.");
        }

        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != Format)
        {
            throw new InvalidDataException("The file is not an ODM export.");
        }

        if (!root.TryGetProperty("formatVersion", out var version) || !version.TryGetInt32(out var number) || number < 1)
        {
            throw new InvalidDataException("The export has no valid format version.");
        }

        if (number > FormatVersion)
        {
            throw new InvalidDataException($"The export uses format version {number}; this ODM reads up to version {FormatVersion}. Update ODM first.");
        }

        var sections = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (root.TryGetProperty("sections", out var content) && content.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in content.EnumerateObject())
            {
                sections[property.Name] = property.Value;
            }
        }

        var odmVersion = root.TryGetProperty("odmVersion", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        DateTimeOffset? exportedAt = root.TryGetProperty("exportedAt", out var at) && at.ValueKind == JsonValueKind.String &&
                                     DateTimeOffset.TryParse(at.GetString(), out var parsed) ? parsed : null;
        return new Manifest(odmVersion, exportedAt, sections);
    }

    public static ITransferReader Reader(ZipArchive zip) => new ZipReader(zip);

    private sealed class Writer(ZipArchive zip) : ITransferWriter
    {
        private readonly HashSet<string> _paths = new(StringComparer.Ordinal);

        public async Task AddFileAsync(string path, Func<CancellationToken, Task<Stream>> open, CancellationToken ct)
        {
            if (path == ManifestName || !_paths.Add(path))
            {
                return;
            }

            // PSADT packages are ZIPs already: storing them avoids compressing twice.
            var entry = zip.CreateEntry(path, CompressionLevel.NoCompression);
            await using var target = entry.Open();
            await using var source = await open(ct);
            await source.CopyToAsync(target, ct);
        }
    }

    private sealed class ZipReader(ZipArchive zip) : ITransferReader
    {
        public bool HasFile(string path) => path != ManifestName && zip.GetEntry(path) is not null;

        public async Task CopyFileAsync(string path, string targetPath, long maxBytes, CancellationToken ct)
        {
            var entry = (path == ManifestName ? null : zip.GetEntry(path))
                        ?? throw new InvalidDataException($"The export does not contain {path}.");
            if (entry.Length > maxBytes)
            {
                throw new InvalidDataException($"{path} is larger than allowed.");
            }

            await using var source = entry.Open();
            await using var target = File.Create(targetPath);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new InvalidDataException($"{path} is larger than allowed.");
                }

                await target.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
    }
}
