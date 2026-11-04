using System.Net.Sockets;
using DriveMate.Contracts;
using NModbus;

namespace DriveMate.Connection;

/// <summary>Talks to a device over Modbus TCP using NModbus.</summary>
public sealed class ModbusTcpConnection : IDeviceConnection
{
    private readonly int _timeoutMs;

    // Modbus TCP handles one exchange at a time here, but the screen can ask for several at once
    // (a live refresh during a write), so requests wait their turn.
    private readonly SemaphoreSlim _oneRequestAtATime = new(1, 1);

    private TcpClient? _client;
    private IModbusMaster? _master;
    private byte _unitId;
    private string _endpoint = "";

    public ModbusTcpConnection(int timeoutMs = 2000)
    {
        _timeoutMs = timeoutMs;
    }

    public bool IsConnected => _master is not null;

    public async Task ConnectAsync(string host, int port, byte unitId, CancellationToken cancellationToken = default)
    {
        Disconnect();
        _endpoint = $"{host}:{port}";

        var client = new TcpClient();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_timeoutMs);
            await client.ConnectAsync(host, port, timeout.Token);
        }
        catch (OperationCanceledException ex)
        {
            client.Dispose();
            throw new DeviceCommunicationException(
                $"Could not connect to {_endpoint}: no answer within {_timeoutMs} ms. Is the device running?", ex);
        }
        catch (SocketException ex)
        {
            client.Dispose();
            throw new DeviceCommunicationException($"Could not connect to {_endpoint}: {ex.Message}", ex);
        }

        IModbusMaster master = new ModbusFactory().CreateMaster(client);
        master.Transport.ReadTimeout = _timeoutMs;
        master.Transport.WriteTimeout = _timeoutMs;

        // No automatic retries: a repeated write could act twice, and hidden retries hide faults.
        master.Transport.Retries = 0;

        _client = client;
        _master = master;
        _unitId = unitId;
    }

    public void Disconnect()
    {
        _master?.Dispose();
        _client?.Dispose();
        _master = null;
        _client = null;
    }

    public Task<ushort[]> ReadRegistersAsync(RegisterArea area, ushort address, ushort count)
    {
        string action = $"Read {count} {area} register(s) at {address}";
        return RunAsync(action, master => area switch
        {
            RegisterArea.Holding => master.ReadHoldingRegistersAsync(_unitId, address, count),
            RegisterArea.Input => master.ReadInputRegistersAsync(_unitId, address, count),
            _ => throw new ArgumentOutOfRangeException(nameof(area), area, "Unknown register area."),
        });
    }

    public Task WriteRegistersAsync(ushort address, ushort[] values)
    {
        string action = $"Write {values.Length} register(s) at {address}";
        return RunAsync(action, async master =>
        {
            if (values.Length == 1)
            {
                await master.WriteSingleRegisterAsync(_unitId, address, values[0]);
            }
            else
            {
                await master.WriteMultipleRegistersAsync(_unitId, address, values);
            }

            return values;
        });
    }

    private async Task<T> RunAsync<T>(string action, Func<IModbusMaster, Task<T>> request)
    {
        await _oneRequestAtATime.WaitAsync();
        try
        {
            IModbusMaster master = _master
                ?? throw new DeviceCommunicationException($"{action} failed: not connected.");
            return await request(master);
        }
        catch (SlaveException ex)
        {
            // The device answered and said no. The connection itself is still fine.
            throw new DeviceCommunicationException(
                $"{action} refused by {_endpoint}: {DescribeModbusException(ex.SlaveExceptionCode)}",
                ex,
                ex.SlaveExceptionCode);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or SocketException
            or ObjectDisposedException or InvalidOperationException)
        {
            // After a lost or late reply, the next answer could belong to the old request.
            // Dropping the connection is the only safe choice.
            Disconnect();
            throw new DeviceCommunicationException($"{action} failed on {_endpoint}: {ex.Message}", ex);
        }
        finally
        {
            _oneRequestAtATime.Release();
        }
    }

    private static string DescribeModbusException(byte code) => code switch
    {
        SlaveExceptionCodes.IllegalFunction => "this kind of request isn't supported (code 1).",
        SlaveExceptionCodes.IllegalDataAddress => "that register doesn't exist (code 2).",
        SlaveExceptionCodes.IllegalDataValue => "that value isn't allowed (code 3).",
        SlaveExceptionCodes.SlaveDeviceFailure => "the device reported an internal failure (code 4).",
        _ => $"Modbus exception code {code}.",
    };

    public void Dispose()
    {
        Disconnect();
        _oneRequestAtATime.Dispose();
    }
}
