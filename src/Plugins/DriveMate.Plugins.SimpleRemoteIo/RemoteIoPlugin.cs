using System.IO;
using DriveMate.Contracts;

namespace DriveMate.Plugins.SimpleRemoteIo;

/// <summary>The class the main app finds at runtime. It describes the made-up SR-8 remote I/O module.</summary>
public sealed class RemoteIoPlugin : IDevicePlugin
{
    public string DeviceTypeId => "sample.io.sr8";

    public string DisplayName => "SR-8 remote I/O module (simulated)";

    public IReadOnlyList<ParameterDefinition> Settings => RemoteIoParameters.Settings;

    public IReadOnlyList<ParameterDefinition> LiveValues => RemoteIoParameters.LiveValues;

    public string ScreenTitle => "I/O panel";

    public object CreateScreen(IDeviceSession session) => new RemoteIoScreen(session);

    public string? ManualPath =>
        Path.Combine(Path.GetDirectoryName(typeof(RemoteIoPlugin).Assembly.Location)!, "manual.pdf");

    /// <summary>
    /// Always safe here: a setup only changes the watchdog time and filter, never an output.
    /// A device decides this for itself, which is why it lives in the plugin.
    /// </summary>
    public string? WhyNotSafeToApplySetup(IReadOnlyDictionary<string, double> latestValues) => null;
}
