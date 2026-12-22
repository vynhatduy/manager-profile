using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Validation;

namespace ManagerProfile.Core.Tests;

public sealed class EntityValidatorTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateGroup_RejectsEmptyName(string name)
    {
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateGroup(new ProfileGroup { Name = name }));
    }

    [Fact]
    public void ValidateGroup_RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => EntityValidator.ValidateGroup(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\t")]
    public void ValidateTag_RejectsEmptyName(string name)
    {
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateTag(new Tag { Name = name }));
    }

    [Theory]
    [InlineData(ProxyType.Http, -1)]
    [InlineData(ProxyType.Http, 0)]
    [InlineData(ProxyType.Https, 65536)]
    [InlineData(ProxyType.Socks5, 99999)]
    public void ValidateProxy_RejectsOutOfRangePortForProxiedTypes(ProxyType type, int port)
    {
        var proxy = new ProxyServer { ProxyType = type, Host = "127.0.0.1", Port = port };
        Assert.Throws<ArgumentOutOfRangeException>(() => EntityValidator.ValidateProxy(proxy));
    }

    [Theory]
    [InlineData(ProxyType.Http, 1)]
    [InlineData(ProxyType.Https, 443)]
    [InlineData(ProxyType.Socks5, 65535)]
    public void ValidateProxy_AcceptsValidPortBounds(ProxyType type, int port)
    {
        var proxy = new ProxyServer { ProxyType = type, Host = "proxy.example.com", Port = port };
        EntityValidator.ValidateProxy(proxy);
    }

    [Fact]
    public void ValidateProxy_DirectAllowsZeroPortAndEmptyHost()
    {
        var proxy = new ProxyServer { ProxyType = ProxyType.Direct, Host = string.Empty, Port = 0 };
        EntityValidator.ValidateProxy(proxy);
    }

    [Fact]
    public void ValidateProxy_DirectRejectsNegativePort()
    {
        var proxy = new ProxyServer { ProxyType = ProxyType.Direct, Port = -1 };
        Assert.Throws<ArgumentOutOfRangeException>(() => EntityValidator.ValidateProxy(proxy));
    }

    [Fact]
    public void ValidateProxy_RejectsEmptyHostForNonDirect()
    {
        var proxy = new ProxyServer { ProxyType = ProxyType.Socks5, Host = " ", Port = 1080 };
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateProxy(proxy));
    }

    [Fact]
    public void ValidateProxy_RejectsNegativeLatency()
    {
        var proxy = new ProxyServer { ProxyType = ProxyType.Http, Host = "1.2.3.4", Port = 8080, LatencyMs = -5 };
        Assert.Throws<ArgumentOutOfRangeException>(() => EntityValidator.ValidateProxy(proxy));
    }

    [Fact]
    public void ValidateProxy_RejectsUndefinedEnumValues()
    {
        var badType = new ProxyServer { ProxyType = (ProxyType)999, Host = "1.2.3.4", Port = 8080 };
        var badStatus = new ProxyServer { ProxyType = ProxyType.Http, Host = "1.2.3.4", Port = 8080, Status = (ProxyStatus)999 };
        Assert.Throws<ArgumentOutOfRangeException>(() => EntityValidator.ValidateProxy(badType));
        Assert.Throws<ArgumentOutOfRangeException>(() => EntityValidator.ValidateProxy(badStatus));
    }

    [Fact]
    public void ValidateBrowserCore_RejectsMissingRequiredFields()
    {
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateBrowserCore(new BrowserCore { Name = "", Version = "120", ExecutablePath = "/bin/chrome" }));
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateBrowserCore(new BrowserCore { Name = "Chrome", Version = " ", ExecutablePath = "/bin/chrome" }));
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateBrowserCore(new BrowserCore { Name = "Chrome", Version = "120", ExecutablePath = "" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => EntityValidator.ValidateBrowserCore(new BrowserCore { Name = "Chrome", Version = "120", ExecutablePath = "/bin/chrome", EngineType = (BrowserEngineType)999 }));
    }

    [Fact]
    public void ValidateExtension_RejectsMissingRequiredFields()
    {
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateExtension(new BrowserExtension { Name = "", Path = "/ext" }));
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateExtension(new BrowserExtension { Name = "AdBlock", Path = " " }));
    }

    [Fact]
    public void ValidateProfile_RejectsMissingRequiredFieldsOrInvalidEnums()
    {
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateProfile(new Profile { Name = "", UserDataDir = "/tmp/p1" }));
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateProfile(new Profile { Name = "P1", UserDataDir = "  " }));
        Assert.Throws<ArgumentOutOfRangeException>(() => EntityValidator.ValidateProfile(new Profile { Name = "P1", UserDataDir = "/tmp/p1", BrowserEngine = (BrowserEngineType)999 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => EntityValidator.ValidateProfile(new Profile { Name = "P1", UserDataDir = "/tmp/p1", Status = (ProfileStatus)999 }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateSettingKey_RejectsEmptyKey(string key)
    {
        Assert.Throws<ArgumentException>(() => EntityValidator.ValidateSettingKey(key));
    }
}
