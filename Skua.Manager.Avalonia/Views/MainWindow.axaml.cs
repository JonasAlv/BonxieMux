using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Skua.Core.Messaging;
using Skua.Manager.Avalonia.ViewModels;
using Skua.Shared.Avalonia.Services;
using Skua.Shared.Avalonia.ViewModels;
using System.ComponentModel;

namespace Skua.Manager.Avalonia.Views;

public partial class MainWindow : Window
{
    private readonly ManagerMainViewModel _viewModel;
    private readonly ApplicationThemesViewModel _themesViewModel;
    private readonly AccountManagerViewModel? _accountManagerViewModel;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = null!;
        _themesViewModel = null!;
    }

    [ActivatorUtilitiesConstructor]
    public MainWindow(
        ManagerMainViewModel viewModel,
        ApplicationThemesViewModel themesViewModel,
        AccountManagerViewModel? accountManagerViewModel = null)
    {
        InitializeComponent();
        try { ThemeResourceApplicator.ApplyTitleBarTheme(this); } catch { }

        _viewModel = viewModel;
        _themesViewModel = themesViewModel;
        _accountManagerViewModel = accountManagerViewModel;

        DataContext = _viewModel;
        TitleBar.SetInstanceArtworkPath(_themesViewModel.ManagerTitleBarArtworkPath);
        _themesViewModel.PropertyChanged += OnThemesViewModelPropertyChanged;

        AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        StrongReferenceMessenger.Default.Register<MainWindow, ShowMainWindowMessage>(this, ShowManager);
        StrongReferenceMessenger.Default.Register<MainWindow, ExitManagerMessage>(this, AllowClose);

        WindowPlacementHelper.CenterOnActiveScreen(this);

        Opened += (_, _) =>
        {
            try { ThemeResourceApplicator.ApplyTitleBarTheme(this); } catch { }
        };

        Activated += (_, _) =>
        {
            try { _accountManagerViewModel?.ScheduleReload(); } catch { }
        };
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            _viewModel.IsActive = false;
            return;
        }

        _viewModel.IsActive = false;
        _viewModel.StatusBar.Dispose();
        _themesViewModel.PropertyChanged -= OnThemesViewModelPropertyChanged;
        StrongReferenceMessenger.Default.UnregisterAll(this);
        base.OnClosing(e);
    }

    private void OnThemesViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ApplicationThemesViewModel.ManagerTitleBarArtworkPath))
            Dispatcher.UIThread.Post(() => TitleBar.SetInstanceArtworkPath(_themesViewModel.ManagerTitleBarArtworkPath));
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && FocusManager?.GetFocusedElement() is not TextBox)
        {
            int tabIndex = e.Key switch
            {
                >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
                >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
                _ => -1
            };
            if (tabIndex >= 0 && tabIndex < _viewModel.Tabs.Count)
            {
                _viewModel.SelectedTab = _viewModel.Tabs[tabIndex];
                e.Handled = true;
            }
        }
    }

    private void ShowManager(MainWindow recipient, ShowMainWindowMessage message)
    {
        if (!recipient.IsVisible)
            recipient.Show();

        if (recipient.WindowState == WindowState.Minimized)
            recipient.WindowState = WindowState.Normal;

        recipient.Activate();
        recipient.Topmost = true;
        recipient.Topmost = false;
        recipient.Focus();
    }

    private void AllowClose(MainWindow recipient, ExitManagerMessage message)
    {
        recipient._allowClose = true;
    }
}
