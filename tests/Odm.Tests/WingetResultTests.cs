using Odm.Agent.Repo;

namespace Odm.Tests;

public class WingetResultTests
{
    private static InstallRepoPayload Payload(string? version) =>
        new("Winget", "Chocolatey.Chocolatey", version, "machine", null, null, null, false, null, 60);

    [Fact]
    public void Upgrade_refused_by_the_manifest_is_fine_without_a_pinned_version()
    {
        Assert.Equal(-1978334956, RepoInstaller.WingetUpgradeNotSupported);
        Assert.True(RepoInstaller.WingetUpgradeRefusedIsFine(Payload(null), RepoInstaller.WingetUpgradeNotSupported));
    }

    [Fact]
    public void Upgrade_refused_is_a_failure_with_a_pinned_version() =>
        Assert.False(RepoInstaller.WingetUpgradeRefusedIsFine(Payload("2.4.1"), RepoInstaller.WingetUpgradeNotSupported));

    [Fact]
    public void Other_exit_codes_are_not_affected() =>
        Assert.False(RepoInstaller.WingetUpgradeRefusedIsFine(Payload(null), 1));
}
