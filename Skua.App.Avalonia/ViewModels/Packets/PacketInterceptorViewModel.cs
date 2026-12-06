using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Servers;
using Skua.Core.Utils;
using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.ViewModels.Packets;

public partial class PacketInterceptorViewModel : BotControlViewModelBase, IDisposable
{
    private readonly ICaptureProxy _gameProxy;
    private readonly IScriptServers _server;
    private readonly IScriptOption _options;
    private readonly IFileDialogService _fileDialog;
    private readonly IClipboardService _clipboard;
    private readonly InterceptorLogger _logger;
    private readonly List<PacketLogFilterViewModel> _allPacketFilters;
    private readonly FilteredPacketBuffer<InterceptedPacketViewModel> _buffer = new();
    private bool _disposed;

    [ObservableProperty]
    private Server? _selectedServer;

    public RangedObservableCollection<InterceptedPacketViewModel> Packets => _buffer.All;

    public ObservableCollection<InterceptedPacketViewModel> FilteredPackets => _buffer.Filtered;

    [ObservableProperty]
    private string _packetSearchText = string.Empty;

    private bool _isLogging = true;

    public bool IsLogging
    {
        get => _isLogging;
        set
        {
            if (SetProperty(ref _isLogging, value))
                SyncInterceptorRegistration(value && IsActive);
        }
    }

    private void SyncInterceptorRegistration(bool attach)
    {
        lock (_gameProxy.Interceptors)
        {
            if (attach)
            {
                if (!_gameProxy.Interceptors.Contains(_logger))
                    _gameProxy.Interceptors.Add(_logger);
            }
            else
            {
                _gameProxy.Interceptors.Remove(_logger);
            }
        }
    }

    [ObservableProperty]
    private ObservableCollection<Server> _serverList = new();

    [ObservableProperty]
    private List<PacketLogFilterViewModel> _visiblePacketFilters;

    [ObservableProperty]
    private string _filterSearchText = string.Empty;

    public bool Running => _gameProxy.Running;
    public IReadOnlyList<PacketLogFilterViewModel> PacketFilters => _allPacketFilters;

    public string ShownFiltersText => $"{_allPacketFilters.Count(f => f.IsChecked)} / {_allPacketFilters.Count}";

    public PacketInterceptorViewModel(
        IEnumerable<PacketLogFilterViewModel> filters,
        ICaptureProxy gameProxy,
        IScriptServers server,
        IScriptOption options,
        IFileDialogService fileDialog,
        IClipboardService clipboard)
        : base("Packet Interceptor")
    {
        _gameProxy = gameProxy;
        _server = server;
        _options = options;
        _fileDialog = fileDialog;
        _clipboard = clipboard;
        _allPacketFilters = filters.ToList();
        _visiblePacketFilters = _allPacketFilters.ToList();

        foreach (var filter in _allPacketFilters)
        {
            filter.PropertyChanged += OnFilterPropertyChanged;
        }

        _logger = new InterceptorLogger(OnPacketIntercepted);
    }

    [RelayCommand]
    private async Task RefreshServersAsync()
    {
        await LoadServersInternalAsync(forceUpdate: true);
    }

