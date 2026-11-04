using DriveMate.Contracts;

namespace DriveMate.Plugins.SimpleRemoteIo;

/// <summary>
/// Every setting and live value of the SR-8, a made-up sample remote I/O module.
/// It is not based on any real product.
/// </summary>
internal static class RemoteIoParameters
{
    public const int StatusOk = 0;
    public const int StatusWatchdogTripped = 1;
    public const double AnalogMaxVolts = 10;

    private static readonly Dictionary<int, string> OffOn = new() { [0] = "Off", [1] = "On" };

    // Settings (holding registers: read and write).
    public static readonly IReadOnlyList<ParameterDefinition> Outputs =
    [
        Output(1, 0),
        Output(2, 1),
        Output(3, 2),
        Output(4, 3),
    ];

    public static readonly ParameterDefinition WatchdogTime = new(
        "watchdog_time", "Watchdog time", RegisterArea.Holding, 10, RegisterType.UInt16, 1, "ms", 0, 60000,
        "If the module hears nothing for this long, it turns all outputs off. 0 turns the watchdog off.");

    public static readonly ParameterDefinition AnalogFilter = new(
        "analog_filter", "Analog 1 filter", RegisterArea.Holding, 11, RegisterType.UInt16, 1, "ms", 0, 5000,
        "Smooths the ripple on Analog 1. Longer times are smoother but slower to respond.");

    public static readonly ParameterDefinition WatchdogReset = new(
        "watchdog_reset", "Watchdog reset", RegisterArea.Holding, 12, RegisterType.UInt16, 1, "", 0, 1,
        "Write 1 to clear a tripped watchdog. Outputs stay off until you switch them on again.",
        Kind: SettingKind.Command);

    // Live values (input registers: read only).
    public static readonly ParameterDefinition Status = new(
        "status", "Status", RegisterArea.Input, 0, RegisterType.UInt16, 1, "", 0, 1,
        "Whether the module is working normally or its watchdog has turned the outputs off.",
        ValueLabels: new Dictionary<int, string>
        {
            [StatusOk] = "OK",
            [StatusWatchdogTripped] = "Watchdog tripped",
        },
        IsFaultIndicator: true);

    public static readonly IReadOnlyList<ParameterDefinition> Inputs =
    [
        Input(1, 1, "Blinks once a second."),
        Input(2, 2, "Wired back from Output 1."),
        Input(3, 3, "Flip it with the 3 key in the simulator window."),
        Input(4, 4, "Comes on once Analog 2 passes 5 V."),
    ];

    public static readonly ParameterDefinition Analog1 = new(
        "analog_1", "Analog 1", RegisterArea.Input, 5, RegisterType.UInt16, 0.01, "V", 0, AnalogMaxVolts,
        "A slow wave with fast ripple on top.");

    public static readonly ParameterDefinition Analog2 = new(
        "analog_2", "Analog 2", RegisterArea.Input, 6, RegisterType.UInt16, 0.01, "V", 0, AnalogMaxVolts,
        "Rises slowly while Output 2 is on, and falls while it's off.");

    public static IReadOnlyList<ParameterDefinition> Settings { get; } =
        [.. Outputs, WatchdogTime, AnalogFilter, WatchdogReset];

    public static IReadOnlyList<ParameterDefinition> LiveValues { get; } =
        [Status, .. Inputs, Analog1, Analog2];

    // Outputs count as Control, not Configuration, so loading a setup can't switch anything on.
    private static ParameterDefinition Output(int number, ushort address) => new(
        $"output_{number}", $"Output {number}", RegisterArea.Holding, address, RegisterType.UInt16, 1, "", 0, 1,
        "1 switches this output on.",
        Kind: SettingKind.Control);

    private static ParameterDefinition Input(int number, ushort address, string description) => new(
        $"input_{number}", $"Input {number}", RegisterArea.Input, address, RegisterType.UInt16, 1, "", 0, 1,
        description,
        ValueLabels: OffOn);
}
