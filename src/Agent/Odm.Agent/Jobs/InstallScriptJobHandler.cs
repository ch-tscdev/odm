using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Odm.Agent.Os;
using Odm.Agent.Repo;

namespace Odm.Agent.Jobs;

/// <summary>Content of the job (counterpart of the server). The scripts themselves are fetched separately.</summary>
public sealed record InstallScriptPayload(Guid VersionId, string PackageName, bool Linux, int TimeoutMinutes, bool Uninstall = false);

/// <summary>Scripts of the revision the job was issued for (counterpart of the server's JobScriptsDto).</summary>
public sealed record JobScripts(string Install, string Uninstall, string Detect);

/// <summary>
/// Script packages: bash on Linux, Windows PowerShell 5.1 on Windows. The detection script decides (exit code 0 =
/// installed) and frames every run:
/// install = detect → (only if missing) install script → detect must now report installed;
/// uninstall = detect → (only if present) uninstall script → detect must now report missing.
/// So a job delivered twice, or the regular re-run of the server, changes nothing on a device in the desired state.
/// </summary>
public sealed partial class InstallScriptJobHandler(ILogger<InstallScriptJobHandler> logger) : IJobHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Windows installers: 1641 and 3010 mean "succeeded, restart required".
    private static readonly HashSet<int> WindowsSuccessCodes = [0, 1641, 3010];

    private static readonly TimeSpan DetectTimeout = TimeSpan.FromMinutes(5);

    private const int OutputPerStep = 20_000;

    public string Type => "install-script";

    public async Task<JobOutcome> HandleAsync(ServerJob job, JobContext context, CancellationToken ct)
    {
        InstallScriptPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<InstallScriptPayload>(job.Payload ?? "", Json);
        }
        catch (JsonException)
        {
            payload = null;
        }

        if (payload is null)
        {
            return new JobOutcome(false, "Invalid job content.");
        }

        if (payload.Linux != OperatingSystem.IsLinux() || !(OperatingSystem.IsLinux() || OperatingSystem.IsWindows()))
        {
            return new JobOutcome(false, payload.Linux
                ? "This script package is written for Linux (bash)."
                : "This script package is written for Windows (PowerShell).");
        }

        var scripts = await context.Server.GetJobScriptsAsync(context.State, job.Id, ct);

        IReadOnlyDictionary<string, string> secrets = new Dictionary<string, string>();
        if (SecretSubstitution.HasReferences(scripts.Install) || SecretSubstitution.HasReferences(scripts.Uninstall) ||
            SecretSubstitution.HasReferences(scripts.Detect))
        {
            secrets = await context.Server.ResolveSecretsAsync(context.State, job.Id, ct);
        }

        // Scripts (with secrets) are written to the protected working directory and removed afterwards.
        var workDirectory = context.Store.CreateWorkDirectory(job.Id);
        try
        {
            var runner = new Runner(workDirectory, payload.Linux, secrets);
            var timeout = TimeSpan.FromMinutes(Math.Clamp(payload.TimeoutMinutes, 1, 24 * 60));
            var outcome = payload.Uninstall
                ? await UninstallAsync(runner, scripts, timeout, ct)
                : await InstallAsync(runner, scripts, timeout, ct);

            // Package name and result only: script content and output may contain secrets.
            logger.LogInformation("Script package {Package}: {Action} {Result}.",
                payload.PackageName.ReplaceLineEndings(" "), payload.Uninstall ? "uninstall" : "install",
                outcome.Success ? "succeeded" : "failed");
            return outcome with { Output = SecretSubstitution.Redact(outcome.Output, secrets.Values) };
        }
        finally
        {
            TryDelete(workDirectory);
        }
    }

    public static async Task<JobOutcome> InstallAsync(Runner runner, JobScripts scripts, TimeSpan timeout, CancellationToken ct)
    {
        var report = new StringBuilder();
        var before = await runner.RunAsync("detect", scripts.Detect, DetectTimeout, ct);
        if (before.ExitCode == 0 && !before.TimedOut)
        {
            report.AppendLine("Detection script: installed (exit code 0). Nothing to do.");
            AppendOutput(report, before);
            return new JobOutcome(true, InstalledVersion.AppendMarker(report.ToString(), VersionFromDetection(before.Output)));
        }

        report.AppendLine($"Detection script: not installed ({Describe(before)}).");
        var install = await runner.RunAsync("install", scripts.Install, timeout, ct);
        var succeeded = !install.TimedOut && (runner.Linux ? install.ExitCode == 0 : WindowsSuccessCodes.Contains(install.ExitCode));
        report.AppendLine($"Install script: {Describe(install)}{(install.ExitCode is 1641 or 3010 ? " (restart required)" : "")}.");
        AppendOutput(report, install);
        if (!succeeded)
        {
            return new JobOutcome(false, report.ToString().TrimEnd());
        }

        var after = await runner.RunAsync("detect", scripts.Detect, DetectTimeout, ct);
        if (after.ExitCode != 0 || after.TimedOut)
        {
            report.AppendLine($"Detection script after installation: still not installed ({Describe(after)}).");
            report.AppendLine("The install script succeeded, but the detection script does not find the software.");
            AppendOutput(report, after);
            return new JobOutcome(false, report.ToString().TrimEnd());
        }

        report.AppendLine("Detection script after installation: installed.");
        return new JobOutcome(true, InstalledVersion.AppendMarker(report.ToString(), VersionFromDetection(after.Output)));
    }

    public static async Task<JobOutcome> UninstallAsync(Runner runner, JobScripts scripts, TimeSpan timeout, CancellationToken ct)
    {
        var report = new StringBuilder();
        var before = await runner.RunAsync("detect", scripts.Detect, DetectTimeout, ct);
        if (before.ExitCode != 0 && !before.TimedOut)
        {
            report.AppendLine($"Detection script: not installed ({Describe(before)}). Nothing to do.");
            return new JobOutcome(true, report.ToString().TrimEnd());
        }

        report.AppendLine($"Detection script: installed ({Describe(before)}).");
        var uninstall = await runner.RunAsync("uninstall", scripts.Uninstall, timeout, ct);
        var succeeded = !uninstall.TimedOut && (runner.Linux ? uninstall.ExitCode == 0 : WindowsSuccessCodes.Contains(uninstall.ExitCode));
        report.AppendLine($"Uninstall script: {Describe(uninstall)}.");
        AppendOutput(report, uninstall);
        if (!succeeded)
        {
            return new JobOutcome(false, report.ToString().TrimEnd());
        }

        var after = await runner.RunAsync("detect", scripts.Detect, DetectTimeout, ct);
        if (after.ExitCode == 0 && !after.TimedOut)
        {
            report.AppendLine("Detection script after uninstallation: still installed (exit code 0).");
            report.AppendLine("The uninstall script succeeded, but the detection script still finds the software.");
            return new JobOutcome(false, report.ToString().TrimEnd());
        }

        report.AppendLine("Detection script after uninstallation: not installed.");
        return new JobOutcome(true, report.ToString().TrimEnd());
    }

    [GeneratedRegex(@"^[0-9][0-9A-Za-z.+:~_\-]{0,63}$")]
    private static partial Regex VersionPattern();

    /// <summary>
    /// If the last line the detection script prints looks like a version ("4.9.2", "1.2.3-1ubuntu1"), ODM shows it as
    /// the installed version. Anything else is ignored.
    /// </summary>
    public static string? VersionFromDetection(string output)
    {
        var last = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
        return last is not null && VersionPattern().IsMatch(last) ? last : null;
    }

    private static string Describe(ProcessRunner.Result result) =>
        result.TimedOut ? "timed out" : $"exit code {result.ExitCode}";

    private static void AppendOutput(StringBuilder report, ProcessRunner.Result result)
    {
        var text = (result.Output + result.Error).TrimEnd();
        if (text.Length == 0)
        {
            return;
        }

        if (text.Length > OutputPerStep)
        {
            text = "…" + text[^OutputPerStep..];
        }

        report.AppendLine(text);
    }

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception)
        {
            // Best effort; leftovers stay in the protected working directory.
        }
    }

    /// <summary>Writes a script into the working directory and runs it with the platform's interpreter.</summary>
    public sealed class Runner(string directory, bool linux, IReadOnlyDictionary<string, string> secrets)
    {
        public bool Linux => linux;

        public Task<ProcessRunner.Result> RunAsync(string name, string script, TimeSpan timeout, CancellationToken ct)
        {
            var text = SecretSubstitution.Apply(script, secrets);
            return linux ? RunBashAsync(name, text, timeout, ct) : RunPowerShellAsync(name, text, timeout, ct);
        }

        private async Task<ProcessRunner.Result> RunBashAsync(string name, string script, TimeSpan timeout, CancellationToken ct)
        {
            var path = Path.Combine(directory, name + ".sh");
            await File.WriteAllTextAsync(path, BashScript(script), new UTF8Encoding(false), ct);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var environment = new Dictionary<string, string>
            {
                ["DEBIAN_FRONTEND"] = "noninteractive",
                ["NEEDRESTART_MODE"] = "a"
            };
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HOME")))
            {
                environment["HOME"] = "/root"; // a systemd service has no HOME
            }

            return await ProcessRunner.RunAsync("/bin/bash", [path], timeout, ct, environment, directory);
        }

        private async Task<ProcessRunner.Result> RunPowerShellAsync(string name, string script, TimeSpan timeout, CancellationToken ct)
        {
            var path = Path.Combine(directory, name + ".ps1");

            // Windows PowerShell 5.1 reads scripts without BOM as ANSI: the BOM keeps umlauts intact.
            await File.WriteAllTextAsync(path, PowerShellScript(script), new UTF8Encoding(true), ct);
            var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            return await ProcessRunner.RunAsync(
                powershell, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", path],
                timeout, ct, null, directory);
        }
    }

    /// <summary>Stops at the first failing command, unset variable or failing pipe stage.</summary>
    public static string BashScript(string script) =>
        "#!/bin/bash\nset -euo pipefail\n" + script.Replace("\r\n", "\n");

    /// <summary>Stops at the first error (cmdlets); no progress bars in the captured output.</summary>
    public static string PowerShellScript(string script) =>
        ("$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n" + script.Replace("\r\n", "\n"))
        .Replace("\n", "\r\n");
}
