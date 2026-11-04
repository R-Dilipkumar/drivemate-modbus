using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriveMate.Api;
using DriveMate.Assistant;
using DriveMate.Connection;
using DriveMate.Contracts;
using DriveMate.Core;
using DriveMate.Data;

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
    private const int MinApiPort = 1024;
    private const int HistoryRowsShown = 200;
    private const int ApiStopTimeoutMs = 3000;

    private readonly ModbusTcpConnection _connection = new();
    private readonly ParameterService _parameters;
    private readonly SetupService _setups;
    private readonly IUserDialogs _dialogs;
    private readonly IHistoryStore? _history;
    private readonly DispatcherTimer _refreshTimer;
    private readonly ValueHistory _valueHistory = new(GraphWindowSec);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<string, double> _latestValues = [];

    private DeviceSession? _session;
    private FaultTracker? _faultTracker;
    private LocalApiServer? _apiServer;
    private string _endpoint = "";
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

    [ObservableProperty]
    private SetupRow? _selectedSetup;

    [ObservableProperty]
    private string _apiPortText = "5780";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartApiCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopApiCommand))]
    private bool _isApiRunning;

    [ObservableProperty]
    private string _apiStatusText = "Off. Lets scripts on this PC read this history. It can't change anything.";

    /// <param name="history">Null if the history database couldn't open. The app still works without it.</param>
    /// <param name="historyProblem">Why the database couldn't open, to show the person using the app.</param>
    /// <param name="modelSource">Where the helper finds its AI model. Null means it only shows parts of the manual.</param>
    public MainViewModel(
        PluginLoadResult plugins,
        IUserDialogs dialogs,
        IHistoryStore? history = null,
        string? historyProblem = null,
        IAnswerModelSource? modelSource = null)
    {
        _dialogs = dialogs;
        _history = history;
        Helper = new HelperViewModel(modelSource ?? new NoModelSource());
        _parameters = new ParameterService(_connection);
        _setups = new SetupService(_parameters);

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RefreshIntervalMs) };
        _refreshTimer.Tick += OnRefreshTimerTick;

        Plugins = new ObservableCollection<IDevicePlugin>(plugins.Plugins);
        SelectedPlugin = Plugins.FirstOrDefault();
        ShowPluginLoadResult(plugins);

        if (historyProblem is not null)
        {
            ShowStatus($"History won't be saved. {historyProblem}", isError: true);
        }

        RefreshHistory();
    }

    /// <summary>Raised after new values arrive, so the window can redraw its graph.</summary>
    public event EventHandler? GraphDataChanged;

    public HelperViewModel Helper { get; }

    public ObservableCollection<IDevicePlugin> Plugins { get; }

    public ObservableCollection<SettingRow> Settings { get; } = [];

    public ObservableCollection<LiveValueRow> LiveValues { get; } = [];

    public ObservableCollection<ParameterDefinition> GraphChoices { get; } = [];

    public ObservableCollection<FaultRow> Faults { get; } = [];

    public ObservableCollection<FaultSummaryRow> FaultSummary { get; } = [];

    public ObservableCollection<SetupRow> SetupEvents { get; } = [];

    public ObservableCollection<SetupValueRow> SelectedSetupValues { get; } = [];

    public bool IsDisconnected => !IsConnected;

    public string GraphAxisLabel => SelectedGraphValue is { } value
        ? $"{value.Name} ({value.Unit})".Replace(" ()", "")
        : "";

    public (double[] SecondsAgo, double[] Values) GetGraphSeries() =>
        SelectedGraphValue is { } value ? _valueHistory.Get(value.Id, _clock.Elapsed.TotalSeconds) : ([], []);

    /// <summary>Called by the generated SelectedPlugin property whenever a different device type is picked.</summary>
    partial void OnSelectedPluginChanged(IDevicePlugin? value)
    {
        Settings.Clear();
        LiveValues.Clear();
        GraphChoices.Clear();
        PluginScreen = null;
        _session = null;
        _valueHistory.Clear();
        _latestValues.Clear();
        Helper.UseManualOf(value);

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

    partial void OnSelectedSetupChanged(SetupRow? value) => ShowSelectedSetupValues(value);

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
            _endpoint = $"{Host}:{port}";
            await RefreshValuesAsync(includeSettings: true);
            _refreshTimer.Start();
            ShowStatus($"Connected to {Host}:{port}, unit {unitId}.", isError: false);
            StartFaultTracking();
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

            List<SetupValue> values = plugin.Settings
                .Where(p => p.IsSavedInSetup)
                .Select(p => new SetupValue(p.Id, p.Name, null, setup.Values[p.Id], p.Unit))
                .ToList();
            RecordSetupEvent(SetupAction.Saved, path, values);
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
            RecordSetupEvent(SetupAction.Applied, path, changes.Select(ToSetupValue).ToList());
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
            RecordSetupEvent(SetupAction.PartlyApplied, path, ex.AppliedChanges.Select(ToSetupValue).ToList());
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

    private static SetupValue ToSetupValue(SetupChange change) =>
        new(change.Parameter.Id, change.Parameter.Name, change.CurrentValue, change.NewValue, change.Parameter.Unit);

    private void RecordSetupEvent(SetupAction action, string path, IReadOnlyList<SetupValue> values)
    {
        if (_history is null)
        {
            return;
        }

        IDevicePlugin plugin = SelectedPlugin!;
        try
        {
            _history.RecordSetup(
                new DeviceIdentity(plugin.DeviceTypeId, plugin.DisplayName, _endpoint),
                action,
                Path.GetFileName(path),
                DateTime.UtcNow,
                values);
            RefreshHistory();
        }
        catch (HistoryException ex)
        {
            // The device change itself did happen, so say both things.
            ShowStatus($"{StatusMessage} But it couldn't be added to the history. {ex.Message}", isError: true);
        }
    }

    private void StartFaultTracking()
    {
        if (_history is null)
        {
            return;
        }

        try
        {
            _faultTracker = new FaultTracker(_history, SelectedPlugin!, _endpoint);
        }
        catch (HistoryException ex)
        {
            ShowStatus($"Connected, but faults won't be logged. {ex.Message}", isError: true);
            return;
        }

        ObserveFaults();
    }

    private void ObserveFaults()
    {
        if (_faultTracker is null)
        {
            return;
        }

        try
        {
            if (_faultTracker.Observe(_latestValues, DateTime.UtcNow))
            {
                RefreshHistory();
            }
        }
        catch (HistoryException ex)
        {
            // Say so once and stop logging. The device itself keeps working normally.
            _faultTracker = null;
            ShowStatus($"Fault logging has stopped. {ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    private void RefreshHistory()
    {
        if (_history is null)
        {
            return;
        }

        try
        {
            long? selectedId = SelectedSetup?.Id;

            IReadOnlyList<FaultRecord> faults = _history.GetFaults(null, activeOnly: false, HistoryRowsShown);
            IReadOnlyList<FaultSummary> summary = _history.GetFaultSummary(null);
            IReadOnlyList<SetupEvent> setups = _history.GetSetups(null, HistoryRowsShown);

            Replace(Faults, faults.Select(HistoryText.ToRow));
            Replace(FaultSummary, summary.Select(HistoryText.ToRow));
            Replace(SetupEvents, setups.Select(HistoryText.ToRow));

            SelectedSetup = SetupEvents.FirstOrDefault(s => s.Id == selectedId) ?? SetupEvents.FirstOrDefault();
        }
        catch (HistoryException ex)
        {
            ShowStatus($"Couldn't read the history. {ex.Message}", isError: true);
        }
    }

    private void ShowSelectedSetupValues(SetupRow? setup)
    {
        SelectedSetupValues.Clear();
        if (setup is null || _history is null)
        {
            return;
        }

        try
        {
            foreach (SetupValue value in _history.GetSetup(setup.Id)?.Values ?? [])
            {
                SelectedSetupValues.Add(HistoryText.ToRow(value));
            }
        }
        catch (HistoryException ex)
        {
            ShowStatus($"Couldn't read that setup event. {ex.Message}", isError: true);
        }
    }

    private static void Replace<T>(ObservableCollection<T> rows, IEnumerable<T> newRows)
    {
        rows.Clear();
        foreach (T row in newRows)
        {
            rows.Add(row);
        }
    }

    private bool CanStartApi() => !IsApiRunning && _history is not null;

    [RelayCommand(CanExecute = nameof(CanStartApi))]
    private async Task StartApiAsync()
    {
        if (!int.TryParse(ApiPortText, out int port) || port is < MinApiPort or > MaxTcpPort)
        {
            ApiStatusText = $"Port must be a whole number from {MinApiPort} to {MaxTcpPort}.";
            return;
        }

        try
        {
            _apiServer = await LocalApiServer.StartAsync(_history!, port);
            IsApiRunning = true;
            ApiStatusText = $"Running on this PC only: {_apiServer.Address}/api";
        }
        catch (IOException ex)
        {
            ApiStatusText = $"Couldn't start on port {port}. It may be in use. {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(IsApiRunning))]
    private async Task StopApiAsync()
    {
        if (_apiServer is not null)
        {
            await _apiServer.DisposeAsync();
            _apiServer = null;
        }

        IsApiRunning = false;
        ApiStatusText = "Off.";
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
            _valueHistory.Add(nowSec, row.Definition.Id, value);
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
        ObserveFaults();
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
        _valueHistory.Clear();

        // A fault that was open stays open in the log. Nobody can see whether it has cleared.
        _faultTracker = null;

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

    private sealed class NoModelSource : IAnswerModelSource
    {
        public string Description => "No AI model is set up, so this shows parts of the manual only.";

        public Task<IAnswerModel?> GetModelAsync(CancellationToken cancellationToken) => Task.FromResult<IAnswerModel?>(null);
    }

    public void Dispose()
    {
        _refreshTimer.Stop();
        _connection.Dispose();
        Helper.Dispose();

        if (_apiServer is not null)
        {
            // Run elsewhere so this can't deadlock with the UI thread while it waits.
            LocalApiServer server = _apiServer;
            _apiServer = null;
            Task.Run(async () => await server.DisposeAsync()).Wait(ApiStopTimeoutMs);
        }
    }
}