    private async Task LoadServersSafeAsync()
    {
        try
        {
            await LoadServersInternalAsync(forceUpdate: false);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"PacketInterceptorViewModel failed to load servers: {ex.Message}");
        }
    }

    private async Task LoadServersInternalAsync(bool forceUpdate)
    {
        List<Server>? servers = null;
        try
        {
            servers = await _server.GetServers(forceUpdate);
        }
        catch
        {
        }

        if (servers == null || servers.Count == 0)
        {
            servers = new List<Server>
            {
                new() { Name = "Artix", IP = "game.aq.com", Port = 5588 },
                new() { Name = "Galanoth", IP = "game.aq.com", Port = 5588 },
                new() { Name = "Safiria", IP = "game.aq.com", Port = 5588 },
                new() { Name = "Twilly", IP = "game.aq.com", Port = 5588 },
                new() { Name = "Twig", IP = "game.aq.com", Port = 5588 },
                new() { Name = "Yorumi", IP = "game.aq.com", Port = 5588 },
                new() { Name = "Yokai", IP = "game.aq.com", Port = 5588 },
                new() { Name = "Espada", IP = "game.aq.com", Port = 5588 },
                new() { Name = "Sir Ver", IP = "game.aq.com", Port = 5588 }
            };
        }

        Dispatcher.UIThread.Post(() =>
        {
            ServerList = new ObservableCollection<Server>(servers);
            if (SelectedServer == null && ServerList.Count > 0)
                SelectedServer = ServerList[0];
        });
    }

    private void OnPacketIntercepted(InterceptedPacketViewModel packet)
    {
        Dispatcher.UIThread.Post(() => _buffer.Add(packet, MatchesPacket));
    }

    partial void OnPacketSearchTextChanged(string value)
    {
        RefreshFilteredPackets();
    }

    partial void OnFilterSearchTextChanged(string value)
    {
        VisiblePacketFilters = _allPacketFilters
            .Where(f => string.IsNullOrWhiteSpace(value) || f.Content.Contains(value, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private void OnFilterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PacketLogFilterViewModel.IsChecked))
        {
            OnPropertyChanged(nameof(ShownFiltersText));
            RefreshFilteredPackets();
        }
    }

    private bool MatchesPacket(InterceptedPacketViewModel pkt)
    {
        if (!string.IsNullOrWhiteSpace(PacketSearchText) &&
            !pkt.Packet.Contains(PacketSearchText, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] commands = pkt.Commands;
        foreach (PacketLogFilterViewModel filter in _allPacketFilters)
        {
            if (filter.IsChecked && filter.Filter.Invoke(commands))
                return true;
        }

        return false;
    }

    public void RefreshFilteredPackets() => _buffer.Rebuild(MatchesPacket);

    public void CopyPackets(IEnumerable<InterceptedPacketViewModel> packets)
    {
        string textToCopy = string.Join(Environment.NewLine, packets.Select(p => p.Packet));
        if (!string.IsNullOrEmpty(textToCopy))
            _clipboard.SetText(textToCopy);
    }

    [RelayCommand]
    private void ClearPackets() => _buffer.Clear();

    [RelayCommand]
    private void ExportPackets()
    {
        _fileDialog.SaveText(Packets.Select(p => $"[{p.Direction}] {p.Packet.Replace("\r", "\\r").Replace("\n", "\\n")}").ToList());
    }

    [RelayCommand]
    private void ClearFilters()
    {
        foreach (var filter in _allPacketFilters)
        {
            filter.IsChecked = false;
        }
        RefreshFilteredPackets();
    }

    [RelayCommand]
    private void SelectAllFilters()
    {
        foreach (var filter in _allPacketFilters)
        {
            filter.IsChecked = true;
        }
        RefreshFilteredPackets();
    }

    [RelayCommand]
    private void InvertFilters()
    {
        foreach (var filter in _allPacketFilters)
        {
            filter.IsChecked = !filter.IsChecked;
        }
        RefreshFilteredPackets();
    }

    [RelayCommand]
    private void ConnectInterceptor()
    {
        if (_gameProxy.Running)
        {
            _gameProxy.Stop();
            OnPropertyChanged(nameof(Running));
            return;
        }

        Server? selectedServer = SelectedServer;
        if (selectedServer is null)
            return;

        bool relogin = _options.AutoRelogin;
        _options.AutoRelogin = false;

        try
        {
            IPAddress ip = IPAddress.TryParse(selectedServer.IP, out IPAddress? address)
                ? address
                : Dns.GetHostAddresses(selectedServer.IP).FirstOrDefault()
                    ?? throw new InvalidOperationException($"Could not resolve server address: {selectedServer.IP}");

            int port = selectedServer.Port != 0 ? selectedServer.Port : 5588;
            _gameProxy.Destination = new IPEndPoint(ip, port);
            _gameProxy.Start();

            if (!_gameProxy.Running)
                return;

            _server.Logout();
            _server.Login();
            _server.ConnectIP("127.0.0.1", port);
            OnPropertyChanged(nameof(Running));
        }
        catch
        {
            _gameProxy.Stop();
            OnPropertyChanged(nameof(Running));
            throw;
        }
        finally
        {
            _options.AutoRelogin = relogin;
        }
    }

    protected override void OnActivated()
    {
        Messenger.Register<PacketInterceptorViewModel, PropertyChangedMessage<bool>>(this, RunningChanged);
        SyncInterceptorRegistration(_isLogging);
        OnPropertyChanged(nameof(Running));
        if (ServerList.Count == 0)
            _ = LoadServersSafeAsync();
    }

    protected override void OnDeactivated()
    {
        SyncInterceptorRegistration(false);
        base.OnDeactivated();
    }

    private void RunningChanged(PacketInterceptorViewModel recipient, PropertyChangedMessage<bool> message)
    {
        if (message.PropertyName == nameof(ICaptureProxy.Running))
            recipient.OnPropertyChanged(nameof(recipient.Running));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        SyncInterceptorRegistration(false);
        foreach (var filter in _allPacketFilters)
            filter.PropertyChanged -= OnFilterPropertyChanged;
        _logger.Dispose();
        GC.SuppressFinalize(this);
    }
}

public class InterceptorLogger : IInterceptor, IDisposable
{
    public static readonly bool LogToFile = false;

    private readonly Action<InterceptedPacketViewModel> _addFunc;
    private readonly StreamWriter? _logWriter;
    private readonly object _logLock = new();

    public int Priority => int.MaxValue;

    public InterceptorLogger(Action<InterceptedPacketViewModel> addFunc)
    {
        _addFunc = addFunc;
        if (LogToFile)
        {
            string logPath = Path.Combine(ClientFileSources.SkuaDIR, "InterceptedLogs.txt");
            _logWriter = new StreamWriter(logPath, append: true) { AutoFlush = true };
        }
    }

    public void Intercept(MessageInfo message, bool outbound)
    {
        _addFunc(new(message.Content, message.Send ? outbound : null));

        if (LogToFile)
        {
            lock (_logLock)
            {
                string direction = message.Send ? (outbound ? "OUT" : "IN") : "UNKNOWN";
                _logWriter?.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{direction}] {message.Content}");
            }
        }
    }

    public void Dispose()
    {
        if (_logWriter != null)
        {
            _logWriter?.Dispose();
        }
    }
}
