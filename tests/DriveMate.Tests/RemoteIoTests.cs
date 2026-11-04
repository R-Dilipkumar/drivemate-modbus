using DriveMate.Connection;
using DriveMate.Contracts;
using DriveMate.Core;
using DriveMate.Simulator;

namespace DriveMate.Tests;

public sealed class RemoteIoModelTests
{
    private const double TickSec = 0.02;

    private static void RunFor(SimulatedRemoteIo io, double seconds)
    {
        for (double t = 0; t < seconds; t += TickSec)
        {
            io.Step(TickSec);
        }
    }

    private static ushort Input(SimulatedRemoteIo io, ushort address)
    {
        Assert.Equal(RegisterError.None, io.TryReadInput(address, 1, out ushort[] values));
        return values[0];
    }

    private static ushort Holding(SimulatedRemoteIo io, ushort address)
    {
        Assert.Equal(RegisterError.None, io.TryReadHolding(address, 1, out ushort[] values));
        return values[0];
    }

    private static void Write(SimulatedRemoteIo io, ushort address, ushort value)
    {
        Assert.Equal(RegisterError.None, io.TryWriteHolding(address, [value]));
    }

    [Fact]
    public void Input_2_follows_output_1_as_if_wired_together()
    {
        var io = new SimulatedRemoteIo();

        Write(io, SimulatedRemoteIo.Output1Address, 1);
        Assert.Equal(1, Input(io, SimulatedRemoteIo.Input1Address + 1));

        Write(io, SimulatedRemoteIo.Output1Address, 0);
        Assert.Equal(0, Input(io, SimulatedRemoteIo.Input1Address + 1));
    }

    [Fact]
    public void Input_1_blinks()
    {
        var io = new SimulatedRemoteIo();
        var seen = new HashSet<ushort>();

        for (int i = 0; i < 100; i++)
        {
            io.Step(TickSec);
            seen.Add(Input(io, SimulatedRemoteIo.Input1Address));
        }

        Assert.Equal(new ushort[] { 0, 1 }, seen.Order());
    }

    [Fact]
    public void Input_3_flips_when_asked()
    {
        var io = new SimulatedRemoteIo();

        Assert.True(io.FlipInput3());
        Assert.Equal(1, Input(io, SimulatedRemoteIo.Input1Address + 2));
        Assert.False(io.FlipInput3());
        Assert.Equal(0, Input(io, SimulatedRemoteIo.Input1Address + 2));
    }

    [Fact]
    public void Analog_2_rises_slowly_and_turns_on_input_4_past_halfway()
    {
        var io = new SimulatedRemoteIo();
        Write(io, 1, 1); // Output 2 on.

        RunFor(io, 0.5);
        Write(io, 1, 1); // Keeps the watchdog fed.
        Assert.InRange(Input(io, SimulatedRemoteIo.Analog2Address), 1, 300);
        Assert.Equal(0, Input(io, SimulatedRemoteIo.Input1Address + 3));

        RunFor(io, 1.5);
        Write(io, 1, 1);
        RunFor(io, 1.5);
        Write(io, 1, 1);
        Assert.True(Input(io, SimulatedRemoteIo.Analog2Address) > 500);
        Assert.Equal(1, Input(io, SimulatedRemoteIo.Input1Address + 3));
    }

    /// <summary>The filter's whole purpose: how far the signal jumps between neighbouring readings.</summary>
    private static double LargestJump(SimulatedRemoteIo io)
    {
        double largest = 0;
        double previous = Input(io, SimulatedRemoteIo.Analog1Address);
        for (int i = 0; i < 200; i++)
        {
            io.Step(TickSec);
            double now = Input(io, SimulatedRemoteIo.Analog1Address);
            largest = Math.Max(largest, Math.Abs(now - previous));
            previous = now;
        }

        return largest;
    }

    [Fact]
    public void Analog_filter_really_smooths_the_ripple()
    {
        var unfiltered = new SimulatedRemoteIo();
        var filtered = new SimulatedRemoteIo();
        Write(filtered, SimulatedRemoteIo.AnalogFilterAddress, 1000);
        RunFor(filtered, 5);

        double roughJump = LargestJump(unfiltered);
        double smoothJump = LargestJump(filtered);

        Assert.True(smoothJump < roughJump / 3, $"Rough {roughJump}, smooth {smoothJump}.");
    }

