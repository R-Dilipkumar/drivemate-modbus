using DriveMate.Contracts;
using DriveMate.Core;
using DriveMate.Data;

namespace DriveMate.Tests;

public sealed class FaultTrackerTests : IDisposable
{
    private const string Endpoint = "127.0.0.1:1502";
    private static readonly DateTime T0 = new(2026, 11, 4, 10, 0, 0, DateTimeKind.Utc);

    private readonly string _folder = Directory.CreateTempSubdirectory("drivemate-tracker-").FullName;
    private readonly SqliteHistoryStore _store;

    public FaultTrackerTests()
    {
        _store = new SqliteHistoryStore(Path.Combine(_folder, "history.db"));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static IReadOnlyDictionary<string, double> Fault(double code) =>
        new Dictionary<string, double> { ["active_fault"] = code };

    private FaultTracker NewServoTracker() => new(_store, TestPlugins.Servo, Endpoint);

    [Fact]
    public void Every_plugin_marks_exactly_one_fault_indicator()
    {
        foreach (IDevicePlugin plugin in TestPlugins.All.Plugins)
        {
            Assert.Single(plugin.LiveValues, p => p.IsFaultIndicator);
            Assert.DoesNotContain(plugin.Settings, p => p.IsFaultIndicator);
        }
    }

    [Fact]
    public void No_fault_logs_nothing()
    {
        FaultTracker tracker = NewServoTracker();

        Assert.False(tracker.Observe(Fault(0), T0));

        Assert.Empty(_store.GetFaults(null, false, 10));
    }

    [Fact]
    public void Fault_is_logged_once_however_many_times_it_is_read()
    {
        FaultTracker tracker = NewServoTracker();

        Assert.True(tracker.Observe(Fault(4), T0));
        Assert.False(tracker.Observe(Fault(4), T0.AddSeconds(1)));
        Assert.False(tracker.Observe(Fault(4), T0.AddSeconds(2)));

        FaultRecord fault = Assert.Single(_store.GetFaults(null, false, 10));
        Assert.Equal("F004 Overcurrent", fault.FaultLabel);
        Assert.Equal("SD-100 servo drive (simulated)", fault.DeviceName);
        Assert.Equal(T0, fault.RaisedAtUtc);
        Assert.Null(fault.ClearedAtUtc);
    }

    [Fact]
    public void Clearing_closes_the_fault_with_the_time_it_was_seen_to_clear()
    {
        FaultTracker tracker = NewServoTracker();
        tracker.Observe(Fault(4), T0);

        Assert.True(tracker.Observe(Fault(0), T0.AddSeconds(9)));

        Assert.Equal(T0.AddSeconds(9), Assert.Single(_store.GetFaults(null, false, 10)).ClearedAtUtc);
    }

    [Fact]
    public void Same_fault_again_after_clearing_is_a_new_record()
    {
        FaultTracker tracker = NewServoTracker();
        tracker.Observe(Fault(4), T0);
        tracker.Observe(Fault(0), T0.AddSeconds(1));
        tracker.Observe(Fault(4), T0.AddSeconds(2));

        Assert.Equal(2, _store.GetFaults(null, false, 10).Count);
    }

    [Fact]
    public void Changing_directly_to_another_fault_closes_the_first()
    {
        FaultTracker tracker = NewServoTracker();
        tracker.Observe(Fault(4), T0);
        tracker.Observe(Fault(2), T0.AddSeconds(1));

        IReadOnlyList<FaultRecord> faults = _store.GetFaults(null, false, 10);
        Assert.Equal(["F002 Overheating", "F004 Overcurrent"], faults.Select(f => f.FaultLabel));
        Assert.Null(faults[0].ClearedAtUtc);
        Assert.NotNull(faults[1].ClearedAtUtc);
    }

    [Fact]
    public void Code_with_no_label_is_still_logged()
    {
        NewServoTracker().Observe(Fault(77), T0);

        Assert.Equal("Unknown fault 77", Assert.Single(_store.GetFaults(null, false, 10)).FaultLabel);
    }

    [Fact]
    public void Fault_still_there_after_reconnecting_is_not_logged_twice()
    {
        NewServoTracker().Observe(Fault(4), T0);

        NewServoTracker().Observe(Fault(4), T0.AddMinutes(5));

        Assert.Single(_store.GetFaults(null, false, 10));
    }

    [Fact]
    public void Fault_that_cleared_while_disconnected_closes_on_reconnecting()
    {
        NewServoTracker().Observe(Fault(4), T0);

        NewServoTracker().Observe(Fault(0), T0.AddMinutes(5));

        Assert.Equal(T0.AddMinutes(5), Assert.Single(_store.GetFaults(null, false, 10)).ClearedAtUtc);
    }

    [Fact]
    public void Same_device_type_at_another_address_is_tracked_separately()
    {
        NewServoTracker().Observe(Fault(4), T0);

        new FaultTracker(_store, TestPlugins.Servo, "127.0.0.1:9999").Observe(Fault(4), T0);

        Assert.Equal(2, _store.GetFaults(null, true, 10).Count);
    }

    [Fact]
    public void Clock_moving_backward_does_not_lose_the_record()
    {
        FaultTracker tracker = NewServoTracker();
        tracker.Observe(Fault(4), T0);

        tracker.Observe(Fault(0), T0.AddHours(-1));

        Assert.Equal(T0, Assert.Single(_store.GetFaults(null, false, 10)).ClearedAtUtc);
    }

    [Fact]
    public void Remote_io_watchdog_is_logged_through_its_own_plugin_data()
    {
        var tracker = new FaultTracker(_store, TestPlugins.RemoteIo, "127.0.0.1:1503");

        tracker.Observe(new Dictionary<string, double> { ["status"] = 1 }, T0);

        FaultRecord fault = Assert.Single(_store.GetFaults(null, false, 10));
        Assert.Equal("Watchdog tripped", fault.FaultLabel);
        Assert.Equal("sample.io.sr8", fault.DeviceType);
    }

    [Fact]
    public void Missing_value_is_ignored_rather_than_read_as_no_fault()
    {
        FaultTracker tracker = NewServoTracker();
        tracker.Observe(Fault(4), T0);

        Assert.False(tracker.Observe(new Dictionary<string, double>(), T0.AddSeconds(1)));

        Assert.Null(Assert.Single(_store.GetFaults(null, false, 10)).ClearedAtUtc);
    }
}
