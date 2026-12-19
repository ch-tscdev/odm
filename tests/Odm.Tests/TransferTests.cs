using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Odm.Modules.Devices.Application;
using Odm.Modules.Devices.Domain;
using Odm.Modules.Software.Application;
using Odm.Modules.Software.Domain;
using Odm.SharedKernel.Transfer;

namespace Odm.Tests;

/// <summary>Export/import between instances: bundle format, requirement checks and comparisons.</summary>
public class TransferTests
{
    private static TransferPreviewEntry Entry(string kind, string name, TransferState state, params TransferRef[] requires) =>
        new(kind, name, state, requires, [], []);

    [Fact]
    public void Keys_ignore_case_and_surrounding_spaces()
    {
        Assert.Equal(TransferRef.KeyOf("group", "Labor"), new TransferRef("group", " labor ").Key);
    }

    [Fact]
    public void Requirement_missing_on_target_and_in_bundle_blocks_the_entry()
    {
        var entries = new[]
        {
            Entry(TransferKinds.Policy, "Standard", TransferState.New, new TransferRef(TransferKinds.Group, "Labor")),
            Entry(TransferKinds.Policy, "Server", TransferState.New, new TransferRef(TransferKinds.Group, "Server")),
            Entry(TransferKinds.Group, "Server", TransferState.New)
        };

        var checkedEntries = TransferPlanner.CheckRequirements(entries, new HashSet<string>());

        var standard = checkedEntries.Single(e => e.Name == "Standard");
        Assert.Equal(TransferState.Blocked, standard.State);
        Assert.Equal(TransferPlanner.MissingRequirement, standard.Problems.Single().Code);
        Assert.Equal(TransferState.New, checkedEntries.Single(e => e.Kind == TransferKinds.Policy && e.Name == "Server").State);
    }

    [Fact]
    public void Requirement_existing_on_target_is_enough()
    {
        var entries = new[] { Entry(TransferKinds.Profile, "Labor", TransferState.New, new TransferRef(TransferKinds.Package, "7-Zip")) };
        var existing = new HashSet<string> { TransferRef.KeyOf(TransferKinds.Package, "7-zip") };

        Assert.Equal(TransferState.New, TransferPlanner.CheckRequirements(entries, existing).Single().State);

        var (accepted, rejected) = TransferPlanner.ResolveSelection(entries, [TransferRef.KeyOf(TransferKinds.Profile, "Labor")], existing);
        Assert.Single(accepted);
        Assert.Empty(rejected);
    }

    [Fact]
    public void Unselected_requirement_rejects_the_dependent_entries_transitively()
    {
        var entries = new[]
        {
            Entry(TransferKinds.Package, "Runtime", TransferState.New),
            Entry(TransferKinds.Package, "App", TransferState.New, new TransferRef(TransferKinds.Package, "Runtime")),
            Entry(TransferKinds.Profile, "Labor", TransferState.New, new TransferRef(TransferKinds.Package, "App"))
        };

        var (accepted, rejected) = TransferPlanner.ResolveSelection(
            entries, [TransferRef.KeyOf(TransferKinds.Package, "App"), TransferRef.KeyOf(TransferKinds.Profile, "Labor")], new HashSet<string>());

        Assert.Empty(accepted);
        Assert.Equal(2, rejected.Count);
        Assert.All(rejected, r => Assert.Equal(TransferOutcomes.Failed, r.Outcome));
    }

    [Fact]
    public void Blocked_entries_are_never_imported()
    {
        var entries = new[] { new TransferPreviewEntry(TransferKinds.Package, "X", TransferState.Blocked, [], [], [new TransferNote("kindMismatch", "Apt")]) };

        var (accepted, rejected) = TransferPlanner.ResolveSelection(entries, [TransferRef.KeyOf(TransferKinds.Package, "x")], new HashSet<string>());

        Assert.Empty(accepted);
        Assert.Contains("kindMismatch", rejected.Single().Message);
    }

    [Fact]
    public void Same_names_ignores_order_and_case()
    {
        Assert.True(TransferPlanner.SameNames(["Labor", "Server"], ["server", " labor"]));
        Assert.False(TransferPlanner.SameNames(["Labor"], ["Labor", "Server"]));
    }

    private sealed class FakeSection(string section, object content, string? file = null) : ITransferSection
    {
        public string Section => section;
        public int Order => 0;

        public Task<IReadOnlyList<TransferEntry>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<TransferEntry>>([]);

        public async Task<JsonElement?> ExportAsync(IReadOnlySet<string> selectedKeys, ITransferWriter writer, CancellationToken ct)
        {
            if (file is not null)
            {
                await writer.AddFileAsync(file, _ => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes("zip content"))), ct);
                await writer.AddFileAsync(file, _ => throw new InvalidOperationException("added twice"), ct);
            }

