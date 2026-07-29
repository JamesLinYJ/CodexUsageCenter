using CodexUsageCenter.Application;
using CodexUsageCenter.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace CodexUsageCenter;

public sealed partial class MainPage : Page
{
    private readonly IUsageChangeNotifier _usageChangeNotifier;
    private readonly IPricingService _pricingService;
    private readonly DispatcherTimer _refreshDebounceTimer;

    public MainPage()
    {
        InitializeComponent();
        _refreshDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(350),
        };
        _refreshDebounceTimer.Tick += OnRefreshDebounceTick;
        _usageChangeNotifier = App.GetService<IUsageChangeNotifier>();
        _pricingService = App.GetService<IPricingService>();
        _usageChangeNotifier.UsageDataChanged += OnUsageDataChanged;
        _pricingService.PricesChanged += OnPricesChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        NavigateTo(typeof(OverviewPage));
    }

    private void OnUsageDataChanged(
        object? sender,
        UsageDataChangedEventArgs eventArgs)
    {
        ScheduleRefresh();
    }

    private void OnPricesChanged(object? sender, EventArgs eventArgs)
    {
        ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        DispatcherQueue.TryEnqueue(
            () =>
            {
                _refreshDebounceTimer.Stop();
                _refreshDebounceTimer.Start();
            });
    }

    private async void OnRefreshDebounceTick(object? sender, object args)
    {
        _refreshDebounceTimer.Stop();
        try
        {
            switch (ContentFrame.Content)
            {
                case OverviewPage overview:
                    await overview.ViewModel.InitializeAsync();
                    break;
                case RequestStatsPage requests:
                    await requests.ViewModel.RefreshAsync();
                    break;
                case TokensPage tokens:
                    await tokens.ViewModel.RefreshCommand.ExecuteAsync(null);
                    break;
                case SettingsPage settings:
                    await settings.ViewModel.RefreshPricingAsync();
                    break;
            }
        }
        catch
        {
            // Each page owns and renders its own user-facing error state.
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _refreshDebounceTimer.Stop();
        _usageChangeNotifier.UsageDataChanged -= OnUsageDataChanged;
        _pricingService.PricesChanged -= OnPricesChanged;
        _refreshDebounceTimer.Tick -= OnRefreshDebounceTick;
        Unloaded -= OnUnloaded;
    }

    private void Navigation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string destination } navigationButton)
        {
            return;
        }

        Grid.SetColumn(NavigationLens, Grid.GetColumn(navigationButton));
        Type pageType = destination switch
        {
            "Requests" => typeof(RequestStatsPage),
            "Tokens" => typeof(TokensPage),
            "Settings" => typeof(SettingsPage),
            _ => typeof(OverviewPage)
        };

        NavigateTo(pageType);
    }

    private void NavigateTo(Type pageType)
    {
        if (ContentFrame.CurrentSourcePageType == pageType)
        {
            return;
        }

        ContentFrame.Navigate(
            pageType,
            null,
            new EntranceNavigationTransitionInfo());
    }
}
