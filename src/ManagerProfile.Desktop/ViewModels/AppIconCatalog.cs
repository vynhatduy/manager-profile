namespace ManagerProfile.Desktop.ViewModels;

/// <summary>
/// Unified pure-Avalonia vector icon geometry catalog (<c>StreamGeometry</c> SVG path strings).
/// Crisp at every DPI and automatically tinted via <c>DynamicResource</c> theme brushes.
/// </summary>
public static class AppIconCatalog
{
    // Sidebar Navigation & Theme
    public const string NavProfiles = "M4,4 H11 V11 H4 Z M13,4 H20 V11 H13 Z M4,13 H11 V20 H4 Z M13,13 H20 V20 H13 Z";
    public const string NavCloudPhones = "M7,2 H17 A2,2 0 0,1 19,4 V20 A2,2 0 0,1 17,22 H7 A2,2 0 0,1 5,20 V4 A2,2 0 0,1 7,2 Z M10.5,18.5 H13.5 M8,6 H16";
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
    public const string Restore = "M3,12 A9,9 0 1,0 5.64,5.64 L3,8 M3,3 V8 H8";
    public const string CleanCache = "M19,4 L11,12 M13,10 L14,11 M9,10 L14,15 L7,21 L3,17 Z";
    public const string ImportFile = "M14,2 H6 A2,2 0 0,0 4,4 V20 A2,2 0 0,0 6,22 H18 A2,2 0 0,0 20,20 V8 Z M14,2 V8 H20 M12,18 V12 M9,15 L12,18 L15,15";
    public const string ExportFile = "M14,2 H6 A2,2 0 0,0 4,4 V20 A2,2 0 0,0 6,22 H18 A2,2 0 0,0 20,20 V8 Z M14,2 V8 H20 M12,12 V18 M9,15 L12,12 L15,15";
    public const string TileGrid = "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z";
    public const string Download = "M12,3 V15 M7,10 L12,15 L17,10 M5,21 H19";
    public const string Folder = "M3,7 A2,2 0 0,1 5,5 H9 L11,7 H19 A2,2 0 0,1 21,9 V18 A2,2 0 0,1 19,20 H5 A2,2 0 0,1 3,18 Z";
    public const string Terminal = "M4,6 L10,12 L4,18 M12,18 H20";
    public const string Activity = "M2,12 H6 L9,4 L15,20 L18,12 H22";
    public const string SyncLink = "M10,13 A5,5 0 0,0 17.54,13.54 L20.54,10.54 A5,5 0 0,0 13.46,3.46 L11.75,5.17 M14,11 A5,5 0 0,0 6.46,10.46 L3.46,13.46 A5,5 0 0,0 10.54,20.54 L12.25,18.83";
    public const string CloudUp = "M6.5,19 A4.5,4.5 0 0,1 6,10.03 A6,6 0 0,1 17.7,8.4 A4.5,4.5 0 0,1 17.5,19 Z M12,16 V9 M9,12 L12,9 L15,12";
    public const string CloudDown = "M6.5,19 A4.5,4.5 0 0,1 6,10.03 A6,6 0 0,1 17.7,8.4 A4.5,4.5 0 0,1 17.5,19 Z M12,9 V16 M9,13 L12,16 L15,13";
    public const string CloudRefresh = "M6.5,19 A4.5,4.5 0 0,1 6,10.03 A6,6 0 0,1 17.7,8.4 A4.5,4.5 0 0,1 17.5,19 Z";
    public const string Unlock = "M7,11 V7 A5,5 0 0,1 16.5,5 M5,11 H19 V21 H5 Z";
    public const string Search = "M11,3 A8,8 0 1,0 11.01,3 Z M21,21 L16.65,16.65";
    public const string Refresh = "M23,4 V10 H17 M1,20 V14 H7 M3.51,9 A9,9 0 0,1 18.36,5.64 L23,10 M1,14 L5.64,18.36 A9,9 0 0,0 20.49,15";
    public const string ShieldPulse = "M12,2 L4,5 V11 C4,16.5 7.4,21 12,22 C16.6,21 20,16.5 20,11 V5 Z M7.5,12 H10 L11.5,9 L13,15 L14.5,12 H16.5";
    public const string ChevronDown = "M6,9 L12,15 L18,9";
    public const string ChevronLeft = "M15,6 L9,12 L15,18";
    public const string ChevronRight = "M9,6 L15,12 L9,18";
    public const string CloseX = "M6,6 L18,18 M18,6 L6,18";
    public const string MoreVertical = "M12,5 A1.2,1.2 0 1,0 12.01,5 Z M12,12 A1.2,1.2 0 1,0 12.01,12 Z M12,19 A1.2,1.2 0 1,0 12.01,19 Z";
    public const string Shuffle = "M16,3 H21 V8 M4,20 L21,3 M21,16 V21 H16 M15,15 L21,21 M4,4 L9,9";
    public const string Paste = "M9,3 H15 V6 H9 Z M6,5 H4 V21 H20 V5 H18 M9,11 H15 M9,15 H13";
    public const string FilterFunnel = "M3,5 H21 L14,13 V20 L10,18 V13 Z";
    public const string Sliders = "M4,6 H20 M4,12 H20 M4,18 H20 M8,4 V8 M16,10 V14 M10,16 V20";

