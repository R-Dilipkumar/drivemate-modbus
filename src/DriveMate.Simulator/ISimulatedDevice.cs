namespace DriveMate.Simulator;

/// <summary>Why a register request was refused. The server turns this into a Modbus error.</summary>
public enum RegisterError
{
    None,
    NoSuchRegister,
    ValueNotAllowed,
}

/// <summary>
/// A software model of a device. It knows nothing about networks, so tests can move time forward
/// by hand, and the same server code can host any device type.
/// </summary>
public interface ISimulatedDevice
{
    /// <summary>Moves the model forward in time by <paramref name="elapsedSec"/> seconds.</summary>
    void Step(double elapsedSec);

    RegisterError TryReadHolding(ushort start, ushort count, out ushort[] values);

    RegisterError TryWriteHolding(ushort start, ushort[] values);

    RegisterError TryReadInput(ushort start, ushort count, out ushort[] values);
}
