using DriveMate.Simulator;

namespace DriveMate.Tests;

public class SimulatedServoTests
{
    private const double TickSec = 0.02;

    private static void RunFor(SimulatedServo servo, double seconds)
    {
        for (double t = 0; t < seconds; t += TickSec)
        {
            servo.Step(TickSec);
        }
    }

    private static ushort Input(SimulatedServo servo, ushort address)
    {
        Assert.Equal(RegisterError.None, servo.TryReadInput(address, 1, out ushort[] values));
        return values[0];
    }

    private static void Write(SimulatedServo servo, ushort address, short value)
    {
        Assert.Equal(RegisterError.None, servo.TryWriteHolding(address, [(ushort)value]));
    }

    private static short Speed(SimulatedServo servo) => (short)Input(servo, SimulatedServo.ActualSpeedAddress);

    [Fact]
    public void Motor_does_not_move_until_enabled()
    {
        var servo = new SimulatedServo();
        Write(servo, SimulatedServo.TargetSpeedAddress, 1000);

        RunFor(servo, 1);

        Assert.Equal(0, Speed(servo));
    }

    [Fact]
    public void Speed_ramps_up_gradually_and_settles_on_target()
    {
        var servo = new SimulatedServo();
        Write(servo, SimulatedServo.TargetSpeedAddress, 1500);
        Write(servo, SimulatedServo.EnableAddress, 1);

        RunFor(servo, 0.1); // Default ramp is 500 ms to 3000 rpm, so about 600 rpm by now.
        short partWay = Speed(servo);
        RunFor(servo, 1);

        Assert.InRange(partWay, 500, 700);
        Assert.Equal(1500, Speed(servo));
    }

    [Fact]
    public void Reverse_speed_works()
    {
        var servo = new SimulatedServo();
        Write(servo, SimulatedServo.TargetSpeedAddress, -1000);
        Write(servo, SimulatedServo.EnableAddress, 1);

        RunFor(servo, 1);

        Assert.Equal(-1000, Speed(servo));
    }

    [Fact]
    public void Maximum_speed_setting_caps_the_motor()
    {
        var servo = new SimulatedServo();
        Write(servo, SimulatedServo.MaxSpeedAddress, 800);
        Write(servo, SimulatedServo.TargetSpeedAddress, 2000);
        Write(servo, SimulatedServo.EnableAddress, 1);

        RunFor(servo, 1);

        Assert.Equal(800, Speed(servo));
    }

    [Fact]
    public void Too_fast_an_acceleration_trips_overcurrent_and_clears_enable()
    {
        var servo = new SimulatedServo();
        Write(servo, SimulatedServo.AccelTimeAddress, 10);
        Write(servo, SimulatedServo.TargetSpeedAddress, 3000);
        Write(servo, SimulatedServo.EnableAddress, 1);

        RunFor(servo, 0.1);

        Assert.Equal(SimulatedServo.FaultOvercurrent, Input(servo, SimulatedServo.ActiveFaultAddress));
        Assert.Equal(SimulatedServo.StatusFault, Input(servo, SimulatedServo.StatusAddress));
        Assert.Equal(RegisterError.None, servo.TryReadHolding(SimulatedServo.EnableAddress, 1, out ushort[] enable));
        Assert.Equal(0, enable[0]);
    }

    [Fact]
    public void Normal_acceleration_does_not_trip_overcurrent()
    {
        var servo = new SimulatedServo();
        Write(servo, SimulatedServo.TargetSpeedAddress, 3000);
        Write(servo, SimulatedServo.EnableAddress, 1);

        RunFor(servo, 2);

        Assert.Equal(0, Input(servo, SimulatedServo.ActiveFaultAddress));
    }

    [Fact]
    public void Faulted_drive_stays_stopped_until_reset_and_enabled_again()
    {
        var servo = new SimulatedServo();
        Write(servo, SimulatedServo.TargetSpeedAddress, 1000);
        Write(servo, SimulatedServo.EnableAddress, 1);
        RunFor(servo, 1);

        servo.InjectFault(SimulatedServo.FaultOverheating);
        Write(servo, SimulatedServo.EnableAddress, 1); // Refused while faulted.
        RunFor(servo, 1);
        Assert.Equal(0, Speed(servo));

        Write(servo, SimulatedServo.FaultResetAddress, 1);
        RunFor(servo, 1);
        Assert.Equal(0, Input(servo, SimulatedServo.ActiveFaultAddress));
        Assert.Equal(0, Speed(servo)); // Clearing a fault must not restart the motor.

        Write(servo, SimulatedServo.EnableAddress, 1);
        RunFor(servo, 1);
        Assert.Equal(1000, Speed(servo));
    }

    [Fact]
    public void Hot_drive_trips_overheating_once_running()
    {
        var servo = new SimulatedServo(startTemperatureC: 90);
        Write(servo, SimulatedServo.EnableAddress, 1);

        RunFor(servo, 0.1);

        Assert.Equal(SimulatedServo.FaultOverheating, Input(servo, SimulatedServo.ActiveFaultAddress));
    }

    [Fact]
    public void Temperature_rises_with_current_and_falls_when_stopped()
    {
        var servo = new SimulatedServo();
        Write(servo, SimulatedServo.TargetSpeedAddress, 3000);
        Write(servo, SimulatedServo.EnableAddress, 1);

        RunFor(servo, 300);
        ushort hot = Input(servo, SimulatedServo.DriveTemperatureAddress);
        Write(servo, SimulatedServo.EnableAddress, 0);
        RunFor(servo, 300);
        ushort cooled = Input(servo, SimulatedServo.DriveTemperatureAddress);

        Assert.True(hot > 250, $"Expected heating above 25.0 °C, got {hot / 10.0} °C.");
        Assert.True(cooled < hot, $"Expected cooling from {hot / 10.0} °C, got {cooled / 10.0} °C.");
    }

    [Fact]
    public void Position_counter_wraps_past_its_limit_like_a_real_encoder()
    {
        var servo = new SimulatedServo();
        Write(servo, SimulatedServo.TargetSpeedAddress, 3000);
        Write(servo, SimulatedServo.EnableAddress, 1);

        servo.Step(5000); // 2,500,000,000 counts, which is past the 32-bit limit of 2,147,483,647.

        Assert.Equal(RegisterError.None, servo.TryReadInput(SimulatedServo.PositionHighAddress, 2, out ushort[] registers));
        int position = (int)(((uint)registers[0] << 16) | registers[1]);
        Assert.Equal(unchecked((int)2_500_000_000L), position);
    }

    [Fact]
    public void Multi_register_write_with_one_bad_value_changes_nothing()
    {
        var servo = new SimulatedServo();

        // 2000 is a fine maximum speed, but 1 ms is below the allowed acceleration time.
        RegisterError error = servo.TryWriteHolding(SimulatedServo.MaxSpeedAddress, [2000, 1]);

        Assert.Equal(RegisterError.ValueNotAllowed, error);
        servo.TryReadHolding(SimulatedServo.MaxSpeedAddress, 1, out ushort[] maxSpeed);
        Assert.Equal(3000, maxSpeed[0]);
    }

    [Fact]
    public void Unknown_register_is_refused()
    {
        var servo = new SimulatedServo();

        Assert.Equal(RegisterError.NoSuchRegister, servo.TryReadHolding(999, 1, out _));
        Assert.Equal(RegisterError.NoSuchRegister, servo.TryReadInput(999, 1, out _));
        Assert.Equal(RegisterError.NoSuchRegister, servo.TryWriteHolding(999, [1]));
    }
}
