using ManagerProfile.Core.Enums;

namespace ManagerProfile.Desktop.ViewModels;

public sealed record BrowserBadgeInfo(
    string DisplayName,
    string ShortLabel,
    string AccentHex,
    string PathData);

public static class BrowserIconCatalog
{
    public const string NavProfilesPath = "M4,4 H11 V11 H4 Z M13,4 H20 V11 H13 Z M4,13 H11 V20 H4 Z M13,13 H20 V20 H13 Z";
    public const string NavProxiesPath = "M12,2 A10,10 0 1,0 12.01,2 Z M4,9 H20 M4,15 H20 M12,2 C9.5,5.5 8.5,8.7 8.5,12 C8.5,15.3 9.5,18.5 12,22 C14.5,18.5 15.5,15.3 15.5,12 C15.5,8.7 14.5,5.5 12,2 Z";
    public const string NavExtensionsPath = "M10,3 A2,2 0 0,1 14,3 V5 H18 A1,1 0 0,1 19,6 V10 H21 A2,2 0 0,1 21,14 H19 V18 A1,1 0 0,1 18,19 H14 V17 A2,2 0 0,0 10,17 V19 H6 A1,1 0 0,1 5,18 V14 H3 A2,2 0 0,1 3,10 H5 V6 A1,1 0 0,1 6,5 H10 Z";
    public const string NavCoresPath = "M12,2 L20.5,7 V17 L12,22 L3.5,17 V7 Z M12,2 V12 M20.5,7 L12,12 L3.5,7 M12,12 V22";
    public const string NavAutomationPath = "M12,2 A10,10 0 1,0 12.01,2 Z M12,6 V12 L16,14.5";
    public const string NavSettingsPath = "M12,8 A4,4 0 1,0 12.01,8 Z M10.5,2 H13.5 L14,5 L16.8,6.2 L19.4,4.4 L21.5,6.5 L19.7,9.1 L20.9,11.9 L22,12 L22,14.5 L19.2,15 L18,17.8 L19.8,20.4 L17.7,22 L15.1,20.2 L12.3,21.4 L12,22 L9.5,22 L9,19.2 L6.2,18 L3.6,19.8 L2,17.7 L3.8,15.1 L2.6,12.3 L2,12 L2,9.5 L4.8,9 L6,6.2 L4.2,3.6 L6.3,2 L8.9,3.8 L11.7,2.6 Z";

    public static BrowserBadgeInfo GetBadge(BrowserEngineType engineType) => engineType switch
    {
        BrowserEngineType.Chrome => new(
            "Google Chrome",
            "Chrome",
            "#4285F4",
            "M12,2 A10,10 0 1,1 11.99,2 Z M12,7.2 A4.8,4.8 0 1,0 12.01,7.2 Z"),
        BrowserEngineType.Edge => new(
            "Microsoft Edge",
            "Edge",
            "#0078D7",
            "M20.5,11.2 C20.5,6.4 16.6,2.5 11.8,2.5 C7.5,2.5 4,5.6 3.3,9.7 C5.5,7.2 8.7,6.3 11.6,7.1 C14.1,7.8 15.8,9.8 15.8,12 C15.8,13.5 14.9,14.8 13.7,15.4 C15.6,15.2 17.5,14.1 18.6,12.5 C19.8,15.5 17.8,20.5 12.2,21.2 C6.9,21.8 2.8,17.6 3.1,12.5 C4.2,15.6 7.4,17.8 11,17.6 C14.3,17.4 16.8,15.5 17.2,12.8"),
        BrowserEngineType.Brave => new(
            "Brave Browser",
            "Brave",
            "#FB542B",
            "M12,2 L4,5.5 L4,11.5 C4,16.5 7.4,20.7 12,22 C16.6,20.7 20,16.5 20,11.5 L20,5.5 Z M12,7 L15.5,11 L12,16.5 L8.5,11 Z"),
        BrowserEngineType.CocCoc => new(
            "Cốc Cốc",
            "Cốc Cốc",
            "#34A853",
            "M16.5,7.2 A6.8,6.8 0 1,0 16.5,16.8 L14.4,14.7 A3.8,3.8 0 1,1 14.4,9.3 Z M17.5,9.5 A2.5,2.5 0 1,1 17.49,9.5 Z"),
        BrowserEngineType.PortableChromium => new(
            "Portable Chromium",
            "Core",
            "#8B5CF6",
            "M12,2 L20.5,7 L20.5,17 L12,22 L3.5,17 L3.5,7 Z M12,7.5 L16,12 L12,16.5 L8,12 Z"),
        _ => new(
            engineType.ToString(),
            engineType.ToString(),
            "#64748B",
            "M12,3 A9,9 0 1,1 11.99,3 Z"),
    };
}
