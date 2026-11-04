using DriveMate.Connection;
using DriveMate.Contracts;

namespace DriveMate.Tests;

public class RegisterCodecTests
{
    private static ParameterDefinition Parameter(RegisterType type, double scale = 1) =>
        new("test", "Test", RegisterArea.Holding, 0, type, scale, "", -1e9, 1e9, "");

    [Fact]
    public void Scale_turns_raw_value_into_real_value()
    {
        Assert.Equal(5.6, RegisterCodec.ToValue(Parameter(RegisterType.UInt16, 0.1), [56]));
    }

    [Fact]
    public void Scale_turns_real_value_into_raw_value()
    {
        Assert.Equal(new ushort[] { 56 }, RegisterCodec.ToRegisters(Parameter(RegisterType.UInt16, 0.1), 5.6));
    }

    [Fact]
    public void Negative_16_bit_value_survives_both_directions()
    {
        ParameterDefinition parameter = Parameter(RegisterType.Int16);

        ushort[] registers = RegisterCodec.ToRegisters(parameter, -1500);

        Assert.Equal(new ushort[] { 64036 }, registers); // -1500 in two's complement.
        Assert.Equal(-1500, RegisterCodec.ToValue(parameter, registers));
    }

    [Fact]
    public void Value_32_bits_wide_puts_high_half_first()
    {
        // 70000 is 0x0001_1170.
        Assert.Equal(new ushort[] { 0x0001, 0x1170 }, RegisterCodec.ToRegisters(Parameter(RegisterType.Int32), 70000));
        Assert.Equal(70000, RegisterCodec.ToValue(Parameter(RegisterType.Int32), [0x0001, 0x1170]));
    }

    [Fact]
    public void Negative_32_bit_value_survives_both_directions()
    {
        ParameterDefinition parameter = Parameter(RegisterType.Int32);

        Assert.Equal(-70000, RegisterCodec.ToValue(parameter, RegisterCodec.ToRegisters(parameter, -70000)));
    }

    [Theory]
    [InlineData(RegisterType.UInt16, -1)]
    [InlineData(RegisterType.UInt16, 65536)]
    [InlineData(RegisterType.Int16, 32768)]
    public void Value_too_big_for_its_register_is_refused(RegisterType type, double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RegisterCodec.ToRegisters(Parameter(type), value));
    }

    [Fact]
    public void Wrong_number_of_registers_is_refused()
    {
        Assert.Throws<ArgumentException>(() => RegisterCodec.ToValue(Parameter(RegisterType.Int32), [1]));
    }

    [Theory]
    [InlineData(5.5, true)]
    [InlineData(5.6, true)]
    [InlineData(5.55, false)]
    public void Whole_steps_are_recognised(double value, bool expected)
    {
        Assert.Equal(expected, RegisterCodec.IsWholeStep(Parameter(RegisterType.UInt16, 0.1), value));
    }
}
