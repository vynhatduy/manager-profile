namespace ManagerProfile.Core.Enums;

public enum PhoneOsType
{
    Android = 0,
    iOS = 1,
}

public enum PhoneOsSupport
{
    Android = 0,
    iOS = 1,
    Both = 2,
}

public enum PhoneStatus
{
    Stopped = 0,
    Booting = 1,
    Running = 2,
    Rebooting = 3,
    Error = 4,
}

public enum PhoneProviderType
{
    Simulated = 0,
    LocalAdbBox = 1,
    LocalIosBox = 2,
    CloudApi = 3,
    CustomHttp = 4,
    RedroidDocker = 5,
}

public enum PhoneInputCommandType
{
    Tap = 0,
    Swipe = 1,
    Text = 2,
    KeyEvent = 3,
}

public enum PhoneKeyEvent
{
    Home = 0,
    Back = 1,
    Recents = 2,
    Power = 3,
    VolumeUp = 4,
    VolumeDown = 5,
    Rotate = 6,
}

public enum PhoneScreenOrientation
{
    Portrait = 0,
    Landscape = 1,
}

public enum PhoneRamOptimizationMode
{
    Standard = 0,
    Balanced = 1,
    UltraLowRam = 2,
}
