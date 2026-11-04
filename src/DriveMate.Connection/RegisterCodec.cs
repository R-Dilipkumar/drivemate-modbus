using DriveMate.Contracts;

namespace DriveMate.Connection;

/// <summary>Converts between raw 16-bit registers and real values such as 5.6 A.</summary>
public static class RegisterCodec
{
    private const double WholeStepTolerance = 1e-6;
    private const int RealValueDecimals = 6;

    public static double ToValue(ParameterDefinition parameter, ushort[] registers)
    {
        if (registers.Length != parameter.RegisterCount)
        {
            throw new ArgumentException(
                $"{parameter.Id} needs {parameter.RegisterCount} register(s), got {registers.Length}.",
                nameof(registers));
        }

        long raw = parameter.Type switch
        {
            RegisterType.UInt16 => registers[0],
            RegisterType.Int16 => (short)registers[0],
            RegisterType.Int32 => (int)(((uint)registers[0] << 16) | registers[1]),
            _ => throw new ArgumentOutOfRangeException(nameof(parameter), parameter.Type, "Unknown register type."),
        };

        // Rounding removes floating-point noise, such as 56 x 0.1 = 5.6000000000000005.
        return Math.Round(raw * parameter.Scale, RealValueDecimals);
    }

    public static ushort[] ToRegisters(ParameterDefinition parameter, double value)
    {
        long raw = (long)Math.Round(value / parameter.Scale, MidpointRounding.AwayFromZero);

        return parameter.Type switch
        {
            RegisterType.UInt16 when raw is >= ushort.MinValue and <= ushort.MaxValue => [(ushort)raw],
            RegisterType.Int16 when raw is >= short.MinValue and <= short.MaxValue => [(ushort)(short)raw],
            RegisterType.Int32 when raw is >= int.MinValue and <= int.MaxValue =>
                [(ushort)((uint)(int)raw >> 16), (ushort)((uint)(int)raw & 0xFFFF)],
            _ => throw new ArgumentOutOfRangeException(
                nameof(value), value, $"{parameter.Id} cannot store this value as {parameter.Type}."),
        };
    }

    /// <summary>
    /// True when the value can be stored exactly. With a scale of 0.1, 5.5 can but 5.55 can't,
    /// because the device would silently hold a different number from the one requested.
    /// </summary>
    public static bool IsWholeStep(ParameterDefinition parameter, double value)
    {
        double raw = value / parameter.Scale;
        return Math.Abs(raw - Math.Round(raw)) < WholeStepTolerance;
    }
}
