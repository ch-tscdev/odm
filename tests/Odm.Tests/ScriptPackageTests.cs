using Odm.Agent.Jobs;
using Odm.Modules.Software.Application;
using Odm.Modules.Software.Domain;

namespace Odm.Tests;

public class ScriptPackageTests
{
    private static readonly IReadOnlySet<string> Secrets = new HashSet<string> { "TOKEN" };

    private static PackageSpecDto Dto(string? install, string? uninstall, string? detect, string? platform = "Linux") =>
        new("ignored", "1.0", null, null, null, null, false, "--ignored", platform, null, install, uninstall, detect);

    private static (bool Ok, PackageSpec Spec, Dictionary<string, string[]> Errors) Validate(PackageSpecDto dto)
    {
        var ok = PackageSpecValidator.TryValidate(PackageKind.Script, dto, Secrets, out var spec, out var errors);
        return (ok, spec, errors);
    }

    [Fact]
    public void Scripts_are_normalized_and_other_fields_dropped()
    {
        var (ok, spec, errors) = Validate(Dto("\r\napt-get install -y foo\r\n\r\n", "apt-get remove -y foo", "dpkg -s foo"));

        Assert.True(ok, string.Join("; ", errors.SelectMany(e => e.Value)));
        Assert.Equal("apt-get install -y foo\n", spec.InstallScript);
        Assert.Equal("dpkg -s foo\n", spec.DetectScript);
        Assert.Null(spec.Identifier);
        Assert.Null(spec.Version);
        Assert.Null(spec.Arguments);
        Assert.True(spec.IsLinuxPlatform);
        Assert.True(spec.AutoUpdate); // no version: re-run regularly (detection)
    }

    [Theory]
    [InlineData(null, "x", "x", "installScript")]
    [InlineData("x", "  ", "x", "uninstallScript")]
    [InlineData("x", "x", null, "detectScript")]
    [InlineData("x {{secret:UNKNOWN}}", "x", "x", "installScript")]
    public void All_three_scripts_are_required_and_checked(string? install, string? uninstall, string? detect, string field)
    {
        var (ok, _, errors) = Validate(Dto(install, uninstall, detect));

        Assert.False(ok);
        Assert.True(errors.ContainsKey(field));
    }

    [Fact]
    public void Scripts_have_a_size_limit()
    {
        var big = new string('x', PackageSpecValidator.MaxScriptLength + 1);
        Assert.False(Validate(Dto(big, "x", "x")).Ok);
    }

    [Fact]
    public void Known_secrets_are_allowed_and_count_as_used()
    {
        var (ok, spec, _) = Validate(Dto("curl -H 'Authorization: {{secret:TOKEN}}' https://x", "x", "x"));

        Assert.True(ok);
        Assert.Contains("TOKEN", SecretReferences.Extract(spec.SecretText));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Windows", true)]
    [InlineData("Linux", false)]
    public void Platform_decides_where_the_script_runs(string? platform, bool windows)
    {
        var (ok, spec, _) = Validate(Dto("x", "x", "x", platform));

        Assert.True(ok);
        Assert.Equal(windows, PackageKind.Script.RunsOnWindows(spec));
        Assert.True(PackageKind.Script.HasRevisions());
        Assert.False(PackageKind.Script.IsPackageManager());
    }

    [Theory]
    [InlineData("installed\n4.9.2\n", "4.9.2")]
    [InlineData("1.2.3-1ubuntu1\n\n", "1.2.3-1ubuntu1")]
    [InlineData("found it\n", null)]
    [InlineData("", null)]
    public void Detection_output_can_name_the_version(string output, string? version) =>
        Assert.Equal(version, InstallScriptJobHandler.VersionFromDetection(output));

    [Fact]
    public void Wrappers_stop_at_the_first_error()
    {
        Assert.StartsWith("#!/bin/bash\nset -euo pipefail\n", InstallScriptJobHandler.BashScript("true\r\n"));
        Assert.DoesNotContain("\r", InstallScriptJobHandler.BashScript("a\r\nb"));

        var ps = InstallScriptJobHandler.PowerShellScript("a\nb");
        Assert.StartsWith("$ErrorActionPreference = 'Stop'\r\n", ps);
        Assert.EndsWith("a\r\nb", ps);
    }

    // The flow with real bash (CI runs on Linux): detection frames every run.
    private static (InstallScriptJobHandler.Runner Runner, string Marker, string Directory) LinuxRunner(
        IReadOnlyDictionary<string, string>? secrets = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "odm-script-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var runner = new InstallScriptJobHandler.Runner(directory, linux: true, secrets ?? new Dictionary<string, string>());
        return (runner, Path.Combine(directory, "installed"), directory);
    }

    private static JobScripts MarkerScripts(string marker) => new(
        Install: $"touch '{marker}'",
        Uninstall: $"rm -f '{marker}'",
        Detect: $"test -f '{marker}'\necho 2.0.1");

    [Fact]
    public async Task Install_runs_only_when_detection_reports_missing()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var (runner, marker, directory) = LinuxRunner();
        try
        {
            var first = await InstallScriptJobHandler.InstallAsync(runner, MarkerScripts(marker), TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.True(first.Success, first.Output);
            Assert.True(File.Exists(marker));
            Assert.Contains("Install script: exit code 0", first.Output);
            Assert.EndsWith("ODM-Installed-Version: 2.0.1", first.Output);

            var second = await InstallScriptJobHandler.InstallAsync(runner, MarkerScripts(marker), TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.True(second.Success);
            Assert.Contains("Nothing to do", second.Output);
            Assert.DoesNotContain("Install script:", second.Output);

            var removed = await InstallScriptJobHandler.UninstallAsync(runner, MarkerScripts(marker), TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.True(removed.Success, removed.Output);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Install_fails_when_detection_does_not_confirm()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var (runner, marker, directory) = LinuxRunner();
        try
        {
            var scripts = MarkerScripts(marker) with { Install = "echo pretending" };
            var outcome = await InstallScriptJobHandler.InstallAsync(runner, scripts, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.False(outcome.Success);
            Assert.Contains("detection script does not find the software", outcome.Output);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Bash_stops_at_the_first_failing_command_and_substitutes_secrets()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var (runner, marker, directory) = LinuxRunner(new Dictionary<string, string> { ["TOKEN"] = "s3cret" });
        try
        {
            var failing = await runner.RunAsync("install", $"false\ntouch '{marker}'", TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.NotEqual(0, failing.ExitCode);
            Assert.False(File.Exists(marker));

            var unset = await runner.RunAsync("install", "echo \"$UNDEFINED_VARIABLE\"", TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.NotEqual(0, unset.ExitCode);

            var secret = await runner.RunAsync("install", "echo '{{secret:TOKEN}}'", TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.Equal(0, secret.ExitCode);
            Assert.Contains("s3cret", secret.Output);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