    [Fact]
    public void Silent_controller_trips_the_watchdog_and_turns_outputs_off()
    {
        var io = new SimulatedRemoteIo();
        Write(io, SimulatedRemoteIo.WatchdogTimeAddress, 500);
        Write(io, SimulatedRemoteIo.Output1Address, 1);

        RunFor(io, 0.4);
        Assert.Equal(SimulatedRemoteIo.StatusOk, Input(io, SimulatedRemoteIo.StatusAddress)); // This read counts as hearing from it.
        Assert.Equal(1, Holding(io, SimulatedRemoteIo.Output1Address));

        RunFor(io, 0.6);

        Assert.Equal(SimulatedRemoteIo.StatusWatchdogTripped, Input(io, SimulatedRemoteIo.StatusAddress));
        Assert.Equal(0, Holding(io, SimulatedRemoteIo.Output1Address));
    }

    [Fact]
    public void Regular_requests_keep_the_watchdog_quiet()
    {
        var io = new SimulatedRemoteIo();
        Write(io, SimulatedRemoteIo.WatchdogTimeAddress, 500);

        for (int i = 0; i < 50; i++)
        {
            RunFor(io, 0.1);
            Input(io, SimulatedRemoteIo.StatusAddress);
        }

        Assert.Equal(SimulatedRemoteIo.StatusOk, Input(io, SimulatedRemoteIo.StatusAddress));
    }

    [Fact]
    public void Watchdog_stays_quiet_before_any_controller_has_connected()
    {
        var io = new SimulatedRemoteIo();

        RunFor(io, 60);

        Assert.Equal(SimulatedRemoteIo.StatusOk, Input(io, SimulatedRemoteIo.StatusAddress));
    }

    [Fact]
    public void Time_of_zero_turns_the_watchdog_off()
    {
        var io = new SimulatedRemoteIo();
        Write(io, SimulatedRemoteIo.WatchdogTimeAddress, 0);
        Write(io, SimulatedRemoteIo.Output1Address, 1);

        RunFor(io, 60);

        Assert.Equal(SimulatedRemoteIo.StatusOk, Input(io, SimulatedRemoteIo.StatusAddress));
        Assert.Equal(1, Holding(io, SimulatedRemoteIo.Output1Address));
    }

    [Fact]
    public void After_a_trip_outputs_stay_off_until_reset_and_switched_on_again()
    {
        var io = new SimulatedRemoteIo();
        Write(io, SimulatedRemoteIo.WatchdogTimeAddress, 100);
        Write(io, SimulatedRemoteIo.Output1Address, 1);
        RunFor(io, 0.5);

        Write(io, SimulatedRemoteIo.Output1Address, 1); // Ignored while tripped.
        Assert.Equal(0, Holding(io, SimulatedRemoteIo.Output1Address));

        Write(io, SimulatedRemoteIo.WatchdogResetAddress, 1);
        Assert.Equal(SimulatedRemoteIo.StatusOk, Input(io, SimulatedRemoteIo.StatusAddress));
        Assert.Equal(0, Holding(io, SimulatedRemoteIo.Output1Address)); // A reset doesn't switch anything back on.

        Write(io, SimulatedRemoteIo.Output1Address, 1);
        Assert.Equal(1, Holding(io, SimulatedRemoteIo.Output1Address));
    }

    [Theory]
    [InlineData(SimulatedRemoteIo.Output1Address, 2)]
    [InlineData(SimulatedRemoteIo.WatchdogTimeAddress, 60001)]
    [InlineData(SimulatedRemoteIo.AnalogFilterAddress, 5001)]
    [InlineData(SimulatedRemoteIo.WatchdogResetAddress, 2)]
    public void Values_outside_the_limits_are_refused(ushort address, int value)
    {
        Assert.Equal(RegisterError.ValueNotAllowed, new SimulatedRemoteIo().TryWriteHolding(address, [(ushort)value]));
    }

    [Fact]
    public void Unknown_registers_are_refused()
    {
        var io = new SimulatedRemoteIo();

        Assert.Equal(RegisterError.NoSuchRegister, io.TryReadHolding(999, 1, out _));
        Assert.Equal(RegisterError.NoSuchRegister, io.TryReadInput(999, 1, out _));
        Assert.Equal(RegisterError.NoSuchRegister, io.TryWriteHolding(999, [1]));
    }
}

