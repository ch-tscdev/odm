using Odm.Agent.Uninstall;

namespace Odm.Tests;

/// <summary>The removal itself runs on real systems in the workflow agent-uninstall.yml.</summary>
public class AgentUninstallTests
{
    [Theory]
    [InlineData(UninstallRegistration.WindowsScript, "OpenDeviceManagerAgent")]
    [InlineData(UninstallRegistration.LinuxScript, "/opt/odm-agent")]
    public void Scripts_are_embedded_with_unix_line_endings_and_plain_ascii(string name, string expected)
    {
        var script = UninstallRegistration.Script(name);

        Assert.Contains(expected, script);
        Assert.DoesNotContain("\r", script);
        Assert.True(script.All(c => c < 128)); // Windows PowerShell 5.1 reads files without BOM as ANSI
    }

    [Fact]
    public void Windows_entry_has_what_programs_and_features_needs()
    {
        var entry = UninstallRegistration.Entry("DIR", "0.14.0", 2048 * 1024, new DateTime(2027, 1, 2), "SYS");

        Assert.Equal("Open Device Manager Agent", entry["DisplayName"]);
        Assert.Equal("0.14.0", entry["DisplayVersion"]);
        Assert.Equal("20270102", entry["InstallDate"]);
        Assert.Equal(2048, entry["EstimatedSize"]);
        Assert.EndsWith("uninstall.ps1\"", (string)entry["UninstallString"]);
        Assert.EndsWith("uninstall.ps1\" -Quiet", (string)entry["QuietUninstallString"]);
    }
}
