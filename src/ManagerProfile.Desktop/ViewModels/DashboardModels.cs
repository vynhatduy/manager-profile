namespace ManagerProfile.Desktop.ViewModels;

public enum NavigationSection
{
    Profiles = 0,
    Proxies = 1,
    Extensions = 2,
    Automation = 4,
    Settings = 5,
    CloudPhones = 6,
}

public enum PhoneDrawerSection
{
    Basic = 0,
    Proxy = 1,
    Hardware = 2,
}

public enum DashboardQuickTab
{
    All = 0,
    Running = 1,
    Group = 2,
    Tag = 3,
    Trash = 4,
}

public enum DrawerSection
{
    Basic = 0,
    Cookie = 1,
    Proxy = 2,
    Preference = 3,
    Fingerprint = 4,
}

public enum ProxyInputMode
{
    Direct = 0,
    FromPool = 1,
    QuickManual = 2,
}

public enum ProxyVaultTab
{
    Proxies = 0,
    Vpns = 1,
}

public enum SettingsSection
{
    General = 0,
    CloudSync = 1,
    Maintenance = 2,
    Updates = 3,
    Diagnostics = 4,
}

public sealed record FilterOption<T>(string Label, T Value)
{
    public override string ToString() => Label;
}
