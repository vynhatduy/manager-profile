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

public sealed record FilterOption<T>(string Label, T Value)
{
    public override string ToString() => Label;
}
