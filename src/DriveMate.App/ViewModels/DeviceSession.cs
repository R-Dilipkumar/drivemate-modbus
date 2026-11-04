using DriveMate.Connection;
using DriveMate.Contracts;

namespace DriveMate.App.ViewModels;

/// <summary>What a plugin's screen uses to reach the device. It never gets the connection itself.</summary>
internal sealed class DeviceSession(
    ParameterService parameters,
    Action<DeviceCommunicationException> onCommunicationFailed) : IDeviceSession
{
    public event EventHandler<DeviceSnapshot>? SnapshotChanged;

    public void Publish(DeviceSnapshot snapshot) => SnapshotChanged?.Invoke(this, snapshot);

    public async Task<double> WriteAsync(ParameterDefinition parameter, double value)
    {
        try
        {
            return await parameters.WriteAsync(parameter, value);
        }
        catch (DeviceCommunicationException ex)
        {
            onCommunicationFailed(ex);
            throw;
        }
    }
}
