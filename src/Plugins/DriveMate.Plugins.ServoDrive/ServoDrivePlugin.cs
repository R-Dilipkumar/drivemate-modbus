using System.IO;
using DriveMate.Contracts;

namespace DriveMate.Plugins.ServoDrive;

/// <summary>The class the main app finds at runtime. It describes the made-up SD-100 servo drive.</summary>
public sealed class ServoDrivePlugin : IDevicePlugin
{
    public string DeviceTypeId => "sample.servo.sd100";

    public string DisplayName => "SD-100 servo drive (simulated)";

    public IReadOnlyList<ParameterDefinition> Settings => ServoParameters.Settings;

    public IReadOnlyList<ParameterDefinition> LiveValues => ServoParameters.LiveValues;

    public string ScreenTitle => "Drive overview";

    public object CreateScreen(IDeviceSession session) => new ServoScreen(session);

    public string? ManualPath =>
        Path.Combine(Path.GetDirectoryName(typeof(ServoDrivePlugin).Assembly.Location)!, "manual.pdf");

    public string? WhyNotSafeToApplySetup(IReadOnlyDictionary<string, double> latestValues)
    {
        bool running = latestValues.TryGetValue(ServoParameters.Status.Id, out double status)
            && (int)status == ServoParameters.StatusRunning;

        return running ? "Stop the drive first, because a setup changes its limits." : null;
    }
}
