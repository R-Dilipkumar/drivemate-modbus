namespace DriveMate.Data;

/// <summary>The history database couldn't do what was asked.</summary>
public sealed class HistoryException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>Which device something happened on.</summary>
public sealed record DeviceIdentity(string DeviceType, string DeviceName, string Endpoint);

/// <summary>One fault. ClearedAtUtc is null while it's still open, or if it was never seen to clear.</summary>
public sealed record FaultRecord(
    long Id,
    string DeviceType,
    string DeviceName,
    string Endpoint,
    int FaultCode,
    string FaultLabel,
    DateTime RaisedAtUtc,
    DateTime? ClearedAtUtc);

/// <summary>Totals for one kind of fault. Faults that are still open don't add to the time.</summary>
public sealed record FaultSummary(
    string DeviceName,
    int FaultCode,
    string FaultLabel,
    int Count,
    double TotalClearedSeconds,
    DateTime LastRaisedAtUtc);

public enum SetupAction
{
    Saved,
    Applied,

    /// <summary>A write failed partway, so the device holds a mix of old and new values.</summary>
    PartlyApplied,
}

/// <summary>One setting in a setup event. OldValue is null when a setup was only saved.</summary>
public sealed record SetupValue(string ParameterId, string ParameterName, double? OldValue, double NewValue, string Unit);

public sealed record SetupEvent(
    long Id,
    string DeviceType,
    string DeviceName,
    string Endpoint,
    SetupAction Action,
    string FileName,
    DateTime OccurredAtUtc,
    int ValueCount);

public sealed record SetupEventDetail(SetupEvent Event, IReadOnlyList<SetupValue> Values);

/// <summary>Setup history and fault logs. Every method throws HistoryException if the database fails.</summary>
public interface IHistoryStore
{
    long OpenFault(DeviceIdentity device, int faultCode, string faultLabel, DateTime raisedAtUtc);

    void CloseFault(long faultId, DateTime clearedAtUtc);

    FaultRecord? GetOpenFault(string deviceType, string endpoint);

    IReadOnlyList<FaultRecord> GetFaults(string? deviceType, bool activeOnly, int limit);

    IReadOnlyList<FaultSummary> GetFaultSummary(string? deviceType);

    long RecordSetup(DeviceIdentity device, SetupAction action, string fileName, DateTime occurredAtUtc, IReadOnlyList<SetupValue> values);

    IReadOnlyList<SetupEvent> GetSetups(string? deviceType, int limit);

    SetupEventDetail? GetSetup(long eventId);
}
