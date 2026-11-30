using Odm.Agent.Repo;

namespace Odm.Tests;

public class VersionLockTests
{
    [Fact]
    public void Apt_hold_and_unhold()
    {
        Assert.Equal(new[] { "hold", "htop" }, VersionLock.AptMarkArguments(true, "htop"));
        Assert.Equal(new[] { "unhold", "htop" }, VersionLock.AptMarkArguments(false, "htop"));
    }

    [Fact]
    public void Rpm_versionlock_add_and_delete()
    {
        Assert.Equal(new[] { "versionlock", "add", "nginx" }, VersionLock.RpmVersionlockArguments(true, "nginx"));
        Assert.Equal(new[] { "versionlock", "delete", "nginx" }, VersionLock.RpmVersionlockArguments(false, "nginx"));
    }
}
