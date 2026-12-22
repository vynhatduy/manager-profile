using ManagerProfile.Desktop.Controls;
using ManagerProfile.Desktop.ViewModels;

namespace ManagerProfile.Desktop.Tests;

/// <summary>
/// Regression guard for the screenshot feedback where every line icon rendered
/// as a solid black blob: catalog geometry is stroke-based, but Avalonia's
/// PathIcon only fills. Views must render catalog icons through
/// <see cref="AppIcon"/>, which strokes line icons and fills only solid glyphs.
/// </summary>
public sealed class Task49IconStrokeTests
{
    [Theory]
    [InlineData(nameof(AppIconCatalog.NavProfiles))]
    [InlineData(nameof(AppIconCatalog.NavProxies))]
    [InlineData(nameof(AppIconCatalog.NavExtensions))]
    [InlineData(nameof(AppIconCatalog.NavAutomation))]
    [InlineData(nameof(AppIconCatalog.NavSettings))]
    [InlineData(nameof(AppIconCatalog.Search))]
    [InlineData(nameof(AppIconCatalog.Plus))]
    [InlineData(nameof(AppIconCatalog.Moon))]
    [InlineData(nameof(AppIconCatalog.DrawerBasic))]
    [InlineData(nameof(AppIconCatalog.DrawerCookie))]
    [InlineData(nameof(AppIconCatalog.DrawerProxy))]
    [InlineData(nameof(AppIconCatalog.DrawerPreference))]
    [InlineData(nameof(AppIconCatalog.DrawerFingerprint))]
    [InlineData(nameof(AppIconCatalog.Shuffle))]
    [InlineData(nameof(AppIconCatalog.Copy))]
    public void LineIcons_AreStrokedNotFilled(string catalogName)
    {
        var data = (string)typeof(AppIconCatalog).GetField(catalogName)!.GetValue(null)!;
        Assert.False(AppIcon.IsFilledByDefault(data), $"{catalogName} must render as a stroke icon");
    }

    [Theory]
    [InlineData(nameof(AppIconCatalog.Play))]
    [InlineData(nameof(AppIconCatalog.Stop))]
    [InlineData(nameof(AppIconCatalog.MoreVertical))]
    [InlineData(nameof(AppIconCatalog.OsWindows))]
    [InlineData(nameof(AppIconCatalog.OsMacOs))]
    [InlineData(nameof(AppIconCatalog.OsLinux))]
    public void SolidGlyphs_AreFilled(string catalogName)
    {
        var data = (string)typeof(AppIconCatalog).GetField(catalogName)!.GetValue(null)!;
        Assert.True(AppIcon.IsFilledByDefault(data), $"{catalogName} must render as a filled glyph");
    }

    [Fact]
    public void ExplicitIsFilled_OverridesAutoDecision()
    {
        var icon = new AppIcon { Data = AppIconCatalog.Search, IsFilled = true };
        Assert.True(icon.ResolvedIsFilled);

        icon.Data = AppIconCatalog.Play;
        icon.IsFilled = false;
        Assert.False(icon.ResolvedIsFilled);

        icon.IsFilled = null;
        Assert.True(icon.ResolvedIsFilled);
    }

    [Fact]
    public void NoView_UsesPathIconForCatalogGeometry()
    {
        var viewsDir = FindViewsDirectory();
        var offenders = Directory.EnumerateFiles(viewsDir, "*.axaml")
            .Where(path => File.ReadAllText(path).Contains("<PathIcon", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(offenders.Count == 0,
            "PathIcon only fills and turns stroke icons into black blobs; use controls:AppIcon in: "
            + string.Join(", ", offenders));
    }

    private static string FindViewsDirectory()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(Task49IconStrokeTests).Assembly.Location)!);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "ManagerProfile.Desktop", "Views");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/ManagerProfile.Desktop/Views from test output directory.");
    }
}
