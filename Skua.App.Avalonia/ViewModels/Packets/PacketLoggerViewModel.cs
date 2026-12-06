using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace Skua.App.Avalonia.ViewModels.Packets;

public partial class PacketLoggerViewModel : BotControlViewModelBase, IDisposable
{
    private bool _disposed;
    public PacketLoggerViewModel(IEnumerable<PacketLogFilterViewModel> filters, IFlashUtil flash, IFileDialogService fileDialog)
        : base("Packet Logger")
    {
        _flash = flash;
        _fileDialog = fileDialog;
        _allPacketFilters = filters.ToList();
        _visiblePacketFilters = _allPacketFilters.ToList();
    }

    private readonly IFlashUtil _flash;
    private readonly IFileDialogService _fileDialog;
    private readonly FilteredPacketBuffer<string> _buffer = new();
    private readonly List<PacketLogFilterViewModel> _allPacketFilters;

    public ObservableCollection<string> FilteredPacketLogs => _buffer.Filtered;

    [ObservableProperty]
    private List<PacketLogFilterViewModel> _visiblePacketFilters;

    [ObservableProperty]
    private string _packetSearchText = string.Empty;

    [ObservableProperty]
    private string _filterSearchText = string.Empty;

    [ObservableProperty]
    private bool _logToFile;

    private bool _isReceivingPackets;

    public bool IsReceivingPackets
    {
        get => _isReceivingPackets;
        set
        {
            if (SetProperty(ref _isReceivingPackets, value))
            {
                ToggleLogger();
                OnPropertyChanged(nameof(StartStopText));
            }
        }
    }

    public string StartStopText => IsReceivingPackets ? "Stop Logging" : "Start Logging";

    [RelayCommand]
    private void ToggleLogging()
    {
        IsReceivingPackets = !IsReceivingPackets;
    }

    [RelayCommand]
    private void SavePacketLogs()
    {
        _fileDialog.SaveText(_buffer.All.ToList());
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _allPacketFilters.ForEach(f => f.IsChecked = false);
    }

    [RelayCommand]
    private void ClearPacketLogs() => _buffer.Clear();

    private void ToggleLogger()
    {
        _flash.FlashCall -= LogPackets;
        if (_isReceivingPackets)
            _flash.FlashCall += LogPackets;
    }

    protected override void OnActivated()
    {
        base.OnActivated();
        if (_isReceivingPackets)
            ToggleLogger();
    }

    protected override void OnDeactivated()
    {
        _flash.FlashCall -= LogPackets;
        base.OnDeactivated();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _flash.FlashCall -= LogPackets;
    }

    private bool _filterEnabled
    {
        get
        {
            foreach (PacketLogFilterViewModel filter in _allPacketFilters)
            {
                if (!filter.IsChecked)
                    return true;
            }
            return false;
        }
    }

    private void LogPackets(string function, object[] args)
    {
        if (function != "packet")
            return;

        string packetText = args[0].ToString()!;

        if (!_filterEnabled)
        {
            AddPacket(packetText);
            return;
        }

        string[] packet = packetText.Split(new[] { '%' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (PacketLogFilterViewModel filterVM in _allPacketFilters)
        {
            if (!filterVM.IsChecked && filterVM.Filter.Invoke(packet))
                return;
        }

        AddPacket(packetText);
    }

    partial void OnPacketSearchTextChanged(string value)
    {
        ApplyPacketSearch();
    }

    partial void OnFilterSearchTextChanged(string value)
    {
        ApplyFilterSearch();
    }

    private void AddPacket(string packetText)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _buffer.Add(packetText, MatchesPacketSearch);
            if (!LogToFile)
                return;

            try
            {
                string logDir = Path.Combine(Skua.Core.Models.ClientFileSources.SkuaDIR, "PacketLogs");
                Directory.CreateDirectory(logDir);
                string logPath = Path.Combine(logDir, $"packets-{DateTime.Now:yyyyMMdd}.log");
                File.AppendAllText(logPath, packetText + Environment.NewLine);
            }
            catch { }
        });
    }

    private void ApplyPacketSearch() => _buffer.Rebuild(MatchesPacketSearch);

    private void ApplyFilterSearch()
    {
        VisiblePacketFilters = _allPacketFilters.Where(MatchesFilterSearch).ToList();
    }

    private bool MatchesPacketSearch(string packet)
    {
        return string.IsNullOrWhiteSpace(PacketSearchText)
            || packet.Contains(PacketSearchText, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesFilterSearch(PacketLogFilterViewModel filter)
    {
        return string.IsNullOrWhiteSpace(FilterSearchText)
            || filter.Content.Contains(FilterSearchText, StringComparison.OrdinalIgnoreCase);
    }
}
