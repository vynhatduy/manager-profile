using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ManagerProfile.Desktop.ViewModels;

namespace ManagerProfile.Desktop.Views;

public partial class ProfileEditorDialog : UserControl
{
    private ProfileEditorViewModel? _subscribedVm;

    public ProfileEditorDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.SectionRequested -= OnSectionRequested;
            _subscribedVm = null;
        }

        if (DataContext is ProfileEditorViewModel vm)
        {
            _subscribedVm = vm;
            vm.SectionRequested += OnSectionRequested;
        }
    }

    private void OnSectionRequested(object? sender, DrawerSection section)
    {
        Control? target = section switch
        {
            DrawerSection.Basic => this.FindControl<Control>("SectionBasic"),
            DrawerSection.Cookie => this.FindControl<Control>("SectionCookie"),
            DrawerSection.Proxy => this.FindControl<Control>("SectionProxy"),
            DrawerSection.Preference => this.FindControl<Control>("SectionPreference"),
            DrawerSection.Fingerprint => this.FindControl<Control>("SectionFingerprint"),
            _ => null,
        };

        target?.BringIntoView();
    }

    private async void OnPasteCookieClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfileEditorViewModel vm)
        {
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                return;
            }

            var text = await clipboard.TryGetTextAsync().ConfigureAwait(true);
            vm.ApplyPastedCookies(text);
        }
        catch
        {
            vm.CookieStatusMessage = "Không thể đọc nội dung từ clipboard.";
        }
    }

    private async void OnPickInlineVpnConfFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfileEditorViewModel vm)
        {
            return;
        }

        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null)
            {
                vm.InlineVpnErrorMessage = "Hộp thoại chọn file chưa khả dụng.";
                return;
            }

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Chọn file cấu hình WireGuard (.conf / .txt)",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("WireGuard Config (*.conf, *.txt)") { Patterns = ["*.conf", "*.txt"] },
                    new FilePickerFileType("All Files (*.*)") { Patterns = ["*.*"] },
                ],
            }).ConfigureAwait(true);

            var localPath = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                await vm.ImportInlineVpnConfFileAsync(localPath).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            vm.InlineVpnErrorMessage = $"Không thể mở file cấu hình: {ex.Message}";
        }
    }
}
