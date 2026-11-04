using System.Globalization;
using DriveMate.Data;

namespace DriveMate.App.ViewModels;

public sealed record FaultRow(string Device, string Fault, string Raised, string Cleared, string Duration);

public sealed record FaultSummaryRow(string Device, string Fault, int Times, string TotalTime, string LastRaised);

public sealed record SetupRow(long Id, string When, string Device, string Action, string File, int Settings);

public sealed record SetupValueRow(string Setting, string OldValue, string NewValue, string Unit);

/// <summary>Turns stored history into text for the screen. Times are stored as UTC and shown in local time.</summary>
internal static class HistoryText
{
    public static FaultRow ToRow(FaultRecord fault) => new(
        fault.DeviceName,
        fault.FaultLabel,
        Time(fault.RaisedAtUtc),
        fault.ClearedAtUtc is { } cleared ? Time(cleared) : "Not cleared yet",
        fault.ClearedAtUtc is { } end ? Seconds((end - fault.RaisedAtUtc).TotalSeconds) : "-");

    public static FaultSummaryRow ToRow(FaultSummary summary) => new(
        summary.DeviceName,
        summary.FaultLabel,
        summary.Count,
        Seconds(summary.TotalClearedSeconds),
        Time(summary.LastRaisedAtUtc));

    public static SetupRow ToRow(SetupEvent setup) => new(
        setup.Id,
        Time(setup.OccurredAtUtc),
        setup.DeviceName,
        ActionName(setup.Action),
        setup.FileName,
        setup.ValueCount);

    public static SetupValueRow ToRow(SetupValue value) => new(
        value.ParameterName,
        value.OldValue is { } old ? ValueText.Format(old) : "-",
        ValueText.Format(value.NewValue),
        value.Unit);

    private static string Time(DateTime utc) =>
        utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);

    private static string Seconds(double seconds) => seconds.ToString("0.0", CultureInfo.CurrentCulture) + " s";

    private static string ActionName(SetupAction action) => action switch
    {
        SetupAction.Saved => "Saved",
        SetupAction.Applied => "Applied",
        SetupAction.PartlyApplied => "Partly applied",
        _ => action.ToString(),
    };
}
