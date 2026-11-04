namespace DriveMate.Contracts;

/// <summary>
/// The agreement every device type must follow. The main app only knows this interface,
/// so a new device type can be added without changing the main app.
/// </summary>
public interface IDevicePlugin
{
    /// <summary>A permanent ID, stored in setup files. It must never change once released.</summary>
    string DeviceTypeId { get; }

    string DisplayName { get; }

    IReadOnlyList<ParameterDefinition> Settings { get; }

    IReadOnlyList<ParameterDefinition> LiveValues { get; }

    /// <summary>The title of the tab that shows this plugin's own screen.</summary>
    string ScreenTitle { get; }

    /// <summary>
    /// Creates the plugin's own screen, which must be a WPF element. The return type is object
    /// so this library stays free of WPF. The screen's XAML may only use the plugin's own files
    /// or libraries held by the main app, because WPF can mix up same-named libraries between plugins.
    /// </summary>
    object CreateScreen(IDeviceSession session);

    /// <summary>
    /// Returns why a setup must not be applied right now, such as "the motor is running",
    /// or null when it is safe.
    /// </summary>
    string? WhyNotSafeToApplySetup(IReadOnlyDictionary<string, double> latestValues);

    /// <summary>The full path of this device's PDF manual, or null if it has none.</summary>
    string? ManualPath { get; }
}

/// <summary>What the main app gives a plugin's screen: updates to read, and a safe way to write.</summary>
public interface IDeviceSession
{
    /// <summary>Raised on the screen's thread each time new values have been read.</summary>
    event EventHandler<DeviceSnapshot>? SnapshotChanged;

    /// <summary>Applies the same checks and read-back as the main settings screen.</summary>
    /// <exception cref="ParameterRejectedException">The value failed a check. Nothing was sent.</exception>
    /// <exception cref="WriteVerificationException">The device holds a different value.</exception>
    /// <exception cref="DeviceCommunicationException">The device refused the write or stopped answering.</exception>
    Task<double> WriteAsync(ParameterDefinition parameter, double value);
}

/// <summary>The latest known values, by parameter ID. Empty when not connected.</summary>
public sealed record DeviceSnapshot(bool IsConnected, IReadOnlyDictionary<string, double> Values);
