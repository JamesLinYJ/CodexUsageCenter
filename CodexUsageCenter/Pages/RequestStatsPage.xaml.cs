using CodexUsageCenter.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace CodexUsageCenter.Pages;

public sealed partial class RequestStatsPage : Page
{
    private bool _loadedOnce;

    public RequestStatsPage()
    {
        ViewModel = App.GetService<RequestStatsViewModel>();
        InitializeComponent();
    }

    public RequestStatsViewModel ViewModel { get; }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (_loadedOnce)
        {
            return;
        }

        _loadedOnce = true;
        await ViewModel.InitializeAsync();
    }

    private void OnCloseDetailClick(object sender, RoutedEventArgs e)
    {
        CloseDetailsAndRestoreFocus();
    }

    private async void OnRefreshAccelerator(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await ViewModel.RefreshAsync();
    }

    private void OnSearchAccelerator(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = SessionSearchBox.Focus(FocusState.Programmatic);
        SessionSearchBox.SelectAll();
    }

    private void OnEscapeAccelerator(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!ViewModel.HasSelection)
        {
            return;
        }

        args.Handled = true;
        CloseDetailsAndRestoreFocus();
    }

    private void CloseDetailsAndRestoreFocus()
    {
        ViewModel.SelectedEvent = null;
        var activeList = WideWorkspace.Visibility == Visibility.Visible
            ? WideRequestList
            : NarrowRequestList;
        activeList.Focus(FocusState.Programmatic);
    }
}
