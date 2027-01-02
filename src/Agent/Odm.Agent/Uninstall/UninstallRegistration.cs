using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Extensions.Hosting.Systemd;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Win32;

namespace Odm.Agent.Uninstall;

/// <summary>
/// Makes the agent removable: writes the uninstall script next to the program and, on Windows, the entry in
/// "Programs and Features". Done by the agent at every service start instead of by the install script, so that agents
/// installed earlier get it with the self-update and the displayed version stays correct.
/// </summary>
public static class UninstallRegistration
{
    public const string EntryKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OpenDeviceManagerAgent";
    public const string WindowsScript = "uninstall.ps1";
    public const string LinuxScript = "uninstall.sh";

    /// <summary>Returns the reason if it failed (the agent runs anyway), otherwise null.</summary>
    public static Exception? TryEnsure()
    {
        try
        {
            var directory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
            {
                WriteScript(directory, WindowsScript);
                RegisterWindows(directory);
            }
            else if (OperatingSystem.IsLinux() && SystemdHelpers.IsSystemdService())
            {
                WriteScript(directory, LinuxScript);
                File.SetUnixFileMode(Path.Combine(directory, LinuxScript),
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ex;
        }
    }

    public static string Script(string name)
    {
        using var stream = typeof(UninstallRegistration).Assembly.GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"Resource {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    /// <summary>Values of the uninstall entry (strings and DWORDs).</summary>
    public static IReadOnlyDictionary<string, object> Entry(
        string directory, string version, long programBytes, DateTime installed, string systemDirectory)
    {
        var powershell = Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var script = Path.Combine(directory, WindowsScript);
        return new Dictionary<string, object>
        {
            ["DisplayName"] = "Open Device Manager Agent",
            ["DisplayVersion"] = version,
            ["Publisher"] = "Open Device Manager",
            ["InstallLocation"] = directory,
            ["InstallDate"] = installed.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            ["EstimatedSize"] = (int)Math.Min(programBytes / 1024, int.MaxValue),
            ["NoModify"] = 1,
            ["NoRepair"] = 1,
            ["UninstallString"] = $"\"{powershell}\" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"",
            ["QuietUninstallString"] = $"\"{powershell}\" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" -Quiet"
        };
    }

    private static void WriteScript(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        var content = Script(name);
        if (!File.Exists(path) || File.ReadAllText(path) != content)
        {
            File.WriteAllText(path, content);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RegisterWindows(string directory)
    {
        var program = new FileInfo(Path.Combine(directory, "odm-agent.exe"));
        using var root = OpenMachineHive();
        using var key = root.CreateSubKey(EntryKey);
        var entry = Entry(directory, SystemInfoProvider.AgentVersion, program.Exists ? program.Length : 0,
            Directory.GetCreationTime(directory), Environment.SystemDirectory);
        foreach (var (name, value) in entry)
        {
            key.SetValue(name, value, value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
        }
    }

    [SupportedOSPlatform("windows")]
    private static RegistryKey OpenMachineHive() =>
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
}
