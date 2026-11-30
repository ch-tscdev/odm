using Odm.Agent.Os;

namespace Odm.Agent.Repo;

/// <summary>
/// Keeps a pinned APT/RPM package at its version: without a lock the operating system updates (apt-get upgrade,
/// dnf upgrade) would upgrade it like any other package. APT: apt-mark hold/unhold. RPM: the versionlock command of
/// dnf/yum (built into dnf5, a plugin for dnf4/yum); without it the job succeeds with a warning.
/// The lock is released before every ODM run on the package (version change, switch to "latest", uninstall) and set
/// again after a successful installation of a pinned version.
/// </summary>
public static class VersionLock
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    public static List<string> AptMarkArguments(bool hold, string package) => [hold ? "hold" : "unhold", package];

    public static List<string> RpmVersionlockArguments(bool add, string package) => ["versionlock", add ? "add" : "delete", package];

    /// <summary>Best effort: a package that is not held (or not known yet) is fine.</summary>
    public static async Task ReleaseAptAsync(string package, IReadOnlyDictionary<string, string> env, CancellationToken ct)
    {
        if (ToolLocator.Linux("apt-mark") is { } aptMark)
        {
            await ProcessRunner.RunAsync(aptMark, AptMarkArguments(false, package), Timeout, ct, env);
        }
    }

    /// <summary>Null on success, otherwise the reason (the job then fails: an unlocked pin would drift silently).</summary>
    public static async Task<string?> HoldAptAsync(string package, IReadOnlyDictionary<string, string> env, CancellationToken ct)
    {
        var aptMark = ToolLocator.Linux("apt-mark");
        if (aptMark is null)
        {
            return "apt-mark is not available: the pinned version cannot be held.";
        }

        var result = await ProcessRunner.RunAsync(aptMark, AptMarkArguments(true, package), Timeout, ct, env);
        return result.ExitCode == 0 && !result.TimedOut
            ? null
            : $"apt-mark hold {package} failed (exit code {result.ExitCode}): {(result.Output + result.Error).Trim()}";
    }

    private static async Task<bool> RpmLockAvailableAsync(string manager, CancellationToken ct)
    {
        var probe = await ProcessRunner.RunAsync(manager, ["versionlock", "list"], Timeout, ct);
        return probe.ExitCode == 0 && !probe.TimedOut;
    }

    public static async Task ReleaseRpmAsync(string manager, string package, CancellationToken ct)
    {
        if (await RpmLockAvailableAsync(manager, ct))
        {
            await ProcessRunner.RunAsync(manager, RpmVersionlockArguments(false, package), Timeout, ct);
        }
    }

    /// <summary>Text for the job output: what was done, or a warning if the lock is not possible on this device.</summary>
    public static async Task<string> LockRpmAsync(string manager, string package, CancellationToken ct)
    {
        var name = Path.GetFileName(manager);
        if (!await RpmLockAvailableAsync(manager, ct))
        {
            return $"Warning: \"{name} versionlock\" is not available, so operating system updates can upgrade {package}. " +
                   "Install python3-dnf-plugin-versionlock (dnf) or yum-plugin-versionlock (yum) to keep the pinned version.";
        }

        var result = await ProcessRunner.RunAsync(manager, RpmVersionlockArguments(true, package), Timeout, ct);
        return result.ExitCode == 0
            ? $"Version locked ({name} versionlock add {package})."
            : $"Warning: {name} versionlock add {package} failed (exit code {result.ExitCode}); operating system updates can upgrade it.";
    }
}
