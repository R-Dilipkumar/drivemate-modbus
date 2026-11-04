using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using DriveMate.App.ViewModels;
using DriveMate.Contracts;
using DriveMate.Core;
using DriveMate.Data;
using DriveMate.Simulator;

namespace DriveMate.Tests;

/// <summary>Runs the main window's logic with no window, against the real plugin and simulator.</summary>
public sealed class MainViewModelTests
{
    private const int TestTimeoutMs = 30_000;

    private sealed class FakeDialogs : IUserDialogs
    {
        public string? SavePath { get; set; }
        public string? OpenPath { get; set; }
        public bool ConfirmAnswer { get; set; } = true;
        public string? ConfirmMessage { get; private set; }
        public Action? WhileQuestionIsOpen { get; set; }

        public string? PickSetupFileToSave(string suggestedName) => SavePath;

        public string? PickSetupFileToOpen() => OpenPath;

        public bool Confirm(string title, string message)
        {
            ConfirmMessage = message;
            WhileQuestionIsOpen?.Invoke();
            return ConfirmAnswer;
        }
    }

    /// <summary>The app's logic expects a running UI thread, with timers and await working as they do in the app.</summary>
    private static void RunOnUiThread(Func<Task> test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    dispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        if (!thread.Join(TestTimeoutMs))
        {
            throw new TimeoutException($"The UI test didn't finish within {TestTimeoutMs} ms.");
        }

        failure?.Throw();
    }

    /// <summary>Waits while letting the timer and other UI work carry on, as a real pop-up window does.</summary>
    private static void PumpUiFor(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        DateTime giveUpAt = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > giveUpAt)
            {
                throw new TimeoutException($"Gave up waiting until {description}.");
            }

            await Task.Delay(20);
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("drivemate-vm-").FullName;

        public SimulatedServo Servo { get; } = new();
        public FakeDialogs Dialogs { get; } = new();
        public SimulatorServer Server { get; private set; } = null!;
        public MainViewModel ViewModel { get; private set; } = null!;
        public SqliteHistoryStore History { get; private set; } = null!;

        public string SetupPath => Path.Combine(_folder, "setup.json");

        public async Task StartAsync()
        {
            History = new SqliteHistoryStore(Path.Combine(_folder, "history.db"));
            Server = new SimulatorServer(Servo, runClock: false);
            ViewModel = new MainViewModel(TestPlugins.All, Dialogs, History) { PortText = Server.Port.ToString() };
            await ViewModel.ConnectCommand.ExecuteAsync(null);
        }

        public SettingRow Setting(string id) => ViewModel.Settings.Single(r => r.Definition.Id == id);

        public LiveValueRow Live(string id) => ViewModel.LiveValues.Single(r => r.Definition.Id == id);

        public async Task WriteAsync(string id, string text)
        {
            SettingRow row = Setting(id);
            row.NewValueText = text;
            await row.WriteCommand.ExecuteAsync(null);
        }

