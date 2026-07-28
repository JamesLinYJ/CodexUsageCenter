using CodexUsageCenter.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel;

namespace CodexUsageCenter.Pages;

public sealed partial class OverviewPage : Page
{
    public OverviewPage()
    {
        ViewModel = DesignMode.DesignModeEnabled
            ? OverviewViewModel.CreateDesignTime()
            : App.GetService<OverviewViewModel>();
        InitializeComponent();
    }

    public OverviewViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs eventArgs)
    {
        base.OnNavigatedTo(eventArgs);
        await ViewModel.InitializeAsync();
    }
}