    // OS Icons
    public const string OsWindows = "M3,5.5 L10.5,4.4 V11.4 H3 Z M11.7,4.2 L21,3 V11.4 H11.7 Z M3,12.6 H10.5 V19.6 L3,18.5 Z M11.7,12.6 H21 V21 L11.7,19.8 Z";
    public const string OsMacOs = "M16.5,12.8 C16.5,10.2 18.6,9 18.7,8.9 C17.5,7.1 15.6,6.9 14.9,6.8 C13.3,6.6 11.8,7.7 11,7.7 C10.2,7.7 9,6.8 7.7,6.8 C6,6.8 4.4,7.8 3.6,9.3 C1.8,12.4 3.1,17 4.9,19.5 C5.7,20.7 6.8,22.1 8.1,22 C9.4,21.9 9.9,21.2 11.5,21.2 C13.1,21.2 13.5,22 14.9,22 C16.3,22 17.2,20.8 18,19.6 C19,18.1 19.4,16.7 19.4,16.6 C19.4,16.6 16.5,15.5 16.5,12.8 Z M14,5.1 C14.7,4.2 15.2,3 15.1,1.8 C14,1.8 12.7,2.5 11.9,3.4 C11.2,4.2 10.6,5.4 10.8,6.6 C12,6.7 13.2,6 14,5.1 Z";
    public const string OsLinux = "M12,3 C9.8,3 8.5,5.1 8.5,7.4 C8.5,8.7 8.1,9.7 7.1,11.1 C6.2,12.4 5.5,14.2 5.9,16.2 C6.2,17.8 7.1,19.1 8.3,19.7 L7,20.8 C6.6,21.1 6.8,21.7 7.4,21.7 H10.2 C10.7,21.7 11,21.3 11,20.9 H13 C13,21.3 13.3,21.7 13.8,21.7 H16.6 C17.2,21.7 17.4,21.1 17,20.8 L15.7,19.7 C16.9,19.1 17.8,17.8 18.1,16.2 C18.5,14.2 17.8,12.4 16.9,11.1 C15.9,9.7 15.5,8.7 15.5,7.4 C15.5,5.1 14.2,3 12,3 Z";

    // Drawer 5-Icon Anchor Rail
    public const string DrawerBasic = "M3,5 A2,2 0 0,1 5,3 H19 A2,2 0 0,1 21,5 V19 A2,2 0 0,1 19,21 H5 A2,2 0 0,1 3,19 Z M3,9 H21 M7,13 H12 M7,17 H15";
    public const string DrawerCookie = "M12,2 A10,10 0 1,0 22,12 A4,4 0 0,1 17,8 A4,4 0 0,1 12,2 Z M8.5,10.5 A1,1 0 1,0 8.51,10.5 Z M11,15.5 A1.2,1.2 0 1,0 11.01,15.5 Z M15.5,13.5 A1,1 0 1,0 15.51,13.5 Z";
    public const string DrawerProxy = "M12,2 C7.8,2 4.5,5.3 4.5,9.4 C4.5,14.8 12,22 12,22 C12,22 19.5,14.8 19.5,9.4 C19.5,5.3 16.2,2 12,2 Z M12,12 A2.6,2.6 0 1,0 12.01,12 Z";
    public const string DrawerPreference = "M12,2 L14.8,8.2 L21.5,8.8 L16.4,13.2 L17.9,19.8 L12,16.4 L6.1,19.8 L7.6,13.2 L2.5,8.8 L9.2,8.2 Z";
    public const string DrawerFingerprint = "M12,3 A9,9 0 0,0 4.2,7.5 M19.8,7.5 A9,9 0 0,1 21,12 M3,12 A9,9 0 0,0 4.5,17 M12,6.5 A5.5,5.5 0 0,0 6.5,12 C6.5,15 7.5,17.5 9.2,19.5 M17.5,12 A5.5,5.5 0 0,0 12,6.5 M14.8,19.5 C16.3,17.6 17.5,15.1 17.5,12 M12,10 A2,2 0 0,0 10,12 C10,15.2 10.9,18 12.5,20.5 M14,12 C14,14.3 14.3,16.5 15,18.2";