        public async ValueTask DisposeAsync()
        {
            ViewModel.Dispose();
            await Server.DisposeAsync();
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static void RunWithFixture(Func<Fixture, Task> test) => RunOnUiThread(async () =>
    {
        await using var fixture = new Fixture();
        await fixture.StartAsync();
        await test(fixture);
    });

    [Fact]
    public void Connecting_fills_in_settings_and_live_values() => RunWithFixture(f =>
    {
        Assert.True(f.ViewModel.IsConnected);
        Assert.False(f.ViewModel.StatusIsError);
        Assert.Equal("3000", f.Setting("max_speed").CurrentText);
        Assert.Equal("Disabled", f.Live("status").ValueText);
        Assert.Equal("None", f.Live("active_fault").ValueText);
        return Task.CompletedTask;
    });

    [Fact]
    public void Plugin_supplies_its_screen_and_title() => RunWithFixture(f =>
    {
        Assert.Equal("Drive overview", f.ViewModel.PluginScreenTitle);
        Assert.NotNull(f.ViewModel.PluginScreen);
        return Task.CompletedTask;
    });

    [Fact]
    public void Codes_are_left_out_of_the_graph_choices() => RunWithFixture(f =>
    {
        Assert.Equal(
            ["actual_speed", "motor_current", "drive_temperature", "position"],
            f.ViewModel.GraphChoices.Select(p => p.Id));
        return Task.CompletedTask;
    });

    [Fact]
    public void Live_values_keep_updating_and_reach_the_graph() => RunWithFixture(async f =>
    {
        await f.WriteAsync("target_speed", "1000");
        await f.WriteAsync("enable", "1");
        f.Servo.Step(5);

        await WaitUntilAsync(() => f.Live("actual_speed").ValueText == "1000", "the live speed updates");

        Assert.Equal("Running", f.Live("status").ValueText);
        (double[] secondsAgo, double[] values) = f.ViewModel.GetGraphSeries();
        Assert.Equal(secondsAgo.Length, values.Length);
        Assert.Contains(1000.0, values);
    });

    [Fact]
    public void Good_and_bad_writes_show_the_right_messages() => RunWithFixture(async f =>
    {
        await f.WriteAsync("current_limit", "7.5");
        Assert.False(f.Setting("current_limit").MessageIsError);
        Assert.Equal("7.5", f.Setting("current_limit").CurrentText);

        await f.WriteAsync("current_limit", "99");
        Assert.True(f.Setting("current_limit").MessageIsError);
        Assert.Equal("7.5", f.Setting("current_limit").CurrentText);

        await f.WriteAsync("current_limit", "abc");
        Assert.True(f.Setting("current_limit").MessageIsError);
        Assert.Contains("abc", f.Setting("current_limit").Message);
    });

    [Fact]
    public void Old_confirmation_clears_when_the_device_changes_the_value_itself() => RunWithFixture(async f =>
    {
        await f.WriteAsync("enable", "1");
        Assert.Contains("confirmed", f.Setting("enable").Message);

        f.Servo.InjectFault(SimulatedServo.FaultOvercurrent);

        await WaitUntilAsync(() => f.Setting("enable").CurrentText == "0", "the fault clears Enable");
        Assert.Equal("", f.Setting("enable").Message);
        Assert.Equal("F004 Overcurrent", f.Live("active_fault").ValueText);
    });

    [Fact]
    public void Lost_connection_clears_values_and_stops_looking_live() => RunWithFixture(async f =>
    {
        await f.Server.DisposeAsync();

        await WaitUntilAsync(() => !f.ViewModel.IsConnected, "the app notices the lost connection");

        Assert.True(f.ViewModel.StatusIsError);
        Assert.Equal("-", f.Live("actual_speed").ValueText);
        Assert.Equal("-", f.Setting("max_speed").CurrentText);
        Assert.Empty(f.ViewModel.GetGraphSeries().Values);
        Assert.True(f.ViewModel.ConnectCommand.CanExecute(null));
        Assert.False(f.ViewModel.SaveSetupCommand.CanExecute(null));
    });

    [Fact]
    public void Saved_setup_is_restored_after_confirming() => RunWithFixture(async f =>
    {
        f.Dialogs.SavePath = f.SetupPath;
        await f.WriteAsync("current_limit", "7.5");
        await f.ViewModel.SaveSetupCommand.ExecuteAsync(null);
        Assert.False(f.ViewModel.StatusIsError);

        await f.WriteAsync("current_limit", "15");
        f.Dialogs.OpenPath = f.SetupPath;
        await f.ViewModel.LoadSetupCommand.ExecuteAsync(null);

        Assert.False(f.ViewModel.StatusIsError);
        Assert.Contains("Current limit: 15 to 7.5 A", f.Dialogs.ConfirmMessage);
        Assert.Equal("7.5", f.Setting("current_limit").CurrentText);
        Assert.Equal("Disabled", f.Live("status").ValueText);
    });

    [Fact]
    public void Answering_no_writes_nothing() => RunWithFixture(async f =>
    {
        f.Dialogs.SavePath = f.SetupPath;
        await f.ViewModel.SaveSetupCommand.ExecuteAsync(null);
        await f.WriteAsync("current_limit", "15");
        f.Dialogs.OpenPath = f.SetupPath;
        f.Dialogs.ConfirmAnswer = false;

        await f.ViewModel.LoadSetupCommand.ExecuteAsync(null);

        Assert.Equal("15", f.Setting("current_limit").CurrentText);
    });

    [Fact]
    public void Cancelling_the_file_dialogs_does_nothing() => RunWithFixture(async f =>
    {
        string before = f.ViewModel.StatusMessage;

        await f.ViewModel.SaveSetupCommand.ExecuteAsync(null);
        await f.ViewModel.LoadSetupCommand.ExecuteAsync(null);

        Assert.Equal(before, f.ViewModel.StatusMessage);
    });

    [Fact]
    public void Setup_is_refused_while_the_drive_runs_without_asking() => RunWithFixture(async f =>
    {
        f.Dialogs.SavePath = f.SetupPath;
        await f.ViewModel.SaveSetupCommand.ExecuteAsync(null);
        await f.WriteAsync("current_limit", "15");
        await f.WriteAsync("enable", "1");
        await WaitUntilAsync(() => f.Live("status").ValueText == "Running", "the drive is running");
        f.Dialogs.OpenPath = f.SetupPath;

        await f.ViewModel.LoadSetupCommand.ExecuteAsync(null);

        Assert.True(f.ViewModel.StatusIsError);
        Assert.Null(f.Dialogs.ConfirmMessage);
        Assert.Equal("15", f.Setting("current_limit").CurrentText);
    });

    [Fact]
    public void Drive_started_while_the_question_is_open_blocks_the_setup() => RunWithFixture(async f =>
    {
        f.Dialogs.SavePath = f.SetupPath;
        await f.ViewModel.SaveSetupCommand.ExecuteAsync(null);
        await f.WriteAsync("current_limit", "15");
        f.Dialogs.OpenPath = f.SetupPath;
        f.Dialogs.WhileQuestionIsOpen = () =>
        {
            f.Servo.TryWriteHolding(SimulatedServo.EnableAddress, [1]);
            PumpUiFor(400); // A real pop-up keeps the live refresh running, so the app sees the change.
        };

        await f.ViewModel.LoadSetupCommand.ExecuteAsync(null);

        Assert.NotNull(f.Dialogs.ConfirmMessage);
        Assert.True(f.ViewModel.StatusIsError);
        Assert.Equal("15", f.Setting("current_limit").CurrentText);
    });

    [Fact]
    public void Damaged_setup_file_shows_an_error_and_changes_nothing() => RunWithFixture(async f =>
    {
        File.WriteAllText(f.SetupPath, "{ not json");
        f.Dialogs.OpenPath = f.SetupPath;

        await f.ViewModel.LoadSetupCommand.ExecuteAsync(null);

        Assert.True(f.ViewModel.StatusIsError);
        Assert.Null(f.Dialogs.ConfirmMessage);
    });

    /// <summary>A device with no registers at all, which refuses everything it's asked for.</summary>
    private sealed class DeviceWithNoRegisters : ISimulatedDevice
    {
        public void Step(double elapsedSec)
        {
        }

        public RegisterError TryReadHolding(ushort start, ushort count, out ushort[] values)
        {
            values = [];
            return RegisterError.NoSuchRegister;
        }

        public RegisterError TryWriteHolding(ushort start, ushort[] values) => RegisterError.NoSuchRegister;

        public RegisterError TryReadInput(ushort start, ushort count, out ushort[] values)
        {
            values = [];
            return RegisterError.NoSuchRegister;
        }
    }

    [Fact]
    public void Connecting_to_the_wrong_device_type_says_so_and_disconnects() => RunOnUiThread(async () =>
    {
        await using var server = new SimulatorServer(new DeviceWithNoRegisters(), runClock: false);
        using var viewModel = new MainViewModel(TestPlugins.All, new FakeDialogs()) { PortText = server.Port.ToString() };

        await viewModel.ConnectCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsConnected);
        Assert.True(viewModel.StatusIsError);
        Assert.Contains("doesn't look like", viewModel.StatusMessage);
        Assert.True(viewModel.ConnectCommand.CanExecute(null));
        Assert.Equal("-", viewModel.LiveValues[0].ValueText);
    });

