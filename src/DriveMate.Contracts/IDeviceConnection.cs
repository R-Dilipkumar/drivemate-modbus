namespace DriveMate.Contracts;

/// <summary>
/// A connection that reads and writes raw registers.
/// The rest of the app uses this interface, so it never depends on one Modbus library.
/// </summary>
public interface IDeviceConnection : IDisposable
{
    bool IsConnected { get; }

    /// <exception cref="DeviceCommunicationException">The device could not be reached.</exception>
    Task ConnectAsync(string host, int port, byte unitId, CancellationToken cancellationToken = default);

    void Disconnect();

    /// <exception cref="DeviceCommunicationException">The read failed or the device refused it.</exception>
    Task<ushort[]> ReadRegistersAsync(RegisterArea area, ushort address, ushort count);

    /// <exception cref="DeviceCommunicationException">The write failed or the device refused it.</exception>
    Task WriteRegistersAsync(ushort address, ushort[] values);
}

/// <summary>A device could not be reached, stopped answering, or refused a request.</summary>
public sealed class DeviceCommunicationException : Exception
{
    public DeviceCommunicationException(string message, Exception? innerException = null, byte? modbusExceptionCode = null)
        : base(message, innerException)
    {
        ModbusExceptionCode = modbusExceptionCode;
    }

    /// <summary>
    /// Set when the device answered with a refusal (for example 2 = bad address, 3 = bad value).
    /// Null when the problem was the connection itself.
    /// </summary>
    public byte? ModbusExceptionCode { get; }

    public bool DeviceRefused => ModbusExceptionCode is not null;
}
