using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Tests;

public sealed class AutoProfileHelpersTests
{
    [Fact]
    public void SelectBestAvailableEngine_FollowsPriorityOrder_AndRespectsPreferred()
    {
        var onlyCocCoc = new[]
        {
            new BrowserCore { Name = "CocCoc", EngineType = BrowserEngineType.CocCoc, Version = "120", ExecutablePath = "/c", IsInstalled = true },
        };
        Assert.Equal(BrowserEngineType.CocCoc, AutoProfileEngineSelector.SelectBestAvailableEngine(onlyCocCoc));

        var chromeAndEdge = new[]
        {
            new BrowserCore { Name = "Edge", EngineType = BrowserEngineType.Edge, Version = "131", ExecutablePath = "/e", IsInstalled = true },
            new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "131", ExecutablePath = "/ch", IsInstalled = true },
        };
        Assert.Equal(BrowserEngineType.Chrome, AutoProfileEngineSelector.SelectBestAvailableEngine(chromeAndEdge));

        var withPortable = new[]
        {
            new BrowserCore { Name = "Chrome", EngineType = BrowserEngineType.Chrome, Version = "131", ExecutablePath = "/ch", IsInstalled = true },
            new BrowserCore { Name = "Portable", EngineType = BrowserEngineType.PortableChromium, Version = "132", ExecutablePath = "/p", IsInstalled = true, IsDefault = true },
        };
        Assert.Equal(BrowserEngineType.PortableChromium, AutoProfileEngineSelector.SelectBestAvailableEngine(withPortable));
        Assert.Equal(BrowserEngineType.Edge, AutoProfileEngineSelector.SelectBestAvailableEngine(withPortable, BrowserEngineType.Edge));

        // Uninstalled portable core is ignored.
        var portableMissing = new[]
        {
            new BrowserCore { Name = "Portable", EngineType = BrowserEngineType.PortableChromium, Version = "132", ExecutablePath = "/p", IsInstalled = false },
            new BrowserCore { Name = "Brave", EngineType = BrowserEngineType.Brave, Version = "131", ExecutablePath = "/b", IsInstalled = true },
        };
        Assert.Equal(BrowserEngineType.Brave, AutoProfileEngineSelector.SelectBestAvailableEngine(portableMissing));

        // Empty list falls back to Chrome.
        Assert.Equal(BrowserEngineType.Chrome, AutoProfileEngineSelector.SelectBestAvailableEngine([]));
    }

    [Fact]
    public void NextNames_ContinuesFromHighestExistingIndex_AndZeroPads()
    {
        var existing = new[] { "Profile #01", "Profile #09", "Shop US #03", "Unrelated" };
        var names = AutoProfileNameHelper.NextNames(existing, "Profile", 3);
        Assert.Equal(["Profile #10", "Profile #11", "Profile #12"], names);

        var shopNames = AutoProfileNameHelper.NextNames(existing, "Shop US", 2);
        Assert.Equal(["Shop US #04", "Shop US #05"], shopNames);

        var freshNames = AutoProfileNameHelper.NextNames([], "   ", 2);
        Assert.Equal(["Profile #01", "Profile #02"], freshNames);
    }
}
