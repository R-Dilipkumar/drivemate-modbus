using System.Net;
using System.Net.Sockets;
using DriveMate.Connection;
using DriveMate.Contracts;
using DriveMate.Simulator;

namespace DriveMate.Tests;

/// <summary>
/// Checks the real bytes against the Modbus standard, written out by hand with no library on the
/// checking side. The app and simulator share NModbus, so these catch a misunderstanding they'd share.
///
/// Every Modbus TCP message starts with a 7-byte header:
///   2 bytes message ID, 2 bytes always 0, 2 bytes length of what follows, 1 byte unit ID.
/// Then comes the function code and its data. Numbers are sent with the high byte first.
/// </summary>
public sealed class WireFormatTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<byte[]> ExchangeWithSimulatorAsync(byte[] request)
    {
        await using var server = new SimulatorServer(new SimulatedServo(), runClock: false);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port, Cancel);
        NetworkStream stream = client.GetStream();
        stream.ReadTimeout = 2000;

        await stream.WriteAsync(request, Cancel);
        return await ReadMessageAsync(stream);
    }

    private static async Task<byte[]> ReadMessageAsync(NetworkStream stream)
    {
        var header = new byte[6];
        await stream.ReadExactlyAsync(header, Cancel);
        int remainingLength = (header[4] << 8) | header[5];
        var rest = new byte[remainingLength];
        await stream.ReadExactlyAsync(rest, Cancel);
        return [.. header, .. rest];
    }

    [Fact]
    public async Task Simulator_answers_a_holding_register_read_with_the_standard_bytes()
    {
        byte[] reply = await ExchangeWithSimulatorAsync(
        [
            0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01, // Header: message 1, 6 bytes follow, unit 1.
            0x03, 0x00, 0x6E, 0x00, 0x01, // Function 3 (read holding), address 110, 1 register.
        ]);

        Assert.Equal(
            new byte[]
            {
                0x00, 0x01, 0x00, 0x00, 0x00, 0x05, 0x01, // Same message ID, 5 bytes follow, unit 1.
                0x03, 0x02, 0x0B, 0xB8, // Function 3, 2 data bytes, value 3000.
            },
            reply);
    }

    [Fact]
    public async Task Simulator_answers_an_input_register_read_with_the_standard_bytes()
    {
        byte[] reply = await ExchangeWithSimulatorAsync(
        [
            0x00, 0x07, 0x00, 0x00, 0x00, 0x06, 0x01,
            0x04, 0x00, 0x03, 0x00, 0x01, // Function 4 (read input), address 3 (temperature), 1 register.
        ]);

        Assert.Equal(
            new byte[]
            {
                0x00, 0x07, 0x00, 0x00, 0x00, 0x05, 0x01,
                0x04, 0x02, 0x00, 0xFA, // 250, which means 25.0 °C.
            },
            reply);
    }

    [Fact]
    public async Task Simulator_echoes_a_single_register_write_as_the_standard_says()
    {
        byte[] request =
        [
            0x00, 0x02, 0x00, 0x00, 0x00, 0x06, 0x01,
            0x06, 0x00, 0x71, 0x00, 0x4B, // Function 6 (write one), address 113, value 75.
        ];

        Assert.Equal(request, await ExchangeWithSimulatorAsync(request));
    }

    [Theory]
    [InlineData(0x03, 0x03, 0xE7, 0x83, 0x02)] // Read register 999: function + 0x80, code 2 (bad address).
    [InlineData(0x06, 0x00, 0x6F, 0x86, 0x03)] // Write 1 to Acceleration time: function + 0x80, code 3 (bad value).
    public async Task Simulator_refuses_with_the_standard_error_bytes(
        byte function, byte addressHigh, byte addressLow, byte expectedFunction, byte expectedCode)
    {
        byte[] reply = await ExchangeWithSimulatorAsync(
        [
            0x00, 0x03, 0x00, 0x00, 0x00, 0x06, 0x01,
            function, addressHigh, addressLow, 0x00, 0x01,
        ]);

        Assert.Equal(
            new byte[] { 0x00, 0x03, 0x00, 0x00, 0x00, 0x03, 0x01, expectedFunction, expectedCode },
            reply);
    }

    /// <summary>
    /// A bare socket acting as the device: it captures the app's request, then sends back a reply.
    /// </summary>
    private static async Task<byte[]> CaptureRequestAsync(
        Func<ModbusTcpConnection, Task> action,
        Func<byte[], byte[]> makeReply)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            using var connection = new ModbusTcpConnection(timeoutMs: 2000);
            Task connecting = connection.ConnectAsync(
                "127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, unitId: 1, Cancel);
            using TcpClient device = await listener.AcceptTcpClientAsync(Cancel);
            await connecting;

            Task appAction = action(connection);
            NetworkStream stream = device.GetStream();
            byte[] request = await ReadMessageAsync(stream);
            await stream.WriteAsync(makeReply(request), Cancel);
            await appAction;
            return request;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>The message ID is the app's choice, so only the bytes after it are compared.</summary>
    private static byte[] AfterMessageId(byte[] message) => message[2..];

    [Fact]
    public async Task App_sends_the_standard_bytes_for_a_holding_register_read()
    {
        ushort[]? result = null;

        byte[] request = await CaptureRequestAsync(
            async c => result = await c.ReadRegistersAsync(RegisterArea.Holding, 110, 1),
            r => [r[0], r[1], 0x00, 0x00, 0x00, 0x05, 0x01, 0x03, 0x02, 0x0B, 0xB8]);

        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x06, 0x01, 0x03, 0x00, 0x6E, 0x00, 0x01 }, AfterMessageId(request));
        Assert.Equal(new ushort[] { 3000 }, result);
    }

    [Fact]
    public async Task App_sends_the_standard_bytes_for_an_input_register_read()
    {
        byte[] request = await CaptureRequestAsync(
            c => c.ReadRegistersAsync(RegisterArea.Input, 1, 1),
            r => [r[0], r[1], 0x00, 0x00, 0x00, 0x05, 0x01, 0x04, 0x02, 0x00, 0x00]);

        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x06, 0x01, 0x04, 0x00, 0x01, 0x00, 0x01 }, AfterMessageId(request));
    }

    [Fact]
    public async Task App_sends_the_standard_bytes_for_a_single_write()
    {
        byte[] request = await CaptureRequestAsync(
            c => c.WriteRegistersAsync(113, [75]),
            r => r); // The standard reply to this write is an exact echo.

        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x06, 0x01, 0x06, 0x00, 0x71, 0x00, 0x4B }, AfterMessageId(request));
    }

    [Fact]
    public async Task App_sends_the_standard_bytes_for_a_two_register_write()
    {
        byte[] request = await CaptureRequestAsync(
            c => c.WriteRegistersAsync(200, [0x0001, 0x1170]), // 70000, high half first.
            r => [r[0], r[1], 0x00, 0x00, 0x00, 0x06, 0x01, 0x10, 0x00, 0xC8, 0x00, 0x02]);

        Assert.Equal(
            new byte[]
            {
                0x00, 0x00, 0x00, 0x0B, 0x01, // 11 bytes follow, unit 1.
                0x10, 0x00, 0xC8, 0x00, 0x02, 0x04, // Function 16 (write many), address 200, 2 registers, 4 data bytes.
                0x00, 0x01, 0x11, 0x70, // The values.
            },
            AfterMessageId(request));
    }
}
