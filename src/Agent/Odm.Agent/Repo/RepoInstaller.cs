using Odm.Agent.Os;

namespace Odm.Agent.Repo;

/// <summary>Content of the job "install-repo" (counterpart of the server).</summary>
public sealed record InstallRepoPayload(
    string Manager, string Identifier, string? Version, string? Scope, string? Source, string? Remote,
    string? Channel, bool Classic, string? Arguments, int TimeoutMinutes, bool Uninstall = false,
    string? Environment = null);

public sealed record RepoResult(bool Success, string Output);

/// <summary>
/// Installs or updates a package through the device's package manager. All calls are
/// non-interactive ("unattended"). Without a pinned version the package is brought to the latest version.
/// </summary>
public static class RepoInstaller
{
    // Winget: 0x8A15002B = no applicable update (already up to date), 0x8A150061 = already installed.
    private static readonly HashSet<int> WingetOk = [0, unchecked((int)0x8A15002B), unchecked((int)0x8A150061), 1641, 3010];
    private static readonly HashSet<int> ChocolateyOk = [0, 1641, 3010];

    private static readonly IReadOnlyDictionary<string, string> AptEnvironment = new Dictionary<string, string>
    {
        ["DEBIAN_FRONTEND"] = "noninteractive",
        ["NEEDRESTART_MODE"] = "a",
        ["LC_ALL"] = "C"
    };

    private static readonly IReadOnlyDictionary<string, string> RpmEnvironment = new Dictionary<string, string>
    {
        ["LC_ALL"] = "C"
    };

    // Winget: 0x8A150014 = no installed package found (already removed).
    private static readonly HashSet<int> WingetRemoveOk = [0, unchecked((int)0x8A150014), 1641, 3010];

    /// <summary>
    /// Environment of an APT run: the package's own variables, then the fixed ones on top (they keep the run
    /// unattended and the output parseable, so the package cannot override them).
    /// </summary>
    public static IReadOnlyDictionary<string, string> AptEnvironmentWith(IReadOnlyDictionary<string, string>? own) =>
        Merge(own, AptEnvironment);

    /// <summary>Environment of a dnf/yum run: the package's own variables, LC_ALL=C on top (readable output).</summary>
    public static IReadOnlyDictionary<string, string> RpmEnvironmentWith(IReadOnlyDictionary<string, string>? own) =>
        Merge(own, RpmEnvironment);

