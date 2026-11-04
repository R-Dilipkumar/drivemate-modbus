using DriveMate.Connection;
using DriveMate.Contracts;

namespace DriveMate.Tests;

public class ParameterServiceTests
{
    private static readonly ParameterDefinition Limit = new(
        "limit", "Limit", RegisterArea.Holding, 10, RegisterType.UInt16, 0.1, "A", 1, 20, "");

    private static readonly ParameterDefinition Temperature = new(
        "temperature", "Temperature", RegisterArea.Input, 20, RegisterType.UInt16, 0.1, "°C", 0, 100, "");

    private static readonly ParameterDefinition Reset = new(
        "reset", "Reset", RegisterArea.Holding, 30, RegisterType.UInt16, 1, "", 0, 1, "", Kind: SettingKind.Command);

    [Fact]
    public async Task Good_value_is_written_and_read_back()
    {
        var device = new FakeConnection();

        double result = await new ParameterService(device).WriteAsync(Limit, 5.6);

        Assert.Equal(5.6, result);
        Assert.Equal(56, device.Registers[10]);
    }

    [Theory]
    [InlineData(0.9)]
    [InlineData(20.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(5.55)]
    public async Task Bad_value_is_refused_before_anything_is_sent(double value)
    {
        var device = new FakeConnection();

        await Assert.ThrowsAsync<ParameterRejectedException>(() => new ParameterService(device).WriteAsync(Limit, value));

        Assert.Empty(device.WrittenAddresses);
    }

    [Fact]
    public async Task Read_only_value_is_refused_before_anything_is_sent()
    {
        var device = new FakeConnection();

        await Assert.ThrowsAsync<ParameterRejectedException>(() => new ParameterService(device).WriteAsync(Temperature, 50));

        Assert.Empty(device.WrittenAddresses);
    }

    [Fact]
    public async Task Device_that_ignores_a_write_is_reported()
    {
        var device = new FakeConnection { IgnoresWrites = true };

        var error = await Assert.ThrowsAsync<WriteVerificationException>(
            () => new ParameterService(device).WriteAsync(Limit, 5.6));

        Assert.Contains("5.6", error.Message);
    }

    [Fact]
    public async Task Command_does_not_need_to_read_back_the_written_value()
    {
        var device = new FakeConnection { IgnoresWrites = true };

        double result = await new ParameterService(device).WriteAsync(Reset, 1);

        Assert.Equal(0, result);
        Assert.Single(device.WrittenAddresses);
    }
}
