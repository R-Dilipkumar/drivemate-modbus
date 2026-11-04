using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriveMate.Connection;
using DriveMate.Contracts;
using DriveMate.Core;

namespace DriveMate.App.ViewModels;

/// <summary>
/// The main window's data and actions. It knows nothing about any particular device:
/// everything device-specific comes from the selected plugin.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const int RefreshIntervalMs = 100;
    private const int SettingsRefreshEveryTicks = 5;
    private const double GraphWindowSec = 60;
    private const int MaxTcpPort = 65535;
    private const int MaxModbusUnitId = 247;

    private readonly ModbusTcpConnection _connection = new();
    private readonly ParameterService _parameters;
    private readonly SetupService _setups;
    private readonly IUserDialogs _dialogs;
    private readonly DispatcherTimer _refreshTimer;
    private readonly ValueHistory _history = new(GraphWindowSec);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<string, double> _latestValues = [];

    private DeviceSession? _session;
    private bool _refreshRunning;
    private int _ticksSinceSettingsRefresh;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    private IDevicePlugin? _selectedPlugin;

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
    [NotifyCanExecuteChangedFor(nameof(SaveSetupCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadSetupCommand))]
    private bool _isConnected;

    [ObservableProperty]
    private string _statusMessage = "";

    [ObservableProperty]
    private bool _statusIsError;

    [ObservableProperty]
    private object? _pluginScreen;

    [ObservableProperty]
    private string _pluginScreenTitle = "Device";

    [ObservableProperty]
    private ParameterDefinition? _selectedGraphValue;

    public MainViewModel(PluginLoadResult plugins, IUserDialogs dialogs)
    {
        _dialogs = dialogs;
        _parameters = new ParameterService(_connection);
        _setups = new SetupService(_parameters);

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RefreshIntervalMs) };
        _refreshTimer.Tick += OnRefreshTimerTick;

        Plugins = new ObservableCollection<IDevicePlugin>(plugins.Plugins);
        SelectedPlugin = Plugins.FirstOrDefault();
        ShowPluginLoadResult(plugins);
    }

    /// <summary>Raised after new values arrive, so the window can redraw its graph.</summary>
    public event EventHandler? GraphDataChanged;

    public ObservableCollection<IDevicePlugin> Plugins { get; }

    public ObservableCollection<SettingRow> Settings { get; } = [];

    public ObservableCollection<LiveValueRow> LiveValues { get; } = [];

    public ObservableCollection<ParameterDefinition> GraphChoices { get; } = [];

    public bool IsDisconnected => !IsConnected;

    public string GraphAxisLabel => SelectedGraphValue is { } value
        ? $"{value.Name} ({value.Unit})".Replace(" ()", "")
        : "";

    public (double[] SecondsAgo, double[] Values) GetGraphSeries() =>
        SelectedGraphValue is { } value ? _history.Get(value.Id, _clock.Elapsed.TotalSeconds) : ([], []);

    /// <summary>Called by the generated SelectedPlugin property whenever a different device type is picked.</summary>
    partial void OnSelectedPluginChanged(IDevicePlugin? value)
    {
        Settings.Clear();
        LiveValues.Clear();
        GraphChoices.Clear();
        PluginScreen = null;
        _session = null;
        _history.Clear();
        _latestValues.Clear();

        if (value is null)
        {
            return;
        }

        foreach (ParameterDefinition parameter in value.Settings)
        {
            Settings.Add(new SettingRow(parameter, _parameters, OnCommunicationFailed));
        }

        foreach (ParameterDefinition parameter in value.LiveValues)
        {
            LiveValues.Add(new LiveValueRow(parameter));
            if (parameter.CanBeGraphed)
            {
                GraphChoices.Add(parameter);
            }
        }

        SelectedGraphValue = GraphChoices.FirstOrDefault();
        CreatePluginScreen(value);
    }

    partial void OnSelectedGraphValueChanged(ParameterDefinition? value) => OnPropertyChanged(nameof(GraphAxisLabel));

    private void CreatePluginScreen(IDevicePlugin plugin)
    {
        _session = new DeviceSession(_parameters, OnCommunicationFailed);
        PluginScreenTitle = plugin.ScreenTitle;
        try
        {
            object screen = plugin.CreateScreen(_session);
            if (screen is not UIElement)
            {
                throw new InvalidOperationException($"CreateScreen returned {screen.GetType().Name}, which isn't a WPF element.");
            }

            PluginScreen = screen;
        }
        catch (Exception ex)
        {
            // This is outside code, so it can fail in any way. The rest of the app still works.
            ShowStatus($"{plugin.DisplayName}: its screen failed to open. {ex.GetType().Name}: {ex.Message}", isError: true);
        }
    }

    private void ShowPluginLoadResult(PluginLoadResult result)
    {
        if (result.Failures.Count > 0)
        {
            string details = string.Join(" ", result.Failures.Select(f => $"{Path.GetFileName(f.Location)}: {f.Reason}"));
            ShowStatus($"{result.Failures.Count} plugin(s) failed to load. {details}", isError: true);
        }
        else if (result.Plugins.Count == 0)
        {
            ShowStatus("No device plugins were found.", isError: true);
        }
        else if (StatusMessage.Length == 0)
        {
            ShowStatus("Not connected. Start the simulator, then press Connect.", isError: false);
        }
    }

    private bool CanConnect() => IsDisconnected && SelectedPlugin is not null;

    [RelayCommand(CanExecute = nameof(CanConnect))]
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
            await RefreshValuesAsync(includeSettings: true);
            _refreshTimer.Start();
            ShowStatus($"Connected to {Host}:{port}, unit {unitId}.", isError: false);
        }
        catch (DeviceCommunicationException ex) when (ex.DeviceRefused)
        {
            // Something answered but refused these registers, so it's probably a different device type.
            // Staying "connected" with nothing refreshing would look live when it isn't.
            _connection.Disconnect();
            MarkDisconnected();
            ShowStatus($"{Host}:{port} answered, but it doesn't look like a {SelectedPlugin!.DisplayName}. {ex.Message}", isError: true);
        }
        catch (DeviceCommunicationException ex)
        {
            OnCommunicationFailed(ex);
        }
    }

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private void Disconnect()
    {
        _connection.Disconnect();
        MarkDisconnected();
        ShowStatus("Disconnected.", isError: false);
    }

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private async Task SaveSetupAsync()
    {
        IDevicePlugin plugin = SelectedPlugin!;
        string? path = _dialogs.PickSetupFileToSave($"{plugin.DeviceTypeId}-setup.json");
        if (path is null)
        {
            return;
        }

        try
        {
            DeviceSetup setup = await _setups.CaptureAsync(plugin);
            SetupFile.Save(path, setup);
            ShowStatus($"Saved {setup.Values.Count} settings to {Path.GetFileName(path)}.", isError: false);
        }
        catch (DeviceCommunicationException ex)
        {
            OnCommunicationFailed(ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"Couldn't save the setup: {ex.Message}", isError: true);
        }
    }

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private async Task LoadSetupAsync()
    {
        IDevicePlugin plugin = SelectedPlugin!;
        string? path = _dialogs.PickSetupFileToOpen();
        if (path is null)
        {
            return;
        }

        try
        {
            DeviceSetup setup = SetupFile.Load(path);
            SetupService.CheckFits(plugin, setup);
            if (RefusedAsUnsafe(plugin))
            {
                return;
            }

            IReadOnlyList<SetupChange> changes = await _setups.FindChangesAsync(plugin, setup);
            if (changes.Count == 0)
            {
                ShowStatus("The device already matches this setup, so nothing was changed.", isError: false);
                return;
            }

            string list = string.Join("\n", changes.Select(DescribeChange));
            if (!_dialogs.Confirm("Apply this setup?", $"These settings will be written to the device:\n\n{list}"))
            {
                ShowStatus("Setup not applied.", isError: false);
                return;
            }

            // The drive could have been started while the question was on screen, so check again.
            if (RefusedAsUnsafe(plugin))
            {
                return;
            }

            await _setups.ApplyAsync(changes);
            await RefreshValuesAsync(includeSettings: true);
            ShowStatus($"Applied {changes.Count} setting(s) from {Path.GetFileName(path)}.", isError: false);
        }
        catch (SetupFileException ex)
        {
            ShowStatus(ex.Message, isError: true);
        }
        catch (SetupRejectedException ex)
        {
            ShowStatus($"Setup refused, and nothing was changed. {ex.Message}", isError: true);
        }
        catch (SetupApplyException ex)
        {
            if (ex.InnerException is DeviceCommunicationException communicationError)
            {
                OnCommunicationFailed(communicationError);
            }

            ShowStatus(ex.Message, isError: true);
        }
        catch (DeviceCommunicationException ex)
        {
            OnCommunicationFailed(ex);
        }
    }

    private bool RefusedAsUnsafe(IDevicePlugin plugin)
    {
        string? reason = plugin.WhyNotSafeToApplySetup(_latestValues);
        if (reason is null)
        {
            return false;
        }

        ShowStatus($"Setup not applied. {reason}", isError: true);
        return true;
    }

    private static string DescribeChange(SetupChange change) =>
        $"{change.Parameter.Name}: {ValueText.Format(change.CurrentValue)} to {ValueText.Format(change.NewValue)} {change.Parameter.Unit}".TrimEnd();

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
            _ticksSinceSettingsRefresh++;
            bool includeSettings = _ticksSinceSettingsRefresh >= SettingsRefreshEveryTicks;
            if (includeSettings)
            {
                _ticksSinceSettingsRefresh = 0;
            }

            await RefreshValuesAsync(includeSettings);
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

    private async Task RefreshValuesAsync(bool includeSettings)
    {
        double nowSec = _clock.Elapsed.TotalSeconds;
        foreach (LiveValueRow row in LiveValues)
        {
            double value = await _parameters.ReadAsync(row.Definition);
            row.ValueText = ValueText.Format(row.Definition, value);
            _latestValues[row.Definition.Id] = value;
            _history.Add(nowSec, row.Definition.Id, value);
        }

        // Settings refresh too, because the device can change them itself: a fault clears Enable.
        if (includeSettings)
        {
            foreach (SettingRow row in Settings)
            {
                double value = await _parameters.ReadAsync(row.Definition);
                row.ShowValue(value);
                _latestValues[row.Definition.Id] = value;
            }
        }

        _session?.Publish(new DeviceSnapshot(true, new Dictionary<string, double>(_latestValues)));
        GraphDataChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnCommunicationFailed(DeviceCommunicationException error)
    {
        // A refusal keeps the connection. A lost connection must be shown as lost, not left looking live.
        if (!_connection.IsConnected)
        {
            MarkDisconnected();
        }

        ShowStatus(error.Message, isError: true);
    }

    private void MarkDisconnected()
    {
        _refreshTimer.Stop();
        IsConnected = false;
        _latestValues.Clear();
        _history.Clear();

        foreach (LiveValueRow row in LiveValues)
        {
            row.ValueText = "-";
        }

        foreach (SettingRow row in Settings)
        {
            row.CurrentText = "-";
        }

        _session?.Publish(new DeviceSnapshot(false, new Dictionary<string, double>()));
        GraphDataChanged?.Invoke(this, EventArgs.Empty);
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
