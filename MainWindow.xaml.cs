using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DevClean.Models;
using DevClean.Services;
using DevClean.ViewModels;
using DevClean.Views;

namespace DevClean;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private TrayIconService? _trayIcon;

    public MainWindow(bool demo = false)
    {
        InitializeComponent();
        _viewModel = new MainViewModel(demo);
        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        _viewModel.StartScheduledTempClean();
        await _viewModel.InitializeAsync();
    }

    private async void OnManageMigrations(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.BeginMigrationManagement()) return;
        try { new MigrationWindow { Owner = this }.ShowDialog(); }
        finally { await _viewModel.EndMigrationManagementAsync(); }
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            HideToTray();
        }
    }

    private void HideToTray()
    {
        _trayIcon ??= new TrayIconService(
            () => Dispatcher.BeginInvoke(RestoreFromTray),
            () => Dispatcher.BeginInvoke(ExitFromTray));
        _trayIcon.Show();
        Hide();
    }

    private void RestoreFromTray()
    {
        _trayIcon?.Hide();
        WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    private void ExitFromTray()
    {
        _trayIcon?.Hide();
        Close();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _trayIcon?.Dispose();
        _trayIcon = null;
        _viewModel.Cancel();
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemList.SelectedItem is CleanItem item)
        {
            _viewModel.OpenItem(item);
        }
    }

    private void OnItemCheckBoxClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.CheckBox { DataContext: CleanItem item } checkBox)
        {
            item.Selected = checkBox.IsChecked == true;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsScanning) && !_viewModel.IsScanning)
        {
            Dispatcher.BeginInvoke(ScrollListToTop, DispatcherPriority.Background);
        }
    }

    private void ScrollListToTop()
    {
        FindVisualChild<System.Windows.Controls.ScrollViewer>(ItemList)?.ScrollToTop();
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            T? nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