    /// <summary>A real store that can be made to fail on demand.</summary>
    private sealed class BreakableStore(IHistoryStore inner) : IHistoryStore
    {
        public bool Broken { get; set; }

        private T Run<T>(Func<T> work) => Broken ? throw new HistoryException("The database is broken on purpose.") : work();

        public long OpenFault(DeviceIdentity device, int faultCode, string faultLabel, DateTime raisedAtUtc) =>
            Run(() => inner.OpenFault(device, faultCode, faultLabel, raisedAtUtc));

        public void CloseFault(long faultId, DateTime clearedAtUtc) =>
            Run(() => { inner.CloseFault(faultId, clearedAtUtc); return 0; });

        public FaultRecord? GetOpenFault(string deviceType, string endpoint) => Run(() => inner.GetOpenFault(deviceType, endpoint));

        public IReadOnlyList<FaultRecord> GetFaults(string? deviceType, bool activeOnly, int limit) =>
            Run(() => inner.GetFaults(deviceType, activeOnly, limit));

        public IReadOnlyList<FaultSummary> GetFaultSummary(string? deviceType) => Run(() => inner.GetFaultSummary(deviceType));

        public long RecordSetup(DeviceIdentity device, SetupAction action, string fileName, DateTime occurredAtUtc, IReadOnlyList<SetupValue> values) =>
            Run(() => inner.RecordSetup(device, action, fileName, occurredAtUtc, values));

