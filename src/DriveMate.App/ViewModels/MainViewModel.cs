using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriveMate.Connection;
using DriveMate.Contracts;
using DriveMate.Plugins.ServoDrive;

namespace DriveMate.App.ViewModels;

/// <summary>The main window's data and actions. It holds no screen controls, only plain values.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const int RefreshIntervalMs = 250;
    private const int MaxTcpPort = 65535;
    private const int MaxModbusUnitId = 247;

    private readonly ModbusTcpConnection _connection = new();
    private readonly ParameterService _parameters;
    private readonly DispatcherTimer _refreshTimer;
    private bool _refreshRunning;

    [ObservableProperty]
    private string _host = "127.0.0.1";

    [ObservableProperty]
    private string _portText = "1502";

    [ObservableProperty]
    private string _unitIdText = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisconnected))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisconnectCommand))]
    private bool _isConnected;

    [ObservableProperty]
    private string _statusMessage = "Not connected. Start the simulator, then press Connect.";

    [ObservableProperty]
    private bool _statusIsError;

    public MainViewModel()
    {
        _parameters = new ParameterService(_connection);

        Settings = new ObservableCollection<SettingRow>(
            ServoParameters.Settings.Select(p => new SettingRow(p, _parameters, OnCommunicationFailed)));
        LiveValues = new ObservableCollection<LiveValueRow>(
            ServoParameters.LiveValues.Select(p => new LiveValueRow(p)));

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RefreshIntervalMs) };
        _refreshTimer.Tick += OnRefreshTimerTick;
    }

    public ObservableCollection<SettingRow> Settings { get; }

    public ObservableCollection<LiveValueRow> LiveValues { get; }

    public bool IsDisconnected => !IsConnected;

    [RelayCommand(CanExecute = nameof(IsDisconnected))]
    private async Task ConnectAsync()
    {
        if (!int.TryParse(PortText, out int port) || port is < 1 or > MaxTcpPort)
        {
            ShowStatus($"Port must be a whole number from 1 to {MaxTcpPort}.", isError: true);
            return;
        }

        if (!byte.TryParse(UnitIdText, out byte unitId) || unitId is < 1 or > MaxModbusUnitId)
        {
            ShowStatus($"Unit ID must be a whole number from 1 to {MaxModbusUnitId}.", isError: true);
            return;
        }

        try
        {
            ShowStatus($"Connecting to {Host}:{port}...", isError: false);
            await _connection.ConnectAsync(Host, port, unitId);
            IsConnected = true;
            await RefreshValuesAsync();
            _refreshTimer.Start();
            ShowStatus($"Connected to {Host}:{port}, unit {unitId}.", isError: false);
        }
        catch (DeviceCommunicationException ex)
        {
            OnCommunicationFailed(ex);
        }
    }

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private void Disconnect()
    {
        _refreshTimer.Stop();
        _connection.Disconnect();
        IsConnected = false;
        ShowStatus("Disconnected.", isError: false);
    }

    private async void OnRefreshTimerTick(object? sender, EventArgs e)
    {
        // Skip this tick if the previous refresh hasn't finished, so requests can't pile up.
        if (_refreshRunning)
        {
            return;
        }

        _refreshRunning = true;
        try
        {
            await RefreshValuesAsync();
        }
        catch (DeviceCommunicationException ex)
        {
            OnCommunicationFailed(ex);
        }
        finally
        {
            _refreshRunning = false;
        }
    }

    private async Task RefreshValuesAsync()
    {
        foreach (LiveValueRow row in LiveValues)
        {
            row.ValueText = ValueText.Format(await _parameters.ReadAsync(row.Definition));
        }

        // Settings refresh too, because the device can change them itself: a fault clears Enable.
        foreach (SettingRow row in Settings)
        {
            row.ShowValue(await _parameters.ReadAsync(row.Definition));
        }
    }

    private void OnCommunicationFailed(DeviceCommunicationException error)
    {
        ShowStatus(error.Message, isError: true);

        // A refusal keeps the connection. A lost connection must be shown as lost, not left looking live.
        if (!_connection.IsConnected)
        {
            _refreshTimer.Stop();
            IsConnected = false;
            foreach (LiveValueRow row in LiveValues)
            {
                row.ValueText = "-";
            }

            foreach (SettingRow row in Settings)
            {
                row.CurrentText = "-";
            }
        }
    }

    private void ShowStatus(string message, bool isError)
    {
        StatusMessage = message;
        StatusIsError = isError;
    }

    public void Dispose()
    {
        _refreshTimer.Stop();
        _connection.Dispose();
    }
}
