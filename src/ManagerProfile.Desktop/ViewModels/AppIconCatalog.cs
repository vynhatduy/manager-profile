namespace ManagerProfile.Desktop.ViewModels;

/// <summary>
/// Unified pure-Avalonia vector icon geometry catalog (<c>StreamGeometry</c> SVG path strings).
/// Crisp at every DPI and automatically tinted via <c>DynamicResource</c> theme brushes.
/// </summary>
public static class AppIconCatalog
{
    // Sidebar Navigation & Theme
    public const string NavProfiles = "M4,4 H11 V11 H4 Z M13,4 H20 V11 H13 Z M4,13 H11 V20 H4 Z M13,13 H20 V20 H13 Z";
    public const string NavProxies = "M12,2 A10,10 0 1,0 12.01,2 Z M4,9 H20 M4,15 H20 M12,2 C9.5,5.5 8.5,8.7 8.5,12 C8.5,15.3 9.5,18.5 12,22 C14.5,18.5 15.5,15.3 15.5,12 C15.5,8.7 14.5,5.5 12,2 Z";
    public const string NavExtensions = "M10,3 A2,2 0 0,1 14,3 V5 H18 A1,1 0 0,1 19,6 V10 H21 A2,2 0 0,1 21,14 H19 V18 A1,1 0 0,1 18,19 H14 V17 A2,2 0 0,0 10,17 V19 H6 A1,1 0 0,1 5,18 V14 H3 A2,2 0 0,1 3,10 H5 V6 A1,1 0 0,1 6,5 H10 Z";
    public const string NavBrowserCores = "M12,2 L20.5,7 V17 L12,22 L3.5,17 V7 Z M12,2 V12 M20.5,7 L12,12 L3.5,7 M12,12 V22";
    public const string NavAutomation = "M12,2 A10,10 0 1,0 12.01,2 Z M12,6 V12 L16,14.5";
    public const string NavSettings = "M12,8 A4,4 0 1,0 12.01,8 Z M10.5,2 H13.5 L14,5 L16.8,6.2 L19.4,4.4 L21.5,6.5 L19.7,9.1 L20.9,11.9 L22,12 L22,14.5 L19.2,15 L18,17.8 L19.8,20.4 L17.7,22 L15.1,20.2 L12.3,21.4 L12,22 L9.5,22 L9,19.2 L6.2,18 L3.6,19.8 L2,17.7 L3.8,15.1 L2.6,12.3 L2,12 L2,9.5 L4.8,9 L6,6.2 L4.2,3.6 L6.3,2 L8.9,3.8 L11.7,2.6 Z";
    public const string Sun = "M12,7 A5,5 0 1,0 12.01,7 Z M12,1 V3 M12,21 V23 M4.22,4.22 L5.64,5.64 M18.36,18.36 L19.78,19.78 M1,12 H3 M21,12 H23 M4.22,19.78 L5.64,18.36 M18.36,5.64 L19.78,4.22";
    public const string Moon = "M21,12.79 A9,9 0 1,1 11.21,3 A7,7 0 0,0 21,12.79 Z";

    // Toolbar & Row Actions
    public const string Plus = "M12,5 V19 M5,12 H19";
    public const string Sparkles = "M12,2 L14.5,9.5 L22,12 L14.5,14.5 L12,22 L9.5,14.5 L2,12 L9.5,9.5 Z M19,3 L19.8,5.2 L22,6 L19.8,6.8 L19,9 L18.2,6.8 L16,6 L18.2,5.2 Z";
    public const string Layers = "M12,2 L22,7 L12,12 L2,7 Z M2,12 L12,17 L22,12 M2,17 L12,22 L22,17";
    public const string Play = "M6,4 L20,12 L6,20 Z";
    public const string Stop = "M5,5 H19 V19 H5 Z";
    public const string Edit = "M16.5,3.5 A2.1,2.1 0 0,1 19.5,6.5 L7,19 L3,20 L4,16 Z";
    public const string Copy = "M9,9 H19 V21 H9 Z M5,15 H3 V3 H15 V5";
    public const string Trash = "M3,6 H21 M8,6 V4 H16 V6 M6,6 L7,21 H17 L18,6 M10,11 V17 M14,11 V17";
    public const string TileGrid = "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z";
    public const string SyncLink = "M10,13 A5,5 0 0,0 17.54,13.54 L20.54,10.54 A5,5 0 0,0 13.46,3.46 L11.75,5.17 M14,11 A5,5 0 0,0 6.46,10.46 L3.46,13.46 A5,5 0 0,0 10.54,20.54 L12.25,18.83";
    public const string CloudUp = "M6.5,19 A4.5,4.5 0 0,1 6,10.03 A6,6 0 0,1 17.7,8.4 A4.5,4.5 0 0,1 17.5,19 Z M12,16 V9 M9,12 L12,9 L15,12";
    public const string CloudDown = "M6.5,19 A4.5,4.5 0 0,1 6,10.03 A6,6 0 0,1 17.7,8.4 A4.5,4.5 0 0,1 17.5,19 Z M12,9 V16 M9,13 L12,16 L15,13";
    public const string CloudRefresh = "M6.5,19 A4.5,4.5 0 0,1 6,10.03 A6,6 0 0,1 17.7,8.4 A4.5,4.5 0 0,1 17.5,19 Z";
    public const string Unlock = "M7,11 V7 A5,5 0 0,1 16.5,5 M5,11 H19 V21 H5 Z";
    public const string Search = "M11,3 A8,8 0 1,0 11.01,3 Z M21,21 L16.65,16.65";
    public const string Refresh = "M23,4 V10 H17 M1,20 V14 H7 M3.51,9 A9,9 0 0,1 18.36,5.64 L23,10 M1,14 L5.64,18.36 A9,9 0 0,0 20.49,15";
    public const string ShieldPulse = "M12,2 L4,5 V11 C4,16.5 7.4,21 12,22 C16.6,21 20,16.5 20,11 V5 Z M7.5,12 H10 L11.5,9 L13,15 L14.5,12 H16.5";
    public const string ChevronDown = "M6,9 L12,15 L18,9";
    public const string Sliders = "M4,6 H20 M4,12 H20 M4,18 H20 M8,4 V8 M16,10 V14 M10,16 V20";

    // Status & Empty States
    public const string CheckCircle = "M12,2 A10,10 0 1,0 12.01,2 Z M8,12 L11,15 L16,9";
    public const string XCircle = "M12,2 A10,10 0 1,0 12.01,2 Z M9,9 L15,15 M15,9 L9,15";
    public const string Warning = "M12,2 L22,20 H2 Z M12,9 V13 M12,17 H12.01";
    public const string Lock = "M7,11 V7 A5,5 0 0,1 17,7 V11 M5,11 H19 V21 H5 Z";
    public const string Info = "M12,2 A10,10 0 1,0 12.01,2 Z M12,11 V16 M12,8 H12.01";
    public const string InboxEmpty = "M3,13 L6,5 H18 L21,13 V20 H3 Z M3,13 H8 L10,16 H14 L16,13 H21";
}