        public IReadOnlyList<SetupEvent> GetSetups(string? deviceType, int limit) => Run(() => inner.GetSetups(deviceType, limit));

        public SetupEventDetail? GetSetup(long eventId) => Run(() => inner.GetSetup(eventId));
    }

    [Fact]
    public void Fault_is_logged_when_it_happens_and_closed_when_it_clears() => RunWithFixture(async f =>
    {
        Assert.Empty(f.ViewModel.Faults);

        f.Servo.InjectFault(SimulatedServo.FaultOvercurrent);
        await WaitUntilAsync(() => f.ViewModel.Faults.Count == 1, "the fault reaches the log");

        Assert.Equal("F004 Overcurrent", f.ViewModel.Faults[0].Fault);
        Assert.Equal("Not cleared yet", f.ViewModel.Faults[0].Cleared);
        Assert.Equal(1, f.ViewModel.FaultSummary.Single().Times);

        await f.WriteAsync("fault_reset", "1");
        await WaitUntilAsync(() => f.ViewModel.Faults[0].Cleared != "Not cleared yet", "the log shows it cleared");

        Assert.Single(f.ViewModel.Faults);
        Assert.Null(f.History.GetOpenFault("sample.servo.sd100", $"127.0.0.1:{f.Server.Port}"));
    });

