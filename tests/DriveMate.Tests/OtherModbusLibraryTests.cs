using System.Net;
using System.Net.Sockets;
using DriveMate.Connection;
using DriveMate.Contracts;
using DriveMate.Simulator;
using FluentModbus;

namespace DriveMate.Tests;

/// <summary>
/// Pairs our code with FluentModbus, a separate Modbus library written by other people.
/// It is used only here, in tests. This still isn't the same as testing against real hardware.
/// </summary>
public sealed class OtherModbusLibraryTests
{
    private const byte UnitId = 1;

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task WithClientOnSimulatorAsync(Action<ModbusTcpClient, SimulatedServo> test)
    {
        var servo = new SimulatedServo();
        await using var server = new SimulatorServer(servo, runClock: false);
        using var client = new ModbusTcpClient();
        client.Connect(new IPEndPoint(IPAddress.Loopback, server.Port), ModbusEndianness.BigEndian);
        test(client, servo);
    }

    [Fact]
    public Task Other_library_can_read_the_simulator() => WithClientOnSimulatorAsync((client, _) =>
    {
        Assert.Equal(3000, client.ReadHoldingRegisters<ushort>(UnitId, SimulatedServo.MaxSpeedAddress, 1)[0]);
        Assert.Equal(250, client.ReadInputRegisters<ushort>(UnitId, SimulatedServo.DriveTemperatureAddress, 1)[0]);
    });

    [Fact]
    public Task Other_library_can_write_to_the_simulator() => WithClientOnSimulatorAsync((client, servo) =>
    {
        client.WriteSingleRegister(UnitId, SimulatedServo.CurrentLimitAddress, (ushort)75);
        client.WriteSingleRegister(UnitId, SimulatedServo.TargetSpeedAddress, (short)-1200);

        Assert.Equal(RegisterError.None, servo.TryReadHolding(SimulatedServo.CurrentLimitAddress, 1, out ushort[] limit));
        Assert.Equal(75, limit[0]);
        Assert.Equal(-1200, client.ReadHoldingRegisters<short>(UnitId, SimulatedServo.TargetSpeedAddress, 1)[0]);
    });

    [Fact]
    public Task Other_library_reads_two_register_values_the_same_way() => WithClientOnSimulatorAsync((client, servo) =>
    {
        client.WriteSingleRegister(UnitId, SimulatedServo.TargetSpeedAddress, (short)3000);
        client.WriteSingleRegister(UnitId, SimulatedServo.EnableAddress, (ushort)1);
        servo.Step(10);

        int position = client.ReadInputRegisters<int>(UnitId, SimulatedServo.PositionHighAddress, 1)[0];

        Assert.Equal(5_000_000, position); // 500,000 counts per second for 10 seconds.
    });

    [Fact]
    public Task Other_library_sees_the_standard_refusal_codes() => WithClientOnSimulatorAsync((client, _) =>
    {
        var missing = Assert.Throws<ModbusException>(() => client.ReadHoldingRegisters<ushort>(UnitId, 999, 1).ToArray());
        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, missing.ExceptionCode);

        var badValue = Assert.Throws<ModbusException>(
            () => client.WriteSingleRegister(UnitId, SimulatedServo.AccelTimeAddress, (ushort)1));
        Assert.Equal(ModbusExceptionCode.IllegalDataValue, badValue.ExceptionCode);
    });

    [Fact]
    public async Task Our_connection_works_with_a_server_from_the_other_library()
    {
        int port = FreePort();
        using var server = new ModbusTcpServer();
        server.AddUnit(UnitId);
        server.Start(new IPEndPoint(IPAddress.Loopback, port));
        server.GetHoldingRegisters(UnitId).SetBigEndian<ushort>(110, 2500);
        server.GetHoldingRegisters(UnitId).SetBigEndian<short>(101, -1200);
        server.GetInputRegisters(UnitId).SetBigEndian<int>(5, -70000);

        using var connection = new ModbusTcpConnection(timeoutMs: 2000);
        await connection.ConnectAsync("127.0.0.1", port, UnitId, TestContext.Current.CancellationToken);
        var parameters = new ParameterService(connection);

        // The real plugin's definitions: scale, sign and two-register values must all agree.
        Assert.Equal(2500, await parameters.ReadAsync(TestPlugins.ServoSetting("max_speed")));
        Assert.Equal(-1200, await parameters.ReadAsync(TestPlugins.ServoSetting("target_speed")));
        Assert.Equal(-70000, await parameters.ReadAsync(TestPlugins.ServoLiveValue("position")));

        // The write goes through the full check and read-back path.
        Assert.Equal(7.5, await parameters.WriteAsync(TestPlugins.ServoSetting("current_limit"), 7.5));
        Assert.Equal(75, server.GetHoldingRegisters(UnitId).GetBigEndian<ushort>(113));
    }

    [Fact]
    public async Task Our_connection_writes_two_register_values_the_way_the_other_library_reads_them()
    {
        int port = FreePort();
        using var server = new ModbusTcpServer();
        server.AddUnit(UnitId);
        server.Start(new IPEndPoint(IPAddress.Loopback, port));

        using var connection = new ModbusTcpConnection(timeoutMs: 2000);
        await connection.ConnectAsync("127.0.0.1", port, UnitId, TestContext.Current.CancellationToken);
        var wide = new ParameterDefinition(
            "wide", "Wide", RegisterArea.Holding, 200, RegisterType.Int32, 1, "", -100_000, 100_000, "");

        await new ParameterService(connection).WriteAsync(wide, -70000);

        Assert.Equal(-70000, server.GetHoldingRegisters(UnitId).GetBigEndian<int>(200));
    }
}