            return JsonSerializer.SerializeToElement(content, TransferBundle.Json);
        }

        public Task<IReadOnlyList<TransferPreviewEntry>> PreviewAsync(JsonElement s, ITransferReader reader, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TransferResultEntry>> ImportAsync(
            JsonElement s, IReadOnlySet<string> selectedKeys, ITransferReader reader, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task Bundle_round_trip_keeps_sections_and_files()
    {
        using var stream = new MemoryStream();
        var at = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        await TransferBundle.WriteAsync(stream, "0.22.0", at,
            [new FakeSection("devices", new { groups = new[] { new { name = "Labor" } } }, "files/a.zip")],
            new HashSet<string>(), CancellationToken.None);

        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var manifest = TransferBundle.ReadManifest(zip);

        Assert.Equal("0.22.0", manifest.OdmVersion);
        Assert.Equal(at, manifest.ExportedAt);
        Assert.Equal("Labor", manifest.Sections["devices"].GetProperty("groups")[0].GetProperty("name").GetString());

        var reader = TransferBundle.Reader(zip);
        Assert.True(reader.HasFile("files/a.zip"));
        Assert.False(reader.HasFile(TransferBundle.ManifestName));

        var target = Path.GetTempFileName();
        try
        {
            await reader.CopyFileAsync("files/a.zip", target, 1024, CancellationToken.None);
            Assert.Equal("zip content", await File.ReadAllTextAsync(target));
            await Assert.ThrowsAsync<InvalidDataException>(() => reader.CopyFileAsync("files/a.zip", target, 3, CancellationToken.None));
        }
        finally
        {
            File.Delete(target);
        }
    }

    private static ZipArchive ZipWith(string manifest)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry(TransferBundle.ManifestName).Open());
            writer.Write(manifest);
        }

        stream.Position = 0;
        return new ZipArchive(stream, ZipArchiveMode.Read);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"format":"something-else","formatVersion":1}""")]
    [InlineData("""{"format":"odm-transfer"}""")]
    [InlineData("""{"format":"odm-transfer","formatVersion":99}""")]
    [InlineData("not json")]
    public void Foreign_or_newer_files_are_rejected(string manifest)
    {
        using var zip = ZipWith(manifest);
        Assert.Throws<InvalidDataException>(() => TransferBundle.ReadManifest(zip));
    }

    [Fact]
    public void Group_comparison_reports_rule_and_description_changes()
    {
        var existing = DeviceGroup.Create("Labor", "Alle", GroupMatchMode.All, [GroupRule.Create(GroupField.Name, MatchOperator.StartsWith, "lab-")]);
        var same = new GroupInput("Labor", "Alle", GroupMatchMode.All, [GroupRule.Create(GroupField.Name, MatchOperator.StartsWith, "lab-")]);
        var other = new GroupInput("Labor", "Neu", GroupMatchMode.All, [GroupRule.Create(GroupField.Name, MatchOperator.StartsWith, "pc-")]);

        Assert.Empty(GroupTransferComparison.Changes(existing, same));
        Assert.Equal(new[] { "description", "rules" }, GroupTransferComparison.Changes(existing, other).Select(c => c.Code));
    }

    [Fact]
    public void Profile_entries_are_parsed_and_compared()
    {
        var (entries, error) = ProfileTransferComparison.Parse(
            [new ProfileItemTransferItem("7-Zip", null, null), new ProfileItemTransferItem("App", "Pinned", "1.2")], 50);

        Assert.Null(error);
        Assert.Equal(VersionPolicy.Latest, entries[0].Policy);
        Assert.Equal("1.2", entries[1].PinnedVersion);
        Assert.True(ProfileTransferComparison.Same(entries,
            [new("7-zip", VersionPolicy.Latest, null), new("app", VersionPolicy.Pinned, "1.2")]));
        Assert.False(ProfileTransferComparison.Same(entries,
            [new("App", VersionPolicy.Pinned, "1.2"), new("7-Zip", VersionPolicy.Latest, null)]));

        Assert.NotNull(ProfileTransferComparison.Parse([], 50).Error);
        Assert.NotNull(ProfileTransferComparison.Parse([new("A", null, null), new("a", null, null)], 50).Error);
        Assert.NotNull(ProfileTransferComparison.Parse([new("A", "Pinned", null)], 50).Error);
    }

    [Fact]
    public void Only_checksums_become_file_paths()
    {
        var sha = new string('a', 64);
        Assert.True(SoftwareTransferPaths.IsSha256(sha));
        Assert.Equal($"files/{sha}.zip", SoftwareTransferPaths.File(sha));
        Assert.False(SoftwareTransferPaths.IsSha256("../../etc/passwd"));
        Assert.False(SoftwareTransferPaths.IsSha256(new string('A', 64)));
    }
}