/// <summary>The real plugin's definitions against the simulated module, over a real TCP socket.</summary>
public sealed class RemoteIoEndToEndTests : IAsyncLifetime
{
    private readonly SimulatedRemoteIo _io = new();
    private readonly ModbusTcpConnection _connection = new(timeoutMs: 1000);
    private SimulatorServer _server = null!;
    private ParameterService _parameters = null!;

    public async ValueTask InitializeAsync()
    {
        _server = new SimulatorServer(_io, runClock: false);
        await _connection.ConnectAsync("127.0.0.1", _server.Port, unitId: 1);
        _parameters = new ParameterService(_connection);
    }

    public async ValueTask DisposeAsync()
    {
        _connection.Dispose();
        await _server.DisposeAsync();
    }

    private static ParameterDefinition Setting(string id) => TestPlugins.RemoteIoSetting(id);

    private static ParameterDefinition Live(string id) => TestPlugins.RemoteIoLiveValue(id);

    [Fact]
    public async Task Every_listed_setting_and_live_value_can_be_read()
    {
        foreach (ParameterDefinition parameter in TestPlugins.RemoteIo.Settings.Concat(TestPlugins.RemoteIo.LiveValues))
        {
            await _parameters.ReadAsync(parameter);
        }

        Assert.Equal(2000, await _parameters.ReadAsync(Setting("watchdog_time")));
    }

    [Fact]
    public async Task Each_output_reaches_its_own_register()
    {
        await _parameters.WriteAsync(Setting("output_3"), 1);

        Assert.Equal(0, await _parameters.ReadAsync(Setting("output_1")));
        Assert.Equal(0, await _parameters.ReadAsync(Setting("output_2")));
        Assert.Equal(1, await _parameters.ReadAsync(Setting("output_3")));
        Assert.Equal(0, await _parameters.ReadAsync(Setting("output_4")));
    }

    [Fact]
    public async Task Output_1_shows_up_on_input_2_over_the_network()
    {
        await _parameters.WriteAsync(Setting("output_1"), 1);

        Assert.Equal(1, await _parameters.ReadAsync(Live("input_2")));
    }

    [Fact]
    public async Task Analog_scale_gives_real_volts()
    {
        await _parameters.WriteAsync(Setting("watchdog_time"), 0); // Otherwise this silent wait would trip it.
        await _parameters.WriteAsync(Setting("output_2"), 1);
        for (int i = 0; i < 2000; i++)
        {
            _io.Step(0.02); // 40 s, or many time constants, so Analog 2 has settled at 10 V.
        }

        Assert.Equal(10, await _parameters.ReadAsync(Live("analog_2")));
    }

    [Fact]
    public async Task Watchdog_trip_makes_a_write_fail_loudly_instead_of_passing()
    {
        await _parameters.WriteAsync(Setting("watchdog_time"), 100);
        await _parameters.WriteAsync(Setting("output_1"), 1);
        for (int i = 0; i < 25; i++)
        {
            _io.Step(0.02);
        }

        Assert.Equal(1, await _parameters.ReadAsync(Live("status")));
        await Assert.ThrowsAsync<WriteVerificationException>(() => _parameters.WriteAsync(Setting("output_1"), 1));
    }

    [Fact]
    public async Task Setup_restores_configuration_without_switching_any_output()
    {
        var setups = new SetupService(_parameters);
        IDevicePlugin plugin = TestPlugins.RemoteIo;
        await _parameters.WriteAsync(Setting("watchdog_time"), 5000);
        await _parameters.WriteAsync(Setting("analog_filter"), 250);
        DeviceSetup saved = await setups.CaptureAsync(plugin);

        await _parameters.WriteAsync(Setting("watchdog_time"), 9000);
        await _parameters.WriteAsync(Setting("output_4"), 1);
        SetupService.CheckFits(plugin, saved);
        await setups.ApplyAsync(await setups.FindChangesAsync(plugin, saved));

        Assert.Equal(5000, await _parameters.ReadAsync(Setting("watchdog_time")));
        Assert.Equal(1, await _parameters.ReadAsync(Setting("output_4"))); // Left exactly as it was.
    }

    [Fact]
    public async Task Setup_from_the_other_device_type_is_refused()
    {
        DeviceSetup servoSetup = await new SetupService(_parameters).CaptureAsync(TestPlugins.RemoteIo) with
        {
            DeviceType = TestPlugins.Servo.DeviceTypeId,
        };

        Assert.Throws<SetupRejectedException>(() => SetupService.CheckFits(TestPlugins.RemoteIo, servoSetup));
    }
}
