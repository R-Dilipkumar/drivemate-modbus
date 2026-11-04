using System.Net;
using System.Net.Sockets;
using DriveMate.Connection;
using DriveMate.Contracts;
using DriveMate.Plugins.ServoDrive;
using DriveMate.Simulator;

namespace DriveMate.Tests;

/// <summary>These run the real connection code against the simulator over a real TCP socket.</summary>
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

    [Fact]
    public async Task Every_listed_setting_and_live_value_can_be_read()
    {
        foreach (ParameterDefinition parameter in ServoParameters.Settings.Concat(ServoParameters.LiveValues))
        {
            await _parameters.ReadAsync(parameter);
        }

        Assert.Equal(3000, await _parameters.ReadAsync(ServoParameters.MaxSpeed));
        Assert.Equal(10, await _parameters.ReadAsync(ServoParameters.CurrentLimit));
        Assert.Equal(25, await _parameters.ReadAsync(ServoParameters.DriveTemperature));
    }

    [Fact]
    public async Task Setting_with_a_decimal_is_written_and_read_back()
    {
        Assert.Equal(7.5, await _parameters.WriteAsync(ServoParameters.CurrentLimit, 7.5));
    }

    [Fact]
    public async Task Negative_setting_is_written_and_read_back()
    {
        Assert.Equal(-1200, await _parameters.WriteAsync(ServoParameters.TargetSpeed, -1200));
    }

    [Fact]
    public async Task Written_settings_really_drive_the_motor()
    {
        await _parameters.WriteAsync(ServoParameters.TargetSpeed, 1000);
        await _parameters.WriteAsync(ServoParameters.Enable, 1);

        for (int i = 0; i < 100; i++)
        {
            _servo.Step(0.02);
        }

        Assert.Equal(1000, await _parameters.ReadAsync(ServoParameters.ActualSpeed));
        Assert.Equal(1, await _parameters.ReadAsync(ServoParameters.Status));
        Assert.True(await _parameters.ReadAsync(ServoParameters.Position) > 0);
    }

    [Fact]
    public async Task Fault_can_be_seen_and_reset_over_the_network()
    {
        _servo.InjectFault(SimulatedServo.FaultOvercurrent);
        Assert.Equal(4, await _parameters.ReadAsync(ServoParameters.ActiveFault));

        await _parameters.WriteAsync(ServoParameters.FaultReset, 1);

        Assert.Equal(0, await _parameters.ReadAsync(ServoParameters.ActiveFault));
    }

    [Fact]
    public async Task Value_32_bits_wide_arrives_intact_over_the_network()
    {
        await _parameters.WriteAsync(ServoParameters.TargetSpeed, 3000);
        await _parameters.WriteAsync(ServoParameters.Enable, 1);
        for (int i = 0; i < 500; i++)
        {
            _servo.Step(0.02); // 10 s at up to 3000 rpm passes 65535 counts, so it needs both registers.
        }

        double position = await _parameters.ReadAsync(ServoParameters.Position);

        Assert.InRange(position, 4_000_000, 5_100_000);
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
