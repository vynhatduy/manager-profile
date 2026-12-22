using CommunityToolkit.Mvvm.ComponentModel;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class PlaceholderSectionViewModel : ViewModelBase
{
    public PlaceholderSectionViewModel(
        NavigationSection section,
        string title,
        string description,
        string iconPath,
        string milestoneLabel = "Scheduled for Task 3.2")
    {
        Section = section;
        Title = title;
        Description = description;
        IconPath = iconPath;
        MilestoneLabel = milestoneLabel;
    }

    public NavigationSection Section { get; }
    public string Title { get; }
    public string Description { get; }
    public string IconPath { get; }
    public string MilestoneLabel { get; }

    [ObservableProperty]
    private string _summaryBadge = string.Empty;
}
