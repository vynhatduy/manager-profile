namespace ManagerProfile.Desktop.ViewModels;

public enum NavigationSection
{
    Profiles = 0,
    Proxies = 1,
    Extensions = 2,
    BrowserCores = 3,
    Automation = 4,
    Settings = 5,
}

public enum DashboardQuickTab
{
    All = 0,
    Running = 1,
    Group = 2,
    Tag = 3,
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

public sealed record FilterOption<T>(string Label, T Value)
{
    public override string ToString() => Label;
}
