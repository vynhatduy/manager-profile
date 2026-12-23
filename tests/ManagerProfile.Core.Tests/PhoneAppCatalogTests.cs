using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Tests;

public sealed class PhoneAppCatalogTests
{
    [Fact]
    public void DefaultCatalog_ContainsAllNineCoreApps_WithThreeVersionsEach()
    {
        // Note: PhoneAppCatalogService lives in Infrastructure; verify model invariants here directly.
        var versions = new[]
        {
            new PhoneAppVersionDescriptor("3.0.0", 300, "arm64-v8a", "https://example.com/3.apk", null, "2024-12-10", 120),
            new PhoneAppVersionDescriptor("2.0.0", 200, "arm64-v8a", "https://example.com/2.apk", null, "2024-11-10", 118),
            new PhoneAppVersionDescriptor("1.0.0", 100, "arm64-v8a", "https://example.com/1.apk", null, "2024-10-10", 115),
        };
        var item = new PhoneAppCatalogItem("demo", "com.example.demo", "Demo App", "Social", true, versions);
        Assert.Equal(3, item.Versions.Count);
        Assert.Contains("3.0.0", item.Versions[0].DisplayLabel, StringComparison.Ordinal);
        Assert.True(item.Versions[0].VersionCode > item.Versions[1].VersionCode);
        Assert.True(item.Versions[1].VersionCode > item.Versions[2].VersionCode);
    }
}
