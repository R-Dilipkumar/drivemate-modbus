using DriveMate.Contracts;

namespace DriveMate.Connection;

/// <summary>Reads and safely changes device settings using real values.</summary>
public sealed class ParameterService(IDeviceConnection connection)
{
    public async Task<double> ReadAsync(ParameterDefinition parameter)
    {
        ushort[] registers = await connection.ReadRegistersAsync(
            parameter.Area, parameter.Address, parameter.RegisterCount);
        return RegisterCodec.ToValue(parameter, registers);
    }

    /// <summary>
    /// Checks the value, writes it, then reads it back to prove the device really holds it.
    /// </summary>
    /// <returns>The value read back from the device.</returns>
    /// <exception cref="ParameterRejectedException">The value failed a check. Nothing was sent.</exception>
    /// <exception cref="WriteVerificationException">The device holds a different value.</exception>
    /// <exception cref="DeviceCommunicationException">The device refused the write or stopped answering.</exception>
    public async Task<double> WriteAsync(ParameterDefinition parameter, double value)
    {
        CheckValue(parameter, value);

        await connection.WriteRegistersAsync(parameter.Address, RegisterCodec.ToRegisters(parameter, value));

        double readBack = await ReadAsync(parameter);
        if (parameter.IsCommand)
        {
            // A command acts once and doesn't keep the value, so there is nothing to compare.
            return readBack;
        }

        if (!RegisterCodec.ToRegisters(parameter, readBack).SequenceEqual(RegisterCodec.ToRegisters(parameter, value)))
        {
            throw new WriteVerificationException(
                $"{parameter.Name}: wrote {WithUnit(parameter, value)} but the device reports {WithUnit(parameter, readBack)}.");
        }

        return readBack;
    }

    /// <summary>Checks a value without sending anything.</summary>
    /// <exception cref="ParameterRejectedException">The value isn't allowed.</exception>
    public static void CheckValue(ParameterDefinition parameter, double value)
    {
        if (!parameter.IsWritable)
        {
            throw new ParameterRejectedException($"{parameter.Name} is read-only.");
        }

        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new ParameterRejectedException($"{parameter.Name}: value must be a number.");
        }

        if (value < parameter.Min || value > parameter.Max)
        {
            throw new ParameterRejectedException(
                $"{parameter.Name}: {value} is outside the allowed range {parameter.Min} to {WithUnit(parameter, parameter.Max)}.");
        }

        if (!RegisterCodec.IsWholeStep(parameter, value))
        {
            throw new ParameterRejectedException(
                $"{parameter.Name}: {value} can't be stored exactly. Use steps of {WithUnit(parameter, parameter.Scale)}.");
        }
    }

    private static string WithUnit(ParameterDefinition parameter, double value) =>
        $"{value} {parameter.Unit}".TrimEnd();
}
