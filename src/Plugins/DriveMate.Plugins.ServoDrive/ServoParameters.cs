using DriveMate.Contracts;

namespace DriveMate.Plugins.ServoDrive;

/// <summary>
/// Every setting and live value of the SD-100, a made-up sample servo drive.
/// It is not based on any real product.
/// </summary>
internal static class ServoParameters
{
    public const int StatusDisabled = 0;
    public const int StatusRunning = 1;
    public const int StatusFault = 2;

    public const double RatedSpeedRpm = 3000;

    // Settings (holding registers: read and write).
    public static readonly ParameterDefinition Enable = new(
        "enable", "Enable", RegisterArea.Holding, 100, RegisterType.UInt16, 1, "", 0, 1,
        "1 powers the motor. A fault clears this back to 0.",
        Kind: SettingKind.Control);

    public static readonly ParameterDefinition TargetSpeed = new(
        "target_speed", "Target speed", RegisterArea.Holding, 101, RegisterType.Int16, 1, "rpm", -RatedSpeedRpm, RatedSpeedRpm,
        "Speed to run at. Negative runs in reverse.",
        Kind: SettingKind.Control);

    public static readonly ParameterDefinition FaultReset = new(
        "fault_reset", "Fault reset", RegisterArea.Holding, 102, RegisterType.UInt16, 1, "", 0, 1,
        "Write 1 to clear a fault. Always reads back as 0, so it is a command rather than a setting.",
        Kind: SettingKind.Command);

    public static readonly ParameterDefinition MaxSpeed = new(
        "max_speed", "Maximum speed", RegisterArea.Holding, 110, RegisterType.UInt16, 1, "rpm", 100, RatedSpeedRpm,
        "The motor never runs faster than this.");

    public static readonly ParameterDefinition AccelTime = new(
        "accel_time", "Acceleration time", RegisterArea.Holding, 111, RegisterType.UInt16, 1, "ms", 10, 5000,
        "Time to go from 0 to 3000 rpm. Shorter times need more current.");

    public static readonly ParameterDefinition DecelTime = new(
        "decel_time", "Deceleration time", RegisterArea.Holding, 112, RegisterType.UInt16, 1, "ms", 10, 5000,
        "Time to go from 3000 to 0 rpm.");

    public static readonly ParameterDefinition CurrentLimit = new(
        "current_limit", "Current limit", RegisterArea.Holding, 113, RegisterType.UInt16, 0.1, "A", 1, 20,
        "Above this the drive stops with fault F004.");

    // Live values (input registers: read only).
    public static readonly ParameterDefinition Status = new(
        "status", "Status", RegisterArea.Input, 0, RegisterType.UInt16, 1, "", 0, 2,
        "Whether the drive is disabled, running or faulted.",
        ValueLabels: new Dictionary<int, string>
        {
            [StatusDisabled] = "Disabled",
            [StatusRunning] = "Running",
            [StatusFault] = "Fault",
        });

    public static readonly ParameterDefinition ActualSpeed = new(
        "actual_speed", "Actual speed", RegisterArea.Input, 1, RegisterType.Int16, 1, "rpm", -RatedSpeedRpm, RatedSpeedRpm,
        "Measured motor speed.");

    public static readonly ParameterDefinition MotorCurrent = new(
        "motor_current", "Motor current", RegisterArea.Input, 2, RegisterType.UInt16, 0.1, "A", 0, 6553.5,
        "Current flowing to the motor.");

    public static readonly ParameterDefinition DriveTemperature = new(
        "drive_temperature", "Drive temperature", RegisterArea.Input, 3, RegisterType.UInt16, 0.1, "°C", 0, 6553.5,
        "Above 85 °C the drive stops with fault F002.");

    public static readonly ParameterDefinition ActiveFault = new(
        "active_fault", "Active fault", RegisterArea.Input, 4, RegisterType.UInt16, 1, "", 0, 65535,
        "The fault that stopped the drive, if any.",
        ValueLabels: new Dictionary<int, string>
        {
            [0] = "None",
            [2] = "F002 Overheating",
            [4] = "F004 Overcurrent",
        },
        IsFaultIndicator: true);

    public static readonly ParameterDefinition Position = new(
        "position", "Position", RegisterArea.Input, 5, RegisterType.Int32, 1, "counts", int.MinValue, int.MaxValue,
        "10,000 counts per motor turn. Uses two registers.");

    public static IReadOnlyList<ParameterDefinition> Settings { get; } =
        [Enable, TargetSpeed, FaultReset, MaxSpeed, AccelTime, DecelTime, CurrentLimit];

    public static IReadOnlyList<ParameterDefinition> LiveValues { get; } =
        [Status, ActualSpeed, MotorCurrent, DriveTemperature, ActiveFault, Position];
}