    [Fact]
    public void Saving_and_applying_a_setup_are_both_recorded_with_their_values() => RunWithFixture(async f =>
    {
        f.Dialogs.SavePath = f.SetupPath;
        await f.WriteAsync("current_limit", "7.5");
        await f.ViewModel.SaveSetupCommand.ExecuteAsync(null);

        SetupRow saved = f.ViewModel.SetupEvents.Single();
        Assert.Equal("Saved", saved.Action);
        Assert.Equal("setup.json", saved.File);
        Assert.Equal(4, saved.Settings);
        Assert.Equal("-", f.ViewModel.SelectedSetupValues.Single(v => v.Setting == "Current limit").OldValue);

        await f.WriteAsync("current_limit", "15");
        f.Dialogs.OpenPath = f.SetupPath;
        await f.ViewModel.LoadSetupCommand.ExecuteAsync(null);

        Assert.Equal(["Applied", "Saved"], f.ViewModel.SetupEvents.Select(e => e.Action));

        f.ViewModel.SelectedSetup = f.ViewModel.SetupEvents[0];
        SetupValueRow change = f.ViewModel.SelectedSetupValues.Single();
        Assert.Equal("Current limit", change.Setting);
        Assert.Equal("15", change.OldValue);
        Assert.Equal("7.5", change.NewValue);
        Assert.Equal("A", change.Unit);
    });

    [Fact]
    public void Answering_no_adds_nothing_to_the_history() => RunWithFixture(async f =>
    {
        f.Dialogs.SavePath = f.SetupPath;
        await f.ViewModel.SaveSetupCommand.ExecuteAsync(null);
        await f.WriteAsync("current_limit", "15");
        f.Dialogs.OpenPath = f.SetupPath;
        f.Dialogs.ConfirmAnswer = false;

        await f.ViewModel.LoadSetupCommand.ExecuteAsync(null);

        Assert.Equal("Saved", f.ViewModel.SetupEvents.Single().Action);
    });

    [Fact]
    public void Failed_setup_is_recorded_as_only_partly_applied() => RunWithFixture(async f =>
    {
        f.Dialogs.SavePath = f.SetupPath;
        await f.ViewModel.SaveSetupCommand.ExecuteAsync(null);
        await f.WriteAsync("current_limit", "15");
        f.Dialogs.OpenPath = f.SetupPath;

        // The device disappears just as the person says yes.
        f.Dialogs.WhileQuestionIsOpen = () => Task.Run(async () => await f.Server.DisposeAsync()).Wait();

        await f.ViewModel.LoadSetupCommand.ExecuteAsync(null);

        Assert.True(f.ViewModel.StatusIsError);
        Assert.Contains("partly applied", f.ViewModel.StatusMessage);
        Assert.Equal("Partly applied", f.ViewModel.SetupEvents[0].Action);
        Assert.Equal(0, f.ViewModel.SetupEvents[0].Settings);
    });

    [Fact]
    public void History_is_still_there_after_the_app_restarts() => RunWithFixture(async f =>
    {
        f.Dialogs.SavePath = f.SetupPath;
        await f.ViewModel.SaveSetupCommand.ExecuteAsync(null);
        f.Servo.InjectFault(SimulatedServo.FaultOverheating);
        await WaitUntilAsync(() => f.ViewModel.Faults.Count == 1, "the fault reaches the log");

        using var afterRestart = new MainViewModel(TestPlugins.All, new FakeDialogs(), f.History);

        Assert.Equal("F002 Overheating", afterRestart.Faults.Single().Fault);
        Assert.Equal("Saved", afterRestart.SetupEvents.Single().Action);
    });

