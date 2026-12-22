using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class FirstRunSetupViewModel : ViewModelBase
{
    private readonly IAppSettingsRepository _settingsRepository;
    private readonly IProfileStoragePathProvider _pathProvider;
    private readonly Func<Task<string?>>? _folderPicker;
    private readonly Action<bool>? _onCompleted;

    public FirstRunSetupViewModel(
        IAppSettingsRepository settingsRepository,
        IProfileStoragePathProvider pathProvider,
        string? initialPath = null,
        string? initialNotice = null,
        Func<Task<string?>>? folderPicker = null,
        Action<bool>? onCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(pathProvider);

        _settingsRepository = settingsRepository;
        _pathProvider = pathProvider;
        _folderPicker = folderPicker;
        _onCompleted = onCompleted;

        SuggestedPath = ProfileStoragePathProvider.GetSuggestedDefaultDirectory();
        _selectedPath = string.IsNullOrWhiteSpace(initialPath) ? SuggestedPath : initialPath.Trim();
        _statusMessage = initialNotice ?? "Hãy chọn thư mục trên ổ đĩa để lưu trữ dữ liệu Profile trình duyệt cô lập.";
    }

    public string SuggestedPath { get; }
    public bool IsConfirmed { get; private set; }

    [ObservableProperty]
    private string _selectedPath;

    [ObservableProperty]
    private string _statusMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _validationError = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public bool HasError => !string.IsNullOrWhiteSpace(ValidationError);

    [RelayCommand]
    public async Task BrowseFolderAsync()
    {
        ValidationError = string.Empty;
        if (_folderPicker is null)
        {
            return;
        }

        try
        {
            var picked = await _folderPicker().ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                SelectedPath = picked.Trim();
            }
        }
        catch (Exception ex)
        {
            ValidationError = $"Không thể mở hộp thoại chọn thư mục: {ex.Message}";
        }
    }

    [RelayCommand]
    public void UseDefaultPath()
    {
        ValidationError = string.Empty;
        SelectedPath = SuggestedPath;
    }

    [RelayCommand]
    public async Task ConfirmAsync()
    {
        ValidationError = string.Empty;
        IsBusy = true;
        try
        {
            if (!ProfileStoragePathProvider.ValidateWritableDirectory(
                    SelectedPath,
                    createIfMissing: true,
                    out var normalized,
                    out var error) || string.IsNullOrWhiteSpace(normalized))
            {
                ValidationError = error ?? "Thư mục lưu Profile không hợp lệ.";
                return;
            }

            await _settingsRepository
                .SetAsync(IProfileStoragePathProvider.ProfilesRootSettingKey, normalized)
                .ConfigureAwait(false);
            await _settingsRepository
                .SetAsync(IProfileStoragePathProvider.LegacyProfilesDirSettingKey, normalized)
                .ConfigureAwait(false);
            await _settingsRepository
                .SetAsync(IProfileStoragePathProvider.ProfilesRootConfiguredSettingKey, "true")
                .ConfigureAwait(false);

            _pathProvider.UpdateProfilesRoot(normalized);
            IsConfirmed = true;
            _onCompleted?.Invoke(true);
        }
        catch (Exception ex)
        {
            ValidationError = $"Không thể lưu cấu hình thư mục: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void ExitApp()
    {
        IsConfirmed = false;
        _onCompleted?.Invoke(false);
    }
}
