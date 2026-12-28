using ManagerProfile.Core.Models;
using ManagerProfile.Core.Versioning;
using ManagerProfile.Core.Windows;

namespace ManagerProfile.Core.Tests;

public sealed class Wave3SyncBatchAndUpdateCoreTests
{
    [Fact]
    public void SemVersion_ParsesAndCompares_StableAndPrereleasesCorrectly()
    {
        var v100 = SemVersion.Parse("v1.0.0");
        var v101 = SemVersion.Parse("1.0.1");
        var v110Rc1 = SemVersion.Parse("v1.1.0-rc1");
        var v110Rc2 = SemVersion.Parse("v1.1.0-rc2");
        var v110Rc10 = SemVersion.Parse("v1.1.0-rc10");
        var v110 = SemVersion.Parse("1.1.0+build.42");

        Assert.True(v101.IsNewerThan(v100));
        Assert.True(v110Rc1.IsNewerThan(v101));
        Assert.True(v110Rc2.IsNewerThan(v110Rc1));
        Assert.True(v110Rc10.IsNewerThan(v110Rc2));
        Assert.True(v110.IsNewerThan(v110Rc10));
        Assert.False(v100.IsNewerThan(v101));
        Assert.Equal(0, v100.CompareTo(SemVersion.Parse("1.0.0+abc")));
        Assert.False(SemVersion.TryParse("not-a-version", out _));
        Assert.False(SemVersion.TryParse("", out _));
    }

    [Fact]
    public void BatchArgumentsTemplateHelper_ExpandsPlaceholders_AndRespectsQuotes()
    {
        var id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var tokens = BatchArgumentsTemplateHelper.ExpandAndTokenize(
            "\"my script.py\" --id {profile_id} --name \"{profile_name}\" --port {debug_port} --ws {ws_endpoint} --api {api_url}",
            id,
            "Shop US",
            49152,
            "ws://127.0.0.1:49152/devtools/browser/abc",
            "http://127.0.0.1:19995");

        Assert.Equal(
            [
                "my script.py",
                "--id",
                "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
                "--name",
                "Shop US",
                "--port",
                "49152",
                "--ws",
                "ws://127.0.0.1:49152/devtools/browser/abc",
                "--api",
                "http://127.0.0.1:19995",
            ],
            tokens);
    }

    [Fact]
    public void StaleLockFileRules_AndSyntheticEventTracker_WorkAccurately()
    {
        Assert.True(StaleLockFileRules.IsLockFileName("SingletonLock"));
        Assert.True(StaleLockFileRules.IsLockFileName("singletonsocket"));
        Assert.True(StaleLockFileRules.IsLockFileName("SingletonCookie"));
        Assert.True(StaleLockFileRules.IsLockFileName("lockfile"));
        Assert.False(StaleLockFileRules.IsLockFileName("Cookies"));
        Assert.False(StaleLockFileRules.IsLockFileName("Preferences"));
        Assert.False(StaleLockFileRules.IsLockFileName(null));

        long fakeClock = 1000;
        var tracker = new SyntheticEventTracker(TimeSpan.FromMilliseconds(200), () => fakeClock);
        Assert.False(tracker.IsSuppressed("4:1"));

        tracker.Record("4:1");
        Assert.True(tracker.IsSuppressed("4:1"));
        Assert.False(tracker.IsSuppressed("4:2"));

        fakeClock = 1200;
        Assert.True(tracker.IsSuppressed("4:1"));

        fakeClock = 1201;
        Assert.False(tracker.IsSuppressed("4:1"));
    }
}
