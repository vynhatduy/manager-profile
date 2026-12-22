using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ManagerProfile.Desktop.ViewModels;

namespace ManagerProfile.Desktop.Views;

public partial class FirstRunSetupDialog : Window
{
    public FirstRunSetupDialog()
    {
        InitializeComponent();
    }

    public async Task<string?> PickFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Chọn thư mục lưu Profile",
            AllowMultiple = false,
        }).ConfigureAwait(true);

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public void AttachViewModel(FirstRunSetupViewModel viewModel)
    {
        DataContext = viewModel;
    }
}
