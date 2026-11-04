using System.Net;
using System.Net.Sockets;
using DriveMate.Connection;
using DriveMate.Contracts;
using DriveMate.Core;
using DriveMate.Simulator;

namespace DriveMate.Tests;

/// <summary>These run the real connection code and the real plugin against the simulator over a real TCP socket.</summary>
public sealed class EndToEndTests : IAsyncLifetime
{
    private const string LocalHost = "127.0.0.1";
    private const byte UnitId = 1;

    private readonly SimulatedServo _servo = new();
    private readonly ModbusTcpConnection _connection = new(timeoutMs: 1000);
    private SimulatorServer _server = null!;
    private ParameterService _parameters = null!;

    public async ValueTask InitializeAsync()
    {
        _server = new SimulatorServer(_servo, runClock: false);
        await _connection.ConnectAsync(LocalHost, _server.Port, UnitId);
        _parameters = new ParameterService(_connection);
    }

    public async ValueTask DisposeAsync()
    {
        _connection.Dispose();
        await _server.DisposeAsync();
    }

    private static ParameterDefinition Setting(string id) => TestPlugins.ServoSetting(id);

    private static ParameterDefinition Live(string id) => TestPlugins.ServoLiveValue(id);

    private void RunMotor(int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            _servo.Step(0.02);
        }
    }

    [Fact]
    public async Task Every_listed_setting_and_live_value_can_be_read()
    {
        foreach (ParameterDefinition parameter in TestPlugins.Servo.Settings.Concat(TestPlugins.Servo.LiveValues))
        {
            await _parameters.ReadAsync(parameter);
        }

        Assert.Equal(3000, await _parameters.ReadAsync(Setting("max_speed")));
        Assert.Equal(10, await _parameters.ReadAsync(Setting("current_limit")));
        Assert.Equal(25, await _parameters.ReadAsync(Live("drive_temperature")));
    }

    [Fact]
    public async Task Setting_with_a_decimal_is_written_and_read_back()
    {
        Assert.Equal(7.5, await _parameters.WriteAsync(Setting("current_limit"), 7.5));
    }

    [Fact]
    public async Task Negative_setting_is_written_and_read_back()
    {
        Assert.Equal(-1200, await _parameters.WriteAsync(Setting("target_speed"), -1200));
    }

    [Fact]
    public async Task Written_settings_really_drive_the_motor()
    {
        await _parameters.WriteAsync(Setting("target_speed"), 1000);
        await _parameters.WriteAsync(Setting("enable"), 1);

        RunMotor(100);

        Assert.Equal(1000, await _parameters.ReadAsync(Live("actual_speed")));
        Assert.Equal(1, await _parameters.ReadAsync(Live("status")));
        Assert.True(await _parameters.ReadAsync(Live("position")) > 0);
    }

    [Fact]
    public async Task Fault_can_be_seen_and_reset_over_the_network()
    {
        _servo.InjectFault(SimulatedServo.FaultOvercurrent);
        Assert.Equal(4, await _parameters.ReadAsync(Live("active_fault")));

        await _parameters.WriteAsync(Setting("fault_reset"), 1);

        Assert.Equal(0, await _parameters.ReadAsync(Live("active_fault")));
    }

    [Fact]
    public async Task Value_32_bits_wide_arrives_intact_over_the_network()
    {
        await _parameters.WriteAsync(Setting("target_speed"), 3000);
        await _parameters.WriteAsync(Setting("enable"), 1);

        RunMotor(500); // 10 s at up to 3000 rpm passes 65535 counts, so it needs both registers.

        Assert.InRange(await _parameters.ReadAsync(Live("position")), 4_000_000, 5_100_000);
    }

    [Fact]
    public async Task Device_refusal_for_a_bad_value_is_reported()
    {
        // This skips the app's own checks, to prove a refusal from the device is shown too.
        var error = await Assert.ThrowsAsync<DeviceCommunicationException>(
            () => _connection.WriteRegistersAsync(SimulatedServo.AccelTimeAddress, [1]));

        Assert.True(error.DeviceRefused);
        Assert.Equal((byte)3, error.ModbusExceptionCode);
        Assert.True(_connection.IsConnected); // A refusal is not a lost connection.
    }

    [Fact]
    public async Task Device_refusal_for_a_missing_register_is_reported()
    {
        var error = await Assert.ThrowsAsync<DeviceCommunicationException>(
            () => _connection.ReadRegistersAsync(RegisterArea.Holding, 999, 1));

        Assert.Equal((byte)2, error.ModbusExceptionCode);
    }

    [Fact]
    public async Task Setup_saved_from_the_device_restores_it_without_starting_the_motor()
    {
        var setups = new SetupService(_parameters);
        IDevicePlugin plugin = TestPlugins.Servo;

        await _parameters.WriteAsync(Setting("current_limit"), 7.5);
        await _parameters.WriteAsync(Setting("accel_time"), 800);
        string path = Path.Combine(Path.GetTempPath(), $"drivemate-test-{Guid.NewGuid():N}.json");
        try
        {
            SetupFile.Save(path, await setups.CaptureAsync(plugin));

            // Change everything afterward, and arm the drive's control values.
            await _parameters.WriteAsync(Setting("current_limit"), 15);
            await _parameters.WriteAsync(Setting("accel_time"), 2000);
            await _parameters.WriteAsync(Setting("target_speed"), 1000);

            DeviceSetup loaded = SetupFile.Load(path);
            SetupService.CheckFits(plugin, loaded);
            IReadOnlyList<SetupChange> changes = await setups.FindChangesAsync(plugin, loaded);
            await setups.ApplyAsync(changes);

            Assert.Equal(2, changes.Count);
            Assert.Equal(7.5, await _parameters.ReadAsync(Setting("current_limit")));
            Assert.Equal(800, await _parameters.ReadAsync(Setting("accel_time")));

            // Control values aren't part of a setup, so they weren't touched, and the motor stays stopped.
            Assert.False(loaded.Values.ContainsKey("enable"));
            Assert.False(loaded.Values.ContainsKey("target_speed"));
            Assert.Equal(1000, await _parameters.ReadAsync(Setting("target_speed")));
            Assert.Equal(0, await _parameters.ReadAsync(Setting("enable")));
            RunMotor(50);
            Assert.Equal(0, await _parameters.ReadAsync(Live("actual_speed")));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Many_requests_at_once_each_get_their_own_answer()
    {
        await _parameters.WriteAsync(Setting("max_speed"), 2500);
        await _parameters.WriteAsync(Setting("accel_time"), 800);

        // This is why requests wait their turn: mixed-up replies would swap these values.
        List<Task<double>> speeds = Enumerable.Range(0, 25).Select(_ => _parameters.ReadAsync(Setting("max_speed"))).ToList();
        List<Task<double>> times = Enumerable.Range(0, 25).Select(_ => _parameters.ReadAsync(Setting("accel_time"))).ToList();
        await Task.WhenAll(speeds.Concat(times));

        Assert.All(speeds, s => Assert.Equal(2500, s.Result));
        Assert.All(times, t => Assert.Equal(800, t.Result));
    }

    [Fact]
    public async Task Wrong_unit_id_fails_clearly_instead_of_hanging()
    {
        using var connection = new ModbusTcpConnection(timeoutMs: 500);
        await connection.ConnectAsync(LocalHost, _server.Port, unitId: 5, TestContext.Current.CancellationToken);

        Task<ushort[]> read = connection.ReadRegistersAsync(RegisterArea.Input, 0, 1);
        Task finished = await Task.WhenAny(read, Task.Delay(5000, TestContext.Current.CancellationToken));

        Assert.Same(read, finished);
        await Assert.ThrowsAsync<DeviceCommunicationException>(() => read);
    }

    [Fact]
    public async Task Stopped_device_is_reported_and_the_connection_closes()
    {
        await _server.DisposeAsync();
        _server = new SimulatorServer(_servo, runClock: false); // Keeps cleanup simple.

        await Assert.ThrowsAsync<DeviceCommunicationException>(
            () => _connection.ReadRegistersAsync(RegisterArea.Input, 0, 1));

        Assert.False(_connection.IsConnected);
    }

    [Fact]
    public async Task Connecting_to_nothing_gives_a_clear_error()
    {
        int unusedPort = FreePort();
        using var connection = new ModbusTcpConnection(timeoutMs: 1000);

        var error = await Assert.ThrowsAsync<DeviceCommunicationException>(
            () => connection.ConnectAsync(LocalHost, unusedPort, UnitId, TestContext.Current.CancellationToken));

        Assert.Contains(unusedPort.ToString(), error.Message);
        Assert.False(connection.IsConnected);
    }

    [Fact]
    public async Task Device_that_never_answers_times_out_instead_of_hanging()
    {
        // Accepts the connection, then stays silent forever.
        var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        try
        {
            using var connection = new ModbusTcpConnection(timeoutMs: 500);
            await connection.ConnectAsync(
                LocalHost, ((IPEndPoint)silent.LocalEndpoint).Port, UnitId, TestContext.Current.CancellationToken);

            Task<ushort[]> read = connection.ReadRegistersAsync(RegisterArea.Input, 0, 1);
            Task finished = await Task.WhenAny(read, Task.Delay(5000, TestContext.Current.CancellationToken));

            Assert.Same(read, finished); // Otherwise the timeout didn't work and the read would hang.
            await Assert.ThrowsAsync<DeviceCommunicationException>(() => read);
            Assert.False(connection.IsConnected);
        }
        finally
        {
            silent.Stop();
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
