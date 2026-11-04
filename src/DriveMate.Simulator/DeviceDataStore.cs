using NModbus;

namespace DriveMate.Simulator;

/// <summary>
/// Connects NModbus to a device model. NModbus's built-in store accepts any address and value,
/// which a real device wouldn't, so this one refuses bad requests with a proper Modbus error.
/// </summary>
internal sealed class DeviceDataStore(ISimulatedDevice device) : ISlaveDataStore
{
    public IPointSource<ushort> HoldingRegisters { get; } = new Registers(
        device.TryReadHolding, device.TryWriteHolding);

    public IPointSource<ushort> InputRegisters { get; } = new Registers(
        device.TryReadInput,
        (_, _) => throw new InvalidModbusRequestException(SlaveExceptionCodes.IllegalFunction));

    // The simulated devices keep everything in registers, so any request for on/off points is refused.
    public IPointSource<bool> CoilDiscretes { get; } = new NoCoils();

    public IPointSource<bool> CoilInputs { get; } = new NoCoils();

    private delegate RegisterError ReadRegisters(ushort start, ushort count, out ushort[] values);

    private sealed class Registers(ReadRegisters read, Func<ushort, ushort[], RegisterError> write) : IPointSource<ushort>
    {
        public ushort[] ReadPoints(ushort startAddress, ushort numberOfPoints)
        {
            ThrowIfRefused(read(startAddress, numberOfPoints, out ushort[] values));
            return values;
        }

        public void WritePoints(ushort startAddress, ushort[] points)
        {
            ThrowIfRefused(write(startAddress, points));
        }

        private static void ThrowIfRefused(RegisterError error)
        {
            switch (error)
            {
                case RegisterError.None:
                    return;
                case RegisterError.NoSuchRegister:
                    throw new InvalidModbusRequestException(SlaveExceptionCodes.IllegalDataAddress);
                case RegisterError.ValueNotAllowed:
                    throw new InvalidModbusRequestException(SlaveExceptionCodes.IllegalDataValue);
                default:
                    throw new InvalidOperationException($"Unknown register error: {error}");
            }
        }
    }

    private sealed class NoCoils : IPointSource<bool>
    {
        public bool[] ReadPoints(ushort startAddress, ushort numberOfPoints) =>
            throw new InvalidModbusRequestException(SlaveExceptionCodes.IllegalFunction);

        public void WritePoints(ushort startAddress, bool[] points) =>
            throw new InvalidModbusRequestException(SlaveExceptionCodes.IllegalFunction);
    }
}
