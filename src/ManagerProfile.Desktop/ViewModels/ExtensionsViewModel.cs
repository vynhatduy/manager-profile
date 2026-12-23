using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class ExtensionRowViewModel : ObservableObject
{
    private readonly Func<ExtensionRowViewModel, Task> _toggleAction;
    private readonly Func<ExtensionRowViewModel, Task> _deleteAction;

    public ExtensionRowViewModel(
        BrowserExtension entity,
        int usageCount,
        Func<ExtensionRowViewModel, Task> toggleAction,
        Func<ExtensionRowViewModel, Task> deleteAction)
    {
        Entity = entity;
        _isEnabledByDefault = entity.IsEnabledByDefault;
        UsageCount = usageCount;
        _toggleAction = toggleAction;
        _deleteAction = deleteAction;

        ToggleDefaultCommand = new AsyncRelayCommand(() => _toggleAction(this));
        DeleteCommand = new AsyncRelayCommand(() => _deleteAction(this));
    }

    public BrowserExtension Entity { get; }
    public Guid Id => Entity.Id;
    public string Name => Entity.Name;
    public string VersionDisplay => string.IsNullOrWhiteSpace(Entity.Version) ? "—" : Entity.Version;
    public string Path => Entity.Path;
    public string Description => string.IsNullOrWhiteSpace(Entity.Description) ? "—" : Entity.Description;
    public int UsageCount { get; }

    public IAsyncRelayCommand ToggleDefaultCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EnabledLabel))]
    private bool _isEnabledByDefault;

    public string EnabledLabel => IsEnabledByDefault ? "Bật" : "Tắt";
}

public sealed partial class ExtensionsViewModel : ViewModelBase
{
    private readonly IExtensionRepository _extensionRepository;
    private readonly IProfileRepository _profileRepository;
    private readonly Action<Action> _dispatchToUi;
    private readonly Func<Task<string?>>? _folderPicker;

    public ExtensionsViewModel(
        IExtensionRepository extensionRepository,
        IProfileRepository profileRepository,
        Action<Action>? dispatchToUi = null,
        Func<Task<string?>>? folderPicker = null)
    {
        ArgumentNullException.ThrowIfNull(extensionRepository);
        ArgumentNullException.ThrowIfNull(profileRepository);

        _extensionRepository = extensionRepository;
        _profileRepository = profileRepository;
        _dispatchToUi = dispatchToUi ?? (action => action());
        _folderPicker = folderPicker;
    }

    public ObservableCollection<ExtensionRowViewModel> Extensions { get; } = [];

    [ObservableProperty]
    private string _extensionPathInput = string.Empty;

    [ObservableProperty]
    private string _nameOverrideInput = string.Empty;

    [ObservableProperty]
    private bool _enabledByDefaultInput;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoExtensions))]
    private int _totalCount;

    public bool HasNoExtensions => TotalCount == 0;

    [ObservableProperty]
    private string _feedbackMessage = string.Empty;

    [RelayCommand]
    public async Task BrowseExtensionFolderAsync()
    {
        if (_folderPicker is null)
        {
            return;
        }

        try
        {
            var picked = await _folderPicker().ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                _dispatchToUi(() =>
                {
                    ExtensionPathInput = picked;
                    FeedbackMessage = $"Đã chọn thư mục: {picked}";
                });
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Không thể mở hộp thoại chọn thư mục: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        try
        {
            var extensions = await _extensionRepository.GetAllAsync().ConfigureAwait(false);
            var profiles = await _profileRepository.GetAllAsync().ConfigureAwait(false);

            var usage = new Dictionary<Guid, int>();
            foreach (var profile in profiles)
            {
                if (string.IsNullOrWhiteSpace(profile.ExtensionIdsJson))
                {
                    continue;
                }

                try
                {
                    var ids = JsonSerializer.Deserialize<Guid[]>(profile.ExtensionIdsJson) ?? [];
                    foreach (var id in ids.Distinct())
                    {
                        usage[id] = usage.GetValueOrDefault(id) + 1;
                    }
                }
                catch
                {
                }
            }

            _dispatchToUi(() =>
            {
                Extensions.Clear();
                foreach (var ext in extensions)
                {
                    Extensions.Add(new ExtensionRowViewModel(
                        ext,
                        usage.GetValueOrDefault(ext.Id),
                        ToggleExtensionAsync,
                        DeleteExtensionAsync));
                }

                TotalCount = Extensions.Count;
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Không tải được danh sách Extension: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task AddExtensionAsync()
    {
        if (string.IsNullOrWhiteSpace(ExtensionPathInput))
        {
            FeedbackMessage = "Hãy nhập đường dẫn thư mục Extension đã giải nén.";
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(ExtensionPathInput.Trim());
            var info = ExtensionManifestReader.Read(fullPath);
            var name = string.IsNullOrWhiteSpace(NameOverrideInput) ? info.Name : NameOverrideInput.Trim();

            var created = await _extensionRepository.CreateAsync(new BrowserExtension
            {
                Name = name,
                Version = info.Version,
                Path = fullPath,
                Description = info.Description,
                IsEnabledByDefault = EnabledByDefaultInput,
            }).ConfigureAwait(false);

            _dispatchToUi(() =>
            {
                ExtensionPathInput = string.Empty;
                NameOverrideInput = string.Empty;
                EnabledByDefaultInput = false;
                FeedbackMessage = info.HasManifest
                    ? $"Đã thêm Extension '{created.Name}' ({created.Version ?? "chưa rõ phiên bản"})."
                    : $"Đã thêm thư mục '{created.Name}' (không tìm thấy manifest.json).";
            });

            await LoadAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Không thêm được Extension: {ex.Message}");
        }
    }

    private async Task ToggleExtensionAsync(ExtensionRowViewModel row)
    {
        row.Entity.IsEnabledByDefault = !row.Entity.IsEnabledByDefault;
        await _extensionRepository.UpdateAsync(row.Entity).ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            row.IsEnabledByDefault = row.Entity.IsEnabledByDefault;
            FeedbackMessage = $"'{row.Name}' mặc định: {row.EnabledLabel}.";
        });
    }

    private async Task DeleteExtensionAsync(ExtensionRowViewModel row)
    {
        await _extensionRepository.DeleteAsync(row.Id).ConfigureAwait(false);
        _dispatchToUi(() => FeedbackMessage = $"Đã xóa '{row.Name}' khỏi thư viện (thư mục vẫn giữ trên đĩa).");
        await LoadAsync().ConfigureAwait(false);
    }
}