    // Status & Empty States
    public const string CheckCircle = "M12,2 A10,10 0 1,0 12.01,2 Z M8,12 L11,15 L16,9";
    public const string XCircle = "M12,2 A10,10 0 1,0 12.01,2 Z M9,9 L15,15 M15,9 L9,15";
    public const string Warning = "M12,2 L22,20 H2 Z M12,9 V13 M12,17 H12.01";
    public const string Lock = "M7,11 V7 A5,5 0 0,1 17,7 V11 M5,11 H19 V21 H5 Z";
    public const string Info = "M12,2 A10,10 0 1,0 12.01,2 Z M12,11 V16 M12,8 H12.01";
    public const string InboxEmpty = "M3,13 L6,5 H18 L21,13 V20 H3 Z M3,13 H8 L10,16 H14 L16,13 H21";
    public const string EmptyBrowserIllustration = "M6,22 H54 A4,4 0 0,1 58,26 V54 A4,4 0 0,1 54,58 H6 A4,4 0 0,1 2,54 V26 A4,4 0 0,1 6,22 Z M2,32 H58 M10,27 H12 M16,27 H18 M22,27 H24 M38,18 L60,6 L50,24 L45,18 Z M45,18 L52,13";

    // Cloud Phone & Virtual Screen Icons
    public const string OsAndroid = "M17.6,9.48 L19.44,6.3 C19.55,6.1 19.48,5.84 19.28,5.72 C19.08,5.6 18.82,5.68 18.7,5.88 L16.84,9.1 C15.38,8.44 13.74,8.07 12,8.07 C10.26,8.07 8.62,8.44 7.16,9.1 L5.3,5.88 C5.18,5.68 4.92,5.6 4.72,5.72 C4.52,5.84 4.45,6.1 4.56,6.3 L6.4,9.48 C3.3,11.16 1.2,14.26 1,17.9 H23 C22.8,14.26 20.7,11.16 17.6,9.48 Z M7,15 A1,1 0 1,1 7.01,15 Z M17,15 A1,1 0 1,1 17.01,15 Z";
    public const string OsIos = "M16.5,12.8 C16.5,10.2 18.6,9 18.7,8.9 C17.5,7.1 15.6,6.9 14.9,6.8 C13.3,6.6 11.8,7.7 11,7.7 C10.2,7.7 9,6.8 7.7,6.8 C6,6.8 4.4,7.8 3.6,9.3 C1.8,12.4 3.1,17 4.9,19.5 C5.7,20.7 6.8,22.1 8.1,22 C9.4,21.9 9.9,21.2 11.5,21.2 C13.1,21.2 13.5,22 14.9,22 C16.3,22 17.2,20.8 18,19.6 C19,18.1 19.4,16.7 19.4,16.6 C19.4,16.6 16.5,15.5 16.5,12.8 Z M14,5.1 C14.7,4.2 15.2,3 15.1,1.8 C14,1.8 12.7,2.5 11.9,3.4 C11.2,4.2 10.6,5.4 10.8,6.6 C12,6.7 13.2,6 14,5.1 Z";
    public const string ScreenControl = "M3,5 A2,2 0 0,1 5,3 H19 A2,2 0 0,1 21,5 V15 A2,2 0 0,1 19,17 H5 A2,2 0 0,1 3,15 Z M8,21 H16 M12,17 V21";
    public const string RotateScreen = "M16.5,3 H21 V7.5 M21,3 C17.5,3 14.5,4.6 12.6,7.1 M7,11 H17 A2,2 0 0,1 19,13 V19 A2,2 0 0,1 17,21 H7 A2,2 0 0,1 5,19 V13 A2,2 0 0,1 7,11 Z";
    public const string KeyHome = "M12,5 A7,7 0 1,0 12.01,5 Z";
    public const string KeyBack = "M17,5 L7,12 L17,19 Z";
    public const string KeyRecents = "M6,6 H18 V18 H6 Z";
    public const string PackageApp = "M12,2 L21,7 V17 L12,22 L3,17 V7 Z M3,7 L12,12 L21,7 M12,12 V22 M7.5,4.5 L16.5,9.5";
    public const string Camera = "M4,7 H7 L9,4 H15 L17,7 H20 A2,2 0 0,1 22,9 V18 A2,2 0 0,1 20,20 H4 A2,2 0 0,1 2,18 V9 A2,2 0 0,1 4,7 Z M12,10 A3.5,3.5 0 1,0 12.01,10 Z";
    public const string Battery = "M3,7 H19 A1,1 0 0,1 20,8 V16 A1,1 0 0,1 19,17 H3 A1,1 0 0,1 2,16 V8 A1,1 0 0,1 3,7 Z M22,10 V14 M6,10 H15 V14 H6 Z";
    public const string Signal = "M3,18 V15 M8,18 V12 M13,18 V9 M18,18 V5";
    public const string Power = "M12,2 V12 M6.2,6.2 A8,8 0 1,0 17.8,6.2";
    public const string VolumeUp = "M11,5 L6,9 H2 V15 H6 L11,19 Z M15.5,8.5 A5,5 0 0,1 15.5,15.5 M18.5,6 A9,9 0 0,1 18.5,18";
    public const string VolumeDown = "M11,5 L6,9 H2 V15 H6 L11,19 Z M15.5,9 A4.5,4.5 0 0,1 15.5,15";
    public const string ServerBox = "M4,4 H20 V10 H4 Z M4,14 H20 V20 H4 Z M8,7 H8.01 M8,17 H8.01 M12,7 H17 M12,17 H17";
}
