using CommunityToolkit.Mvvm.ComponentModel;

namespace ManagerProfile.Desktop.ViewModels;

public enum ProfileEditorMode
{
    Create = 0,
    Edit = 1,
    Clone = 2,
}

public enum ProxyAssignMode
{
    RoundRobin = 0,
    Shared = 1,
}

public partial class SelectableItem<T> : ObservableObject
{
    public SelectableItem(T value, string label, bool isSelected = false)
    {
        Value = value;
        Label = label;
        _isSelected = isSelected;
    }

    public T Value { get; }
    public string Label { get; }

    [ObservableProperty]
    private bool _isSelected;
}

public sealed class SelectableGuidItem(Guid value, string label, bool isSelected = false)
    : SelectableItem<Guid>(value, label, isSelected);
