using CommunityToolkit.Mvvm.ComponentModel;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class PhoneProviderItemViewModel : ObservableObject
{
    public PhoneProviderItemViewModel(PhoneProviderConfig config, PhoneProviderCapabilities capabilities)
    {
        Config = config;
        Capabilities = capabilities;

        var badges = new List<string>();
        if (capabilities.SupportsProxyInjection) badges.Add("Proxy");
        if (capabilities.SupportsHardwareSpoofing) badges.Add("Spoof HW");
        if (capabilities.SupportsAppInstall) badges.Add("Apps");
        if (capabilities.SupportsScreenStream) badges.Add("Screen");
        if (capabilities.SupportsInputControl) badges.Add("Input");
        if (capabilities.SupportsFileTransfer) badges.Add("Files");
        CapabilitySummary = badges.Count > 0 ? string.Join(" • ", badges) : "Cơ bản";

        if (config.ProviderType == PhoneProviderType.RedroidDocker)
        {
            var redroid = RedroidProviderSettings.FromJson(config.CredentialsJson);
            _redroidImageName = redroid.ImageName;
            _redroidGpuMode = redroid.GpuMode;
            _redroidScrcpyMaxFps = redroid.ScrcpyMaxFps;
            _redroidScrcpyBitrate = redroid.ScrcpyBitrate;
            _redroidUseScrcpyByDefault = redroid.UseScrcpyByDefault;
            _redroidUseLightweightDisplay = redroid.HasDisplayOverride;
        }
    }

    public PhoneProviderConfig Config { get; }
    public PhoneProviderCapabilities Capabilities { get; }

    public Guid Id => Config.Id;
    public string Name => Config.Name;
    public PhoneProviderType ProviderType => Config.ProviderType;
    public bool IsEnabled => Config.IsEnabled;
    public bool IsSimulated => Config.ProviderType == PhoneProviderType.Simulated;
    public bool IsRedroid => Config.ProviderType == PhoneProviderType.RedroidDocker;
    public bool IsReady => IsEnabled && (IsSimulated || IsRedroid);
    public string StatusBadge => IsReady ? "Sẵn sàng" : "Giai đoạn 2";
    public IReadOnlyList<string> RedroidGpuModes { get; } = ["auto", "host", "guest"];
    public string OsSupportLabel => Config.SupportedOs switch
    {
        PhoneOsSupport.Android => "Android",
        PhoneOsSupport.iOS => "iOS",
        _ => "Android & iOS",
    };

    public string CapabilitySummary { get; }

    [ObservableProperty]
    private string _redroidImageName = RedroidProviderSettings.DefaultImageName;

    [ObservableProperty]
    private string _redroidGpuMode = RedroidProviderSettings.DefaultGpuMode;

    [ObservableProperty]
    private int _redroidScrcpyMaxFps = RedroidProviderSettings.DefaultScrcpyMaxFps;

    [ObservableProperty]
    private string _redroidScrcpyBitrate = RedroidProviderSettings.DefaultScrcpyBitrate;

    [ObservableProperty]
    private bool _redroidUseScrcpyByDefault = true;

    [ObservableProperty]
    private bool _redroidUseLightweightDisplay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveStatus))]
    private string _saveStatusMessage = string.Empty;

    public bool HasSaveStatus => !string.IsNullOrWhiteSpace(SaveStatusMessage);

    [ObservableProperty]
    private bool _isTesting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestResult))]
    private string _testResultMessage = string.Empty;

    [ObservableProperty]
    private bool _testSucceeded;

    public bool HasTestResult => !string.IsNullOrWhiteSpace(TestResultMessage);
}
