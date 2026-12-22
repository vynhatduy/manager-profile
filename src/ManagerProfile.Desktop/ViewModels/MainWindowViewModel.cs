using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ManagerProfile.Core.Entities;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    public MainWindowViewModel(string databasePath, string platformName)
    {
        DatabasePath = databasePath;
        PlatformName = platformName;
    }

    public string AppTitle => "ManagerProfile";
    public string Subtitle => "Native Cross-Platform Antidetect Browser Manager (0% Web/WebView)";
    public string PlatformName { get; }
    public string DatabasePath { get; }

    public ObservableCollection<Profile> Profiles { get; } = [];

    [ObservableProperty]
    private int _schemaVersion;

    [ObservableProperty]
    private int _profileCount;

    [ObservableProperty]
    private int _groupCount;

    [ObservableProperty]
    private int _proxyCount;

    [ObservableProperty]
    private int _browserCoreCount;

    [ObservableProperty]
    private string _statusMessage = "Initializing local SQLite database...";

    public void ApplyDatabaseSummary(
        int schemaVersion,
        IReadOnlyList<Profile> profiles,
        int groupCount,
        int proxyCount,
        int browserCoreCount)
    {
        SchemaVersion = schemaVersion;
        Profiles.Clear();
        foreach (var profile in profiles)
        {
            Profiles.Add(profile);
        }

        ProfileCount = profiles.Count;
        GroupCount = groupCount;
        ProxyCount = proxyCount;
        BrowserCoreCount = browserCoreCount;
        StatusMessage = $"Ready • SQLite schema v{schemaVersion} • {PlatformName}";
    }

    public void ApplyDatabaseError(string errorMessage)
    {
        StatusMessage = $"Database error: {errorMessage}";
    }
}
