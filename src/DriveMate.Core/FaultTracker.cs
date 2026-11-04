using DriveMate.Contracts;
using DriveMate.Data;

namespace DriveMate.Core;

/// <summary>
/// Turns repeated readings of a device's fault value into a log of when each fault started and ended.
/// It's driven by polling, so a fault that starts and clears between two readings is never seen.
/// </summary>
public sealed class FaultTracker
{
    private readonly IHistoryStore _store;
    private readonly DeviceIdentity _device;
    private readonly ParameterDefinition? _indicator;
    private FaultRecord? _openFault;

    /// <exception cref="HistoryException">The database failed.</exception>
    public FaultTracker(IHistoryStore store, IDevicePlugin plugin, string endpoint)
    {
        _store = store;
        _device = new DeviceIdentity(plugin.DeviceTypeId, plugin.DisplayName, endpoint);
        _indicator = plugin.LiveValues.FirstOrDefault(p => p.IsFaultIndicator);

        // A fault left open from an earlier session carries on, rather than being logged twice.
        _openFault = store.GetOpenFault(plugin.DeviceTypeId, endpoint);
    }

    /// <returns>True if the log changed.</returns>
    /// <exception cref="HistoryException">The database failed.</exception>
    public bool Observe(IReadOnlyDictionary<string, double> latestValues, DateTime nowUtc)
    {
        if (_indicator is null || !latestValues.TryGetValue(_indicator.Id, out double value))
        {
            return false;
        }

        int code = (int)value;
        if (code == (_openFault?.FaultCode ?? 0))
        {
            return false;
        }

        if (_openFault is not null)
        {
            // If the PC's clock moved backward, keep the record possible rather than losing it.
            DateTime clearedAtUtc = nowUtc < _openFault.RaisedAtUtc ? _openFault.RaisedAtUtc : nowUtc;
            _store.CloseFault(_openFault.Id, clearedAtUtc);
            _openFault = null;
        }

        if (code != 0)
        {
            string label = _indicator.ValueLabels?.GetValueOrDefault(code) ?? $"Unknown fault {code}";
            long id = _store.OpenFault(_device, code, label, nowUtc);
            _openFault = new FaultRecord(
                id, _device.DeviceType, _device.DeviceName, _device.Endpoint, code, label, nowUtc, null);
        }

        return true;
    }
}
