using System.Text.Json;
using System.Text.Json.Serialization;

namespace Odm.SharedKernel.Transfer;

/// <summary>Kinds of objects that can be moved between ODM instances (export bundle, import with preview).</summary>
public static class TransferKinds
{
    public const string Group = "group";
    public const string Package = "package";
    public const string Profile = "profile";
    public const string Policy = "policy";
    public const string Window = "window";
}

/// <summary>An object by kind and name. Names are unique per kind and compared case-insensitively.</summary>
public sealed record TransferRef(string Kind, string Name)
{
    public string Key => KeyOf(Kind, Name);

    public static string KeyOf(string kind, string name) => $"{kind}:{name.Trim().ToLowerInvariant()}";
}

/// <summary>An object of this instance that can be exported, with the objects it needs on the target.</summary>
public sealed record TransferEntry(string Kind, string Name, string? Description, IReadOnlyList<TransferRef> Requires);

[JsonConverter(typeof(JsonStringEnumConverter<TransferState>))]
public enum TransferState
{
    /// <summary>Does not exist on this instance yet.</summary>
    New,

    /// <summary>Exists with different content; importing overwrites it.</summary>
    Changed,

    /// <summary>Exists with the same content.</summary>
    Unchanged,

    /// <summary>Cannot be imported (see the problems).</summary>
    Blocked
}

/// <summary>A change or problem as a code for the UI plus a detail (field name, version, secret names, error text).</summary>
public sealed record TransferNote(string Code, string? Detail = null);

public sealed record TransferPreviewEntry(
    string Kind,
    string Name,
    TransferState State,
    IReadOnlyList<TransferRef> Requires,
    IReadOnlyList<TransferNote> Changes,
    IReadOnlyList<TransferNote> Problems);

public static class TransferOutcomes
{
    public const string Created = "created";
    public const string Updated = "updated";
    public const string Unchanged = "unchanged";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
}

public sealed record TransferResultEntry(string Kind, string Name, string Outcome, string? Message = null);

/// <summary>Adds files (e.g. PSADT ZIPs) to the bundle being exported.</summary>
public interface ITransferWriter
{
    /// <summary>Adds the file once per path (later calls with the same path are ignored).</summary>
    Task AddFileAsync(string path, Func<CancellationToken, Task<Stream>> open, CancellationToken ct);
}

/// <summary>Reads files of an uploaded bundle.</summary>
public interface ITransferReader
{
    bool HasFile(string path);

    /// <summary>Copies a file of the bundle to a local path; fails if it is larger than <paramref name="maxBytes"/>.</summary>
    Task CopyFileAsync(string path, string targetPath, long maxBytes, CancellationToken ct);
}

/// <summary>
/// One module's part of export and import (e.g. groups, or packages and profiles). The host combines the sections into
/// one bundle, checks the requirements across sections and imports them in <see cref="Order"/>.
/// </summary>
public interface ITransferSection
{
    /// <summary>Property name of the section in the bundle manifest.</summary>
    string Section { get; }

    /// <summary>Import order: sections whose objects others need come first (groups before update policies).</summary>
    int Order { get; }

    Task<IReadOnlyList<TransferEntry>> ListAsync(CancellationToken ct);

    /// <summary>The selected objects of this section as JSON, or null if none of them belongs to this section.</summary>
    Task<JsonElement?> ExportAsync(IReadOnlySet<string> selectedKeys, ITransferWriter writer, CancellationToken ct);

    Task<IReadOnlyList<TransferPreviewEntry>> PreviewAsync(JsonElement section, ITransferReader reader, CancellationToken ct);

    /// <summary>Imports the selected objects (keys of <see cref="TransferRef"/>) that are not blocked.</summary>
    Task<IReadOnlyList<TransferResultEntry>> ImportAsync(
        JsonElement section, IReadOnlySet<string> selectedKeys, ITransferReader reader, CancellationToken ct);
}
