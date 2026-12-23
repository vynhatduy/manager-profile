using Avalonia.Controls;
using ManagerProfile.Desktop.ViewModels;

namespace ManagerProfile.Desktop.Views;

public partial class PhoneEditorDrawer : UserControl
{
    private PhoneEditorViewModel? _subscribedVm;

    public PhoneEditorDrawer()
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

        if (DataContext is PhoneEditorViewModel vm)
        {
            _subscribedVm = vm;
            vm.SectionRequested += OnSectionRequested;
        }
    }

    private void OnSectionRequested(object? sender, PhoneDrawerSection section)
    {
        Control? target = section switch
        {
            PhoneDrawerSection.Basic => this.FindControl<Control>("SectionBasic"),
            PhoneDrawerSection.Proxy => this.FindControl<Control>("SectionProxy"),
            PhoneDrawerSection.Hardware => this.FindControl<Control>("SectionHardware"),
            _ => null,
        };

        target?.BringIntoView();
    }
}
