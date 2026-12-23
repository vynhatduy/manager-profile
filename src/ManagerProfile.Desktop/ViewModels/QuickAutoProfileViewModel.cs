using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class QuickAutoProfileViewModel : ViewModelBase
{
    private readonly IAutoProfileConfigurator _configurator;
    private readonly IGroupRepository _groupRepository;
    private readonly Func<Task>? _onCreated;
    private readonly Action<Action> _dispatchToUi;

    public QuickAutoProfileViewModel(
        IAutoProfileConfigurator configurator,
        IGroupRepository groupRepository,
        Func<Task>? onCreated = null,
        Action<Action>? dispatchToUi = null)
    {
        ArgumentNullException.ThrowIfNull(configurator);
        ArgumentNullException.ThrowIfNull(groupRepository);

        _configurator = configurator;
        _groupRepository = groupRepository;
        _onCreated = onCreated;
        _dispatchToUi = dispatchToUi ?? (action => action());

        EngineOptions =
        [
            new("Tự động chọn tốt nhất (ưu tiên Core nhẹ)", null),
            new("Portable Chromium (Antidetect C++)", BrowserEngineType.PortableChromium),
            new("Google Chrome", BrowserEngineType.Chrome),
            new("Microsoft Edge", BrowserEngineType.Edge),
            new("Brave Browser", BrowserEngineType.Brave),
            new("Cốc Cốc", BrowserEngineType.CocCoc),
        ];

        ProxyModeOptions =
        [
            new("Tự chia đều Proxy đang Live (nếu có)", AutoProfileProxyMode.BalancedLiveProxies),
            new("Kết nối trực tiếp (Direct)", AutoProfileProxyMode.Direct),
        ];

        _selectedEngineOption = EngineOptions[0];
        _selectedProxyModeOption = ProxyModeOptions[0];
        GroupOptions.Add(new("Không phân nhóm", null));
        _selectedGroupOption = GroupOptions[0];
    }

    public IReadOnlyList<FilterOption<BrowserEngineType?>> EngineOptions { get; }
    public IReadOnlyList<FilterOption<AutoProfileProxyMode>> ProxyModeOptions { get; }
    public ObservableCollection<FilterOption<Guid?>> GroupOptions { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountError))]
    [NotifyPropertyChangedFor(nameof(HasCountError))]
    [NotifyPropertyChangedFor(nameof(CanCreate))]
    private int _count = 5;

    [ObservableProperty]
    private string _namePrefix = string.Empty;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedGroupOption;

    [ObservableProperty]
    private FilterOption<BrowserEngineType?> _selectedEngineOption;

    [ObservableProperty]
    private FilterOption<AutoProfileProxyMode> _selectedProxyModeOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCreate))]
    private bool _isCreating;

    [ObservableProperty]
    private string _validationError = string.Empty;

    public string CountError => InputValidationHelper.ValidateIntRange(
        Count,
        AutoProfileRequest.MinBatchCount,
        AutoProfileRequest.MaxBatchCount,
        "Số lượng hồ sơ");
    public bool HasCountError => !string.IsNullOrEmpty(CountError);
    public bool CanCreate => !IsCreating && !HasCountError;

    [ObservableProperty]
    private string _resultMessage = string.Empty;

    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        var groups = await _groupRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            GroupOptions.Clear();
            GroupOptions.Add(new("Không phân nhóm", null));
            foreach (var g in groups)
            {
                GroupOptions.Add(new(g.Name, g.Id));
            }

            SelectedGroupOption = GroupOptions[0];
            ValidationError = string.Empty;
            ResultMessage = string.Empty;
            IsOpen = true;
        });
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        ValidationError = string.Empty;
    }

    [RelayCommand]
    public async Task CreateBatchAsync()
    {
        ValidationError = string.Empty;
        if (Count < AutoProfileRequest.MinBatchCount || Count > AutoProfileRequest.MaxBatchCount)
        {
            ValidationError = $"Số lượng phải từ {AutoProfileRequest.MinBatchCount} đến {AutoProfileRequest.MaxBatchCount}.";
            return;
        }

        _dispatchToUi(() => IsCreating = true);
        try
        {
            var result = await _configurator.CreateQuickProfilesAsync(new AutoProfileRequest
            {
                Count = Count,
                NamePrefix = NamePrefix?.Trim() ?? string.Empty,
                PreferredEngine = SelectedEngineOption.Value,
                GroupId = SelectedGroupOption?.Value,
                ProxyMode = SelectedProxyModeOption.Value,
            }).ConfigureAwait(false);

            if (_onCreated is not null)
            {
                await _onCreated().ConfigureAwait(false);
            }

            _dispatchToUi(() =>
            {
                ResultMessage = result.SummaryMessage;
                IsOpen = false;
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ValidationError = $"Không thể tạo profile: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsCreating = false);
        }
    }
}
