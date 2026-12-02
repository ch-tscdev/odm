namespace Odm.Agent.Repo;

/// <summary>Finds package manager programs even if the service does not have a complete PATH.</summary>
public static class ToolLocator
{
    private static readonly string[] LinuxDirectories = ["/usr/bin", "/bin", "/usr/sbin", "/usr/local/bin", "/snap/bin"];

    public static string? Linux(string name) =>
        LinuxDirectories.Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);

    public static string? Chocolatey()
    {
        var root = Environment.GetEnvironmentVariable("ChocolateyInstall") ?? @"C:\ProgramData\chocolatey";
        var path = Path.Combine(root, "bin", "choco.exe");
        return File.Exists(path) ? path : OnPath("choco.exe");
    }

    /// <summary>
    /// Winget belongs to the "App Installer" (MSIX) and lives under WindowsApps. As SYSTEM it is not on the PATH,
    /// so the newest installed version is searched directly.
    /// </summary>
    public static string? Winget()
    {
        try
        {
            var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            if (Directory.Exists(apps))
            {
                var best = Directory.GetDirectories(apps, "Microsoft.DesktopAppInstaller_*_8wekyb3d8bbwe")
                    .Select(d => (Directory: d, Version: ParseVersion(Path.GetFileName(d))))
                    .Where(x => x.Version is not null && (x.Directory.Contains("_x64_") || x.Directory.Contains("_arm64_")))
                    .OrderByDescending(x => x.Version)
                    .Select(x => Path.Combine(x.Directory, "winget.exe"))
                    .FirstOrDefault(File.Exists);
                if (best is not null)
                {
                    return best;
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            // no access: fall back to PATH
        }

        return OnPath("winget.exe");
    }

    /// <summary>
    /// Environment for winget.exe started as SYSTEM. Outside of an app context Windows does not resolve the package
    /// dependencies of App Installer, so winget fails to start with 0xC0000135 (DLL not found: VCRUNTIME140.dll,
    /// MSVCP140.dll) on devices without the Visual C++ runtime. Putting the App Installer folder and the newest VCLibs
    /// package folders in front of PATH lets the loader find them.
    /// </summary>
    public static IReadOnlyDictionary<string, string> WingetEnvironment(string wingetExe)
    {
        var folders = new List<string>();
        if (Path.GetDirectoryName(wingetExe) is { } own)
        {
            folders.Add(own);
        }

        try
        {
            var apps = Path.GetDirectoryName(Path.GetDirectoryName(wingetExe));
            var architecture = wingetExe.Contains("_arm64_", StringComparison.OrdinalIgnoreCase) ? "arm64" : "x64";
            if (apps is not null && Directory.Exists(apps))
            {
                foreach (var pattern in new[] { "Microsoft.VCLibs.140.00.UWPDesktop_*", "Microsoft.VCLibs.140.00_*" })
                {
                    folders.AddRange(NewestPackageFolders(apps, pattern, architecture));
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Without access to WindowsApps winget starts with the plain PATH.
        }

        return new Dictionary<string, string> { ["PATH"] = PrependPath(folders, Environment.GetEnvironmentVariable("PATH")) };
    }

    public static string PrependPath(IEnumerable<string> folders, string? path) =>
        string.Join(';', folders.Concat((path ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.OrdinalIgnoreCase));

    private static IEnumerable<string> NewestPackageFolders(string apps, string pattern, string architecture) =>
        Directory.GetDirectories(apps, pattern + "_8wekyb3d8bbwe")
            .Where(d => Path.GetFileName(d).Contains($"_{architecture}_", StringComparison.OrdinalIgnoreCase))
            .Select(d => (Directory: d, Version: ParseVersion(Path.GetFileName(d))))
            .Where(x => x.Version is not null)
            .OrderByDescending(x => x.Version)
            .Take(1)
            .Select(x => x.Directory);

    // "Microsoft.DesktopAppInstaller_1.24.2661.0_x64__8wekyb3d8bbwe" -> 1.24.2661.0
    private static Version? ParseVersion(string directoryName)
    {
        var parts = directoryName.Split('_');
        return parts.Length > 1 && Version.TryParse(parts[1], out var version) ? version : null;
    }

    private static string? OnPath(string fileName) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d, fileName))
            .FirstOrDefault(File.Exists);
}