    private static Dictionary<string, string> Merge(IReadOnlyDictionary<string, string>? own, IReadOnlyDictionary<string, string> fixedValues)
    {
        var merged = new Dictionary<string, string>(own ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        foreach (var (key, value) in fixedValues)
        {
            merged[key] = value;
        }

        return merged;
    }

    public static async Task<RepoResult> RunAsync(
        InstallRepoPayload p, IReadOnlyList<string> extra, TimeSpan timeout, CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        try
        {
            var env = p.Manager == "Rpm" ? RpmEnvironmentWith(environment) : AptEnvironmentWith(environment);
            if (p.Uninstall)
            {
                return await UninstallAsync(p, env, timeout, ct);
            }

            var result = await InstallOrUpdateAsync(p, extra, env, timeout, ct);
            if (!result.Success)
            {
                return result;
            }

            // Report the version the package manager actually installed (shown in ODM instead of the revision label).
            var version = await InstalledVersion.QueryAsync(p, (file, args, limit) => Exec(p, file, args, limit, ct), ct);
            return result with { Output = InstalledVersion.AppendMarker(result.Output, version) };
        }
        catch (UserContextException ex)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>Scope "user" (Winget, Flatpak) runs in the context of the signed-in user instead of the agent's.</summary>
    public static bool RunsAsUser(InstallRepoPayload p) => p.Scope == "user" && p.Manager is "Winget" or "Flatpak";

    private static Task<ProcessRunner.Result> Exec(
        InstallRepoPayload p, string file, IEnumerable<string> arguments, TimeSpan timeout, CancellationToken ct) =>
        RunsAsUser(p)
            ? UserProcessRunner.RunAsync(p.Manager == "Winget" ? "winget" : file, arguments, timeout, ct)
            : ProcessRunner.RunAsync(file, arguments, timeout, ct, p.Manager == "Winget" ? ToolLocator.WingetEnvironment(file) : null);

    /// <summary>0xC0000135 STATUS_DLL_NOT_FOUND: winget.exe itself could not start.</summary>
    public const int DllNotFound = unchecked((int)0xC0000135);

    private const string WingetDllHint =
        "winget could not start: a DLL it needs is missing (0xC0000135). As SYSTEM this is usually the Visual C++ runtime. " +
        "Install the Microsoft Visual C++ 2015-2022 Redistributable (x64) on the device, e.g. as a PSADT package, and make it a " +
        "dependency of the Winget packages; updating App Installer can help as well.";

    private static Task<RepoResult> InstallOrUpdateAsync(
        InstallRepoPayload p, IReadOnlyList<string> extra, IReadOnlyDictionary<string, string> env, TimeSpan timeout,
        CancellationToken ct) => p.Manager switch
    {
        "Winget" => WingetAsync(p, extra, timeout, ct),
        "Chocolatey" => ChocolateyAsync(p, extra, timeout, ct),
        "Apt" => AptAsync(p, extra, env, timeout, ct),
        "Rpm" => RpmAsync(p, extra, env, timeout, ct),
        "Flatpak" => FlatpakAsync(p, extra, timeout, ct),
        "Snap" => SnapAsync(p, extra, timeout, ct),
        _ => Task.FromResult(Fail($"Unknown package manager '{p.Manager}'."))
    };

    // ---- Arguments (pure, without starting a process) ----

    public static List<string> WingetArguments(InstallRepoPayload p, IReadOnlyList<string> extra)
    {
        List<string> args =
        [
            "install", "--id", p.Identifier, "--exact",
            "--silent", "--disable-interactivity",
            "--accept-package-agreements", "--accept-source-agreements",
            "--scope", p.Scope == "user" ? "user" : "machine"
        ];
        if (p.Source is not null) args.AddRange(["--source", p.Source]);
        if (p.Version is not null) args.AddRange(["--version", p.Version]);
        args.AddRange(extra);
        return args;
    }

    public static List<string> ChocolateyArguments(InstallRepoPayload p, IReadOnlyList<string> extra)
    {
        // "upgrade" installs missing packages and updates existing ones
        List<string> args = ["upgrade", p.Identifier, "-y", "--no-progress"];
        if (p.Version is not null) args.AddRange(["--version", p.Version, "--allow-downgrade"]);
        if (p.Source is not null) args.AddRange(["--source", p.Source]);
        args.AddRange(extra);
        return args;
    }

    public static List<string> AptArguments(InstallRepoPayload p, IReadOnlyList<string> extra)
    {
        List<string> args = ["install", "-y", "-q"];
        if (p.Version is not null) args.Add("--allow-downgrades");
        args.AddRange(extra);
        args.Add(p.Version is null ? p.Identifier : $"{p.Identifier}={p.Version}");
        return args;
    }

    public static List<string> RpmArguments(string manager, bool installed, InstallRepoPayload p, IReadOnlyList<string> extra)
    {
        // Pinned version: always "install name-version". Otherwise: update an existing package, install a missing one.
        var verb = p.Version is null && installed ? (manager == "yum" ? "update" : "upgrade") : "install";
        List<string> args = ["-y", verb];
        args.AddRange(extra);
        args.Add(p.Version is null ? p.Identifier : $"{p.Identifier}-{p.Version}");
        return args;
    }

    public static List<string> FlatpakInstallArguments(InstallRepoPayload p, IReadOnlyList<string> extra)
    {
        List<string> args = ["install", "-y", "--noninteractive", ScopeFlag(p), p.Remote ?? "flathub", p.Identifier];
        args.AddRange(extra);
        return args;
    }

    public static List<string> FlatpakUpdateArguments(InstallRepoPayload p, IReadOnlyList<string> extra)
    {
        // For Flatpak a "version" is a commit ID.
        List<string> args = ["update", "-y", "--noninteractive", ScopeFlag(p)];
        if (p.Version is not null) args.Add($"--commit={p.Version}");
        args.AddRange(extra);
        args.Add(p.Identifier);
        return args;
    }

    public static List<string> SnapArguments(bool installed, InstallRepoPayload p, IReadOnlyList<string> extra)
    {
        // For Snap a "version" is a revision number.
        List<string> args = [installed ? "refresh" : "install", p.Identifier];
        if (p.Channel is not null) args.Add($"--channel={p.Channel}");
        if (p.Version is not null) args.Add($"--revision={p.Version}");
        if (p.Classic && !installed) args.Add("--classic");
        args.AddRange(extra);
        return args;
    }

    // ---- Deinstallation ----

    public static List<string> WingetUninstallArguments(InstallRepoPayload p) =>
        ["uninstall", "--id", p.Identifier, "--exact", "--silent", "--disable-interactivity", "--accept-source-agreements"];

    public static List<string> ChocolateyUninstallArguments(InstallRepoPayload p) =>
        ["uninstall", p.Identifier, "-y", "--no-progress"];

    public static List<string> AptUninstallArguments(InstallRepoPayload p) => ["remove", "-y", "-q", p.Identifier];

    public static List<string> RpmUninstallArguments(InstallRepoPayload p) => ["-y", "remove", p.Identifier];

    public static List<string> FlatpakUninstallArguments(InstallRepoPayload p) =>
        ["uninstall", "-y", "--noninteractive", ScopeFlag(p), p.Identifier];

    public static List<string> SnapUninstallArguments(InstallRepoPayload p) => ["remove", p.Identifier];

    private static async Task<RepoResult> UninstallAsync(
        InstallRepoPayload p, IReadOnlyDictionary<string, string> env, TimeSpan timeout, CancellationToken ct)
    {
        switch (p.Manager)
        {
            case "Winget":
            {
                var exe = RunsAsUser(p) ? "winget" : ToolLocator.Winget();
                return exe is null
                    ? Fail("winget was not found (App Installer is missing or not available to the SYSTEM account).")
                    : WingetSummary(await Exec(p, exe, WingetUninstallArguments(p), timeout, ct), WingetRemoveOk);
            }
            case "Chocolatey":
            {
                var exe = ToolLocator.Chocolatey();
                return exe is null
                    ? Fail("Chocolatey is not installed on this device.")
                    : Summarize(await ProcessRunner.RunAsync(exe, ChocolateyUninstallArguments(p), timeout, ct), ChocolateyOk);
            }
            case "Apt":
            {
                var apt = ToolLocator.Linux("apt-get");
                if (apt is null)
                {
                    return Fail("apt-get is not available on this device (not a DEB based distribution).");
                }

                await VersionLock.ReleaseAptAsync(p.Identifier, env, ct); // a held package cannot be removed
                return Summarize(await ProcessRunner.RunAsync(apt, AptUninstallArguments(p), timeout, ct, env), [0]);
            }
            case "Rpm":
            {
                var manager = ToolLocator.Linux("dnf") ?? ToolLocator.Linux("yum");
                if (manager is null)
                {
                    return Fail("dnf/yum is not available on this device (not an RPM based distribution).");
                }

                await VersionLock.ReleaseRpmAsync(manager, p.Identifier, ct);
                return Summarize(await ProcessRunner.RunAsync(manager, RpmUninstallArguments(p), timeout, ct, env), [0]);
            }
            case "Flatpak":
            {
                var flatpak = ToolLocator.Linux("flatpak");
                return flatpak is null
                    ? Fail("Flatpak is not installed on this device.")
                    : Summarize(await Exec(p, flatpak, FlatpakUninstallArguments(p), timeout, ct), [0]);
            }
            case "Snap":
            {
                var snap = ToolLocator.Linux("snap");
                return snap is null
                    ? Fail("snap is not installed on this device.")
                    : Summarize(await ProcessRunner.RunAsync(snap, SnapUninstallArguments(p), timeout, ct), [0]);
            }
            default:
                return Fail($"Unknown package manager '{p.Manager}'.");
        }
    }

    private static string ScopeFlag(InstallRepoPayload p) => p.Scope == "user" ? "--user" : "--system";

    // ---- Execution ----

    /// <summary>
    /// Winget 0x8A150114 (APPINSTALLER_CLI_ERROR_INSTALL_UPGRADE_NOT_SUPPORTED): the package is installed, but its manifest
    /// forbids upgrading it through Winget (e.g. Chocolatey, which updates itself).
    /// </summary>
    public const int WingetUpgradeNotSupported = unchecked((int)0x8A150114);

    private static async Task<RepoResult> WingetAsync(InstallRepoPayload p, IReadOnlyList<string> extra, TimeSpan timeout, CancellationToken ct)
    {
        var exe = RunsAsUser(p) ? "winget" : ToolLocator.Winget();
        if (exe is null)
        {
            return Fail("winget was not found (App Installer is missing or not available to the SYSTEM account).");
        }

        var result = await Exec(p, exe, WingetArguments(p, extra), timeout, ct);
        return WingetUpgradeRefusedIsFine(p, result.ExitCode)
            ? new RepoResult(true, $"{result.Output.TrimEnd()}\nInstalled. Winget cannot upgrade this package; the publisher's own update mechanism keeps it current.")
            : WingetSummary(result, WingetOk);
    }

    private static RepoResult WingetSummary(ProcessRunner.Result result, IReadOnlyCollection<int> successCodes)
    {
        var summary = Summarize(result, successCodes);
        return result.ExitCode == DllNotFound ? Fail($"{summary.Output}\n{WingetDllHint}") : summary;
    }

    /// <summary>
    /// Without a pinned version the desired state is "installed": an upgrade refused by the manifest is no failure.
    /// With a pinned version it is, because the requested version is not installed.
    /// </summary>
    public static bool WingetUpgradeRefusedIsFine(InstallRepoPayload p, int exitCode) =>
        exitCode == WingetUpgradeNotSupported && string.IsNullOrEmpty(p.Version);

    private static async Task<RepoResult> ChocolateyAsync(InstallRepoPayload p, IReadOnlyList<string> extra, TimeSpan timeout, CancellationToken ct)
    {
        var exe = ToolLocator.Chocolatey();
        return exe is null
            ? Fail("Chocolatey is not installed on this device.")
            : Summarize(await ProcessRunner.RunAsync(exe, ChocolateyArguments(p, extra), timeout, ct), ChocolateyOk);
    }

    private static async Task<RepoResult> AptAsync(
        InstallRepoPayload p, IReadOnlyList<string> extra, IReadOnlyDictionary<string, string> aptEnv, TimeSpan timeout,
        CancellationToken ct)
    {
        var apt = ToolLocator.Linux("apt-get");
        if (apt is null)
        {
            return Fail("apt-get is not available on this device (not a DEB based distribution).");
        }

        var update = await ProcessRunner.RunAsync(apt, ["update", "-q"], timeout, ct, aptEnv);
        if (update.ExitCode != 0)
        {
            return Summarize(update, [0], "apt-get update");
        }

        // Release a hold from an earlier pin first: a held package cannot be changed (new pin, "latest").
        await VersionLock.ReleaseAptAsync(p.Identifier, aptEnv, ct);
        var install = Summarize(await ProcessRunner.RunAsync(apt, AptArguments(p, extra), timeout, ct, aptEnv), [0]);
        if (!install.Success || p.Version is null)
        {
            return install;
        }

        // Pinned version: hold it, otherwise the operating system updates would upgrade it.
        var holdError = await VersionLock.HoldAptAsync(p.Identifier, aptEnv, ct);
        return holdError is null
            ? install with { Output = $"{install.Output}\nVersion held (apt-mark hold {p.Identifier})." }
            : Fail($"{install.Output}\n{holdError}");
    }

    private static async Task<RepoResult> RpmAsync(
        InstallRepoPayload p, IReadOnlyList<string> extra, IReadOnlyDictionary<string, string> env, TimeSpan timeout, CancellationToken ct)
    {
        var manager = ToolLocator.Linux("dnf") ?? ToolLocator.Linux("yum");
        var rpm = ToolLocator.Linux("rpm");
        if (manager is null || rpm is null)
        {
            return Fail("dnf/yum and rpm are not available on this device (not an RPM based distribution).");
        }

        var installed = (await ProcessRunner.RunAsync(rpm, ["-q", p.Identifier], TimeSpan.FromMinutes(2), ct)).ExitCode == 0;
        var name = Path.GetFileName(manager);
        await VersionLock.ReleaseRpmAsync(manager, p.Identifier, ct);
        var install = Summarize(await ProcessRunner.RunAsync(manager, RpmArguments(name, installed, p, extra), timeout, ct, env), [0]);
        if (!install.Success || p.Version is null)
        {
            return install;
        }

        return install with { Output = $"{install.Output}\n{await VersionLock.LockRpmAsync(manager, p.Identifier, ct)}" };
    }

    private static async Task<RepoResult> FlatpakAsync(InstallRepoPayload p, IReadOnlyList<string> extra, TimeSpan timeout, CancellationToken ct)
    {
        var flatpak = ToolLocator.Linux("flatpak");
        if (flatpak is null)
        {
            return Fail("Flatpak is not installed on this device.");
        }

        var installed = (await Exec(
            p, flatpak, ["info", ScopeFlag(p), p.Identifier], TimeSpan.FromMinutes(2), ct)).ExitCode == 0;

        if (installed)
        {
            return Summarize(await Exec(p, flatpak, FlatpakUpdateArguments(p, extra), timeout, ct), [0]);
        }

        var install = await Exec(p, flatpak, FlatpakInstallArguments(p, extra), timeout, ct);
        if (install.ExitCode != 0 || p.Version is null)
        {
            return Summarize(install, [0]);
        }

        // Pinned version (commit): bring to that state after installation
        return Summarize(await Exec(p, flatpak, FlatpakUpdateArguments(p, []), timeout, ct), [0]);
    }

    private static async Task<RepoResult> SnapAsync(InstallRepoPayload p, IReadOnlyList<string> extra, TimeSpan timeout, CancellationToken ct)
    {
        var snap = ToolLocator.Linux("snap");
        if (snap is null)
        {
            return Fail("snap is not installed on this device.");
        }

        var installed = (await ProcessRunner.RunAsync(snap, ["list", p.Identifier], TimeSpan.FromMinutes(2), ct)).ExitCode == 0;
        return Summarize(await ProcessRunner.RunAsync(snap, SnapArguments(installed, p, extra), timeout, ct), [0]);
    }

    private static RepoResult Summarize(ProcessRunner.Result result, IReadOnlyCollection<int> successCodes, string? step = null)
    {
        var prefix = step is null ? "" : $"{step}: ";
        if (result.TimedOut)
        {
            return Fail($"{prefix}Timed out.\n{Tail(result)}");
        }

        var ok = successCodes.Contains(result.ExitCode);
        return new RepoResult(ok, $"{prefix}Exit code {result.ExitCode}{(ok ? "" : " (error)")}\n{Tail(result)}".TrimEnd());
    }

    private static string Tail(ProcessRunner.Result result)
    {
        var text = (result.Output + "\n" + result.Error).Trim();
        return text.Length <= 60000 ? text : text[^60000..];
    }

    private static RepoResult Fail(string message) => new(false, message);
}
