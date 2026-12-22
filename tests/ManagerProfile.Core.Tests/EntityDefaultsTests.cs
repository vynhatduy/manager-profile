using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Tests;

public sealed class EntityDefaultsTests
{
    [Fact]
    public void BrowserEngineType_ContainsAllFiveRequiredEngines()
    {
        var values = Enum.GetValues<BrowserEngineType>();
        Assert.Equal(5, values.Length);
        Assert.Contains(BrowserEngineType.Chrome, values);
        Assert.Contains(BrowserEngineType.Edge, values);
        Assert.Contains(BrowserEngineType.Brave, values);
        Assert.Contains(BrowserEngineType.CocCoc, values);
        Assert.Contains(BrowserEngineType.PortableChromium, values);
    }

    [Fact]
    public void Profile_Defaults_AreInitializedSafely()
    {
        var profile = new Profile();
        Assert.NotEqual(Guid.Empty, profile.Id);
        Assert.Equal(ProfileStatus.Stopped, profile.Status);
        Assert.Equal(BrowserEngineType.Chrome, profile.BrowserEngine);
        Assert.Equal("{}", profile.FingerprintJson);
        Assert.Equal("[]", profile.ExtensionIdsJson);
        Assert.Equal(TimeSpan.Zero, profile.CreatedAt.Offset);
        Assert.Equal(TimeSpan.Zero, profile.UpdatedAt.Offset);
    }

    [Fact]
    public void ProxyServer_Defaults_AreInitializedSafely()
    {
        var proxy = new ProxyServer();
        Assert.NotEqual(Guid.Empty, proxy.Id);
        Assert.Equal(ProxyType.Http, proxy.ProxyType);
        Assert.Equal(ProxyStatus.Unknown, proxy.Status);
    }

    [Fact]
    public void BrowserCore_Defaults_AreInitializedSafely()
    {
        var core = new BrowserCore();
        Assert.NotEqual(Guid.Empty, core.Id);
        Assert.Equal(BrowserEngineType.PortableChromium, core.EngineType);
        Assert.True(core.IsInstalled);
        Assert.False(core.IsDefault);
        Assert.False(core.IsSystemBrowser);
    }

    [Fact]
    public void Extension_Group_Tag_Defaults_GenerateNonEmptyGuids()
    {
        Assert.NotEqual(Guid.Empty, new BrowserExtension().Id);
        Assert.NotEqual(Guid.Empty, new ProfileGroup().Id);
        Assert.NotEqual(Guid.Empty, new Tag().Id);
    }
}
