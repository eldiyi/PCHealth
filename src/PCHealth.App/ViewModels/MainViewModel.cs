using CommunityToolkit.Mvvm.ComponentModel;

namespace PCHealth.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    public HealthViewModel Health { get; } = new();
    public SpaceViewModel Space { get; } = new();

    [ObservableProperty] private int _selectedTab;
}
