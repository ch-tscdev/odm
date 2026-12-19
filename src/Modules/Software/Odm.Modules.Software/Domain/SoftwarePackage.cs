using System.Text.Json;
using System.Text.Json.Serialization;
using Odm.SharedKernel;

namespace Odm.Modules.Software.Domain;

public enum PackageKind
{
    /// <summary>PSAppDeployToolkit package (zipped PSADT); Windows by default, Linux with the platform setting.</summary>
    Psadt = 0,

    // Packages from third-party repositories: the device's package manager installs and updates them.
    Winget = 1,
    Chocolatey = 2,
    Apt = 3,
    Rpm = 4,
    Flatpak = 5,
    Snap = 6,

    /// <summary>
    /// Install, uninstall and detection script (bash on Linux, PowerShell on Windows), typed in the UI. The detection
    /// script is mandatory: it keeps the kind a software distribution (desired state) rather than one-shot automation.
    /// </summary>
    Script = 7
}

public static class PackageKindExtensions
{
    /// <summary>
    /// Versions are revisions of the settings (one per change) instead of uploaded files: every kind except PSADT.
    /// </summary>
    public static bool HasRevisions(this PackageKind kind) => kind != PackageKind.Psadt;

    /// <summary>Installed and updated by a package manager of the device (identifier required).</summary>
    public static bool IsPackageManager(this PackageKind kind) => kind is not (PackageKind.Psadt or PackageKind.Script);

    /// <summary>PSADT and scripts: Windows unless the platform setting says Linux.</summary>
    public static bool HasPlatformSetting(this PackageKind kind) => kind is PackageKind.Psadt or PackageKind.Script;

    /// <summary>
    /// Does the package run on Windows devices (as opposed to Linux ones)? Winget and Chocolatey: Windows only;
    /// APT, RPM, Flatpak, Snap: Linux only; PSADT and scripts: per platform setting.
    /// </summary>
    public static bool RunsOnWindows(this PackageKind kind, PackageSpec spec) =>
        kind.HasPlatformSetting() ? !spec.IsLinuxPlatform : kind is PackageKind.Winget or PackageKind.Chocolatey;
}

/// <summary>
/// Package settings. Depending on the kind only some fields are relevant; irrelevant ones stay empty
/// so that equal settings always lead to the same JSON (change detection).
/// </summary>
public sealed record PackageSpec(
    string? Identifier,
    string? Version,
    string? Scope,
    string? Source,
    string? Remote,
    string? Channel,
    bool Classic,
    string? Arguments,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Platform = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Environment = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InstallScript = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UninstallScript = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DetectScript = null)
{
    public const string LinuxPlatform = "Linux";

    /// <summary>PSADT and script packages: does the package run on Linux? Default is Windows.</summary>
    public bool IsLinuxPlatform => string.Equals(Platform, LinuxPlatform, StringComparison.Ordinal);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static PackageSpec Empty { get; } = new(null, null, null, null, null, null, false, null);

    /// <summary>Text in which secrets may be referenced ({{secret:NAME}}): arguments, environment variables, scripts.</summary>
    [JsonIgnore]
    public string SecretText => $"{Arguments}\n{Environment}\n{InstallScript}\n{UninstallScript}\n{DetectScript}";

    /// <summary>Repo packages without a pinned version are updated automatically by the package manager.</summary>
    public bool AutoUpdate => Version is null;

    public static PackageSpec Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        try
        {
            return JsonSerializer.Deserialize<PackageSpec>(json, Json) ?? Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

public sealed class SoftwarePackage : Entity
{
    public string Name { get; private set; } = "";
    public string? Description { get; private set; }
    public PackageKind Kind { get; private set; }
    public string? SpecJson { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private SoftwarePackage() { }

    public static SoftwarePackage Create(string name, string? description, PackageKind kind, PackageSpec spec)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return new SoftwarePackage
        {
            Name = name.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            Kind = kind,
            SpecJson = spec.ToJson(),
            CreatedAt = DateTimeOffset.UtcNow
        };
    }

    public PackageSpec Spec => PackageSpec.Parse(SpecJson);

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }

    public void Update(string? description, PackageSpec spec)
    {
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        SpecJson = spec.ToJson();
    }
}

/// <summary>
/// Eine Version eines Pakets. PSADT: hochgeladenes ZIP ("neueste Version" = zuletzt hochgeladene).
/// Repo packages: a "revision", i.e. a snapshot of the settings; when the configuration changes,
/// a new revision is created and the devices are reconciled to it.
/// </summary>
public sealed class PackageVersion : Entity
{
    public Guid PackageId { get; private set; }
    public string Version { get; private set; } = "";
    public string? ObjectKey { get; private set; }
    public long SizeBytes { get; private set; }
    public string? Sha256 { get; private set; }
    public string? SpecSnapshot { get; private set; }
    public string? Notes { get; private set; }
    public DateTimeOffset UploadedAt { get; private set; }

    private PackageVersion() { }

    /// <param name="uploadedAt">Original upload time when imported from another instance (keeps "newest" meaningful).</param>
    public static PackageVersion Create(
        Guid id, Guid packageId, string version, string objectKey, long sizeBytes, string sha256, string? notes,
        DateTimeOffset? uploadedAt = null)
    {
        var created = new PackageVersion
        {
            PackageId = packageId,
            Version = version.Trim(),
            ObjectKey = objectKey,
            SizeBytes = sizeBytes,
            Sha256 = sha256.ToLowerInvariant(),
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            UploadedAt = uploadedAt ?? DateTimeOffset.UtcNow
        };
        created.SetId(id);
        return created;
    }

    public static PackageVersion CreateRevision(Guid packageId, string label, PackageSpec spec) => new()
    {
        PackageId = packageId,
        Version = label,
        SpecSnapshot = spec.ToJson(),
        UploadedAt = DateTimeOffset.UtcNow
    };

    private void SetId(Guid id) => Id = id;
}
