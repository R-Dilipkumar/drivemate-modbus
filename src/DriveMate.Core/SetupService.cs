using DriveMate.Connection;
using DriveMate.Contracts;

namespace DriveMate.Core;

/// <summary>The setup doesn't fit this device. Nothing was written.</summary>
public sealed class SetupRejectedException(string message) : Exception(message);

/// <summary>A write failed partway through, so the device now holds a mix of old and new values.</summary>
public sealed class SetupApplyException(string message, IReadOnlyList<SetupChange> appliedChanges, Exception innerException)
    : Exception(message, innerException)
{
    /// <summary>The changes that did reach the device before the failure.</summary>
    public IReadOnlyList<SetupChange> AppliedChanges { get; } = appliedChanges;
}

/// <summary>One setting that a setup would change.</summary>
public sealed record SetupChange(ParameterDefinition Parameter, double CurrentValue, double NewValue);

/// <summary>Captures a device's configuration, and applies a saved one after checking it first.</summary>
public sealed class SetupService(ParameterService parameters)
{
    /// <summary>Reads the current values from the device, not from the screen.</summary>
    public async Task<DeviceSetup> CaptureAsync(IDevicePlugin plugin)
    {
        var values = new Dictionary<string, double>();
        foreach (ParameterDefinition parameter in plugin.Settings.Where(p => p.IsSavedInSetup))
        {
            values[parameter.Id] = await parameters.ReadAsync(parameter);
        }

        return new DeviceSetup(SetupFile.CurrentFormatVersion, plugin.DeviceTypeId, DateTime.UtcNow, values);
    }

    /// <summary>Checks the whole setup before anything is written, so a bad file changes nothing.</summary>
    /// <exception cref="SetupRejectedException">The setup doesn't fit this device.</exception>
    public static void CheckFits(IDevicePlugin plugin, DeviceSetup setup)
    {
        if (setup.DeviceType != plugin.DeviceTypeId)
        {
            throw new SetupRejectedException(
                $"This setup is for device type \"{setup.DeviceType}\", but the selected device is \"{plugin.DeviceTypeId}\".");
        }

        Dictionary<string, ParameterDefinition> expected =
            plugin.Settings.Where(p => p.IsSavedInSetup).ToDictionary(p => p.Id);

        List<string> unknown = setup.Values.Keys.Where(id => !expected.ContainsKey(id)).ToList();
        if (unknown.Count > 0)
        {
            throw new SetupRejectedException($"This setup contains values the device doesn't accept: {string.Join(", ", unknown)}.");
        }

        List<string> missing = expected.Keys.Where(id => !setup.Values.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            throw new SetupRejectedException($"This setup is missing values: {string.Join(", ", missing)}.");
        }

        foreach ((string id, double value) in setup.Values)
        {
            try
            {
                ParameterService.CheckValue(expected[id], value);
            }
            catch (ParameterRejectedException ex)
            {
                // Files can be edited by hand, so their values get the same checks as typed ones.
                throw new SetupRejectedException(ex.Message);
            }
        }
    }

    /// <summary>Compares a checked setup with the device, and returns only what would change.</summary>
    public async Task<IReadOnlyList<SetupChange>> FindChangesAsync(IDevicePlugin plugin, DeviceSetup setup)
    {
        var changes = new List<SetupChange>();
        foreach (ParameterDefinition parameter in plugin.Settings.Where(p => p.IsSavedInSetup))
        {
            double current = await parameters.ReadAsync(parameter);
            double wanted = setup.Values[parameter.Id];
            if (!RegisterCodec.ToRegisters(parameter, current).SequenceEqual(RegisterCodec.ToRegisters(parameter, wanted)))
            {
                changes.Add(new SetupChange(parameter, current, wanted));
            }
        }

        return changes;
    }

    /// <exception cref="SetupApplyException">A write failed. Earlier writes in the list remain applied.</exception>
    public async Task ApplyAsync(IReadOnlyList<SetupChange> changes)
    {
        for (int i = 0; i < changes.Count; i++)
        {
            try
            {
                await parameters.WriteAsync(changes[i].Parameter, changes[i].NewValue);
            }
            catch (Exception ex) when (ex is DeviceCommunicationException or WriteVerificationException or ParameterRejectedException)
            {
                throw new SetupApplyException(
                    $"Setup only partly applied: {i} of {changes.Count} settings were changed, then {changes[i].Parameter.Name} failed. {ex.Message}",
                    changes.Take(i).ToList(),
                    ex);
            }
        }
    }
}