    [Fact]
    public void Database_failure_is_shown_and_the_device_keeps_working() => RunOnUiThread(async () =>
    {
        string folder = Directory.CreateTempSubdirectory("drivemate-vm-broken-").FullName;
        var servo = new SimulatedServo();
        var store = new BreakableStore(new SqliteHistoryStore(Path.Combine(folder, "history.db")));
        try
        {
            await using var server = new SimulatorServer(servo, runClock: false);
            using var viewModel = new MainViewModel(TestPlugins.All, new FakeDialogs(), store) { PortText = server.Port.ToString() };
            await viewModel.ConnectCommand.ExecuteAsync(null);
            LiveValueRow fault = viewModel.LiveValues.Single(r => r.Definition.Id == "active_fault");

            store.Broken = true;
            servo.InjectFault(SimulatedServo.FaultOvercurrent);
            await WaitUntilAsync(() => fault.ValueText == "F004 Overcurrent", "the fault reaches the screen");
            await WaitUntilAsync(() => viewModel.StatusIsError, "the failure is shown");

            Assert.Contains("Fault logging has stopped", viewModel.StatusMessage);
            Assert.True(viewModel.IsConnected);

            // Reads carry on normally, and a device change still gets through.
            SettingRow reset = viewModel.Settings.Single(r => r.Definition.Id == "fault_reset");
            reset.NewValueText = "1";
            await reset.WriteCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => fault.ValueText == "None", "the reset reaches the screen");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void App_works_with_no_database_at_all() => RunOnUiThread(async () =>
    {
        string folder = Directory.CreateTempSubdirectory("drivemate-vm-none-").FullName;
        try
        {
            await using var server = new SimulatorServer(new SimulatedServo(), runClock: false);
            var dialogs = new FakeDialogs { SavePath = Path.Combine(folder, "setup.json") };
            using var viewModel = new MainViewModel(TestPlugins.All, dialogs, history: null, historyProblem: "It is damaged.")
            {
                PortText = server.Port.ToString(),
            };

            Assert.True(viewModel.StatusIsError);
            Assert.Contains("It is damaged.", viewModel.StatusMessage);
            Assert.False(viewModel.StartApiCommand.CanExecute(null));

            await viewModel.ConnectCommand.ExecuteAsync(null);
            await viewModel.SaveSetupCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConnected);
            Assert.True(File.Exists(dialogs.SavePath));
            Assert.Empty(viewModel.SetupEvents);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public void Local_api_is_off_until_asked_then_serves_the_history_and_stops() => RunWithFixture(async f =>
    {
        Assert.False(f.ViewModel.IsApiRunning);
        Assert.False(f.ViewModel.StopApiCommand.CanExecute(null));

        int port = FreePort();
        f.ViewModel.ApiPortText = port.ToString();
        f.Servo.InjectFault(SimulatedServo.FaultOvercurrent);
        await WaitUntilAsync(() => f.ViewModel.Faults.Count == 1, "the fault reaches the log");

        await f.ViewModel.StartApiCommand.ExecuteAsync(null);
        Assert.True(f.ViewModel.IsApiRunning);
        Assert.Contains($"127.0.0.1:{port}/api", f.ViewModel.ApiStatusText);

        using var http = new HttpClient();
        string json = await http.GetStringAsync($"http://127.0.0.1:{port}/api/faults", TestContext.Current.CancellationToken);
        Assert.Contains("F004 Overcurrent", json);

        await f.ViewModel.StopApiCommand.ExecuteAsync(null);
        Assert.False(f.ViewModel.IsApiRunning);
        await Assert.ThrowsAsync<HttpRequestException>(
            () => http.GetStringAsync($"http://127.0.0.1:{port}/api/faults", TestContext.Current.CancellationToken));
    });

    [Fact]
    public void Local_api_reports_a_busy_or_bad_port() => RunWithFixture(async f =>
    {
        var busy = new TcpListener(IPAddress.Loopback, 0);
        busy.Start();
        try
        {
            int port = ((IPEndPoint)busy.LocalEndpoint).Port;
            f.ViewModel.ApiPortText = port.ToString();
            await f.ViewModel.StartApiCommand.ExecuteAsync(null);
            Assert.False(f.ViewModel.IsApiRunning);
            Assert.Contains(port.ToString(), f.ViewModel.ApiStatusText);

            f.ViewModel.ApiPortText = "80";
            await f.ViewModel.StartApiCommand.ExecuteAsync(null);
            Assert.False(f.ViewModel.IsApiRunning);
            Assert.Contains("1024", f.ViewModel.ApiStatusText);
        }
        finally
        {
            busy.Stop();
        }
    });

    [Fact]
    public void Closing_the_app_with_the_api_running_does_not_hang() => RunOnUiThread(async () =>
    {
        string folder = Directory.CreateTempSubdirectory("drivemate-vm-close-").FullName;
        try
        {
            var viewModel = new MainViewModel(TestPlugins.All, new FakeDialogs(), new SqliteHistoryStore(Path.Combine(folder, "history.db")))
            {
                ApiPortText = FreePort().ToString(),
            };
            await viewModel.StartApiCommand.ExecuteAsync(null);
            Assert.True(viewModel.IsApiRunning);

            viewModel.Dispose();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void Picking_the_other_plugin_rebuilds_everything_from_its_data() => RunOnUiThread(async () =>
    {
        var io = new SimulatedRemoteIo();
        await using var server = new SimulatorServer(io, runClock: false);
        using var viewModel = new MainViewModel(TestPlugins.All, new FakeDialogs()) { PortText = server.Port.ToString() };

        viewModel.SelectedPlugin = TestPlugins.RemoteIo;

        Assert.Equal("I/O panel", viewModel.PluginScreenTitle);
        Assert.NotNull(viewModel.PluginScreen);
        Assert.Equal(["analog_1", "analog_2"], viewModel.GraphChoices.Select(p => p.Id));
        Assert.Contains(viewModel.Settings, r => r.Definition.Id == "watchdog_time");

        await viewModel.ConnectCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsConnected);
        Assert.Equal("OK", viewModel.LiveValues.Single(r => r.Definition.Id == "status").ValueText);
        Assert.Equal("Off", viewModel.LiveValues.Single(r => r.Definition.Id == "input_3").ValueText);

        io.FlipInput3();
        await WaitUntilAsync(
            () => viewModel.LiveValues.Single(r => r.Definition.Id == "input_3").ValueText == "On",
            "the input change reaches the screen");
    });

    [Fact]
    public void Connecting_the_servo_plugin_to_the_io_module_is_reported() => RunOnUiThread(async () =>
    {
        await using var server = new SimulatorServer(new SimulatedRemoteIo(), runClock: false);
        using var viewModel = new MainViewModel(TestPlugins.All, new FakeDialogs()) { PortText = server.Port.ToString() };
        viewModel.SelectedPlugin = TestPlugins.Servo;

        await viewModel.ConnectCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsConnected);
        Assert.Contains("doesn't look like", viewModel.StatusMessage);
    });

    [Fact]
    public void Bad_port_and_unit_id_are_refused_before_connecting() => RunOnUiThread(async () =>
    {
        using var viewModel = new MainViewModel(TestPlugins.All, new FakeDialogs());

        viewModel.PortText = "abc";
        await viewModel.ConnectCommand.ExecuteAsync(null);
        Assert.True(viewModel.StatusIsError);
        Assert.Contains("Port", viewModel.StatusMessage);

        viewModel.PortText = "1502";
        viewModel.UnitIdText = "300";
        await viewModel.ConnectCommand.ExecuteAsync(null);
        Assert.True(viewModel.StatusIsError);
        Assert.Contains("Unit ID", viewModel.StatusMessage);
        Assert.False(viewModel.IsConnected);
    });

    [Fact]
    public void Plugin_load_failures_are_shown_and_connecting_is_blocked() => RunOnUiThread(() =>
    {
        var result = new PluginLoadResult([], [new PluginLoadFailure(@"plugins\Broken", "It is broken.")]);

        using var viewModel = new MainViewModel(result, new FakeDialogs());

        Assert.True(viewModel.StatusIsError);
        Assert.Contains("It is broken.", viewModel.StatusMessage);
        Assert.False(viewModel.ConnectCommand.CanExecute(null));
        return Task.CompletedTask;
    });

    [Fact]
    public void Having_no_plugins_is_reported() => RunOnUiThread(() =>
    {
        using var viewModel = new MainViewModel(new PluginLoadResult([], []), new FakeDialogs());

        Assert.True(viewModel.StatusIsError);
        Assert.Contains("No device plugins", viewModel.StatusMessage);
        return Task.CompletedTask;
    });
}
