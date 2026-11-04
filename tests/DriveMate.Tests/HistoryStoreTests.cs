using DriveMate.Data;
using Microsoft.Data.Sqlite;

namespace DriveMate.Tests;

public sealed class HistoryStoreTests : IDisposable
{
    private static readonly DeviceIdentity Device = new("type.a", "Device A", "127.0.0.1:1502");
    private static readonly DeviceIdentity OtherDevice = new("type.b", "Device B", "127.0.0.1:1503");
    private static readonly DateTime T0 = new(2026, 11, 4, 10, 0, 0, DateTimeKind.Utc);

    private readonly string _folder = Directory.CreateTempSubdirectory("drivemate-history-").FullName;

    private string DbPath => Path.Combine(_folder, "history.db");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private SqliteConnection OpenRaw()
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false, ForeignKeys = true }.ToString());
        connection.Open();
        return connection;
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    [Fact]
    public void New_database_ends_up_at_the_latest_version()
    {
        _ = new SqliteHistoryStore(DbPath);

        using SqliteConnection connection = OpenRaw();
        Assert.Equal(HistorySchema.Migrations.Count, HistorySchema.GetVersion(connection));
    }

    [Fact]
    public void Opening_an_existing_database_keeps_its_data()
    {
        new SqliteHistoryStore(DbPath).OpenFault(Device, 4, "F004", T0);

        var reopened = new SqliteHistoryStore(DbPath);

        Assert.Single(reopened.GetFaults(null, false, 10));
    }

    [Fact]
    public void Upgrade_applies_only_the_missing_steps_and_keeps_data()
    {
        using SqliteConnection connection = OpenRaw();
        HistorySchema.Upgrade(connection, ["CREATE TABLE t (a INTEGER); INSERT INTO t VALUES (7);"]);

        HistorySchema.Upgrade(connection,
        [
            "CREATE TABLE t (a INTEGER); INSERT INTO t VALUES (7);", // If this re-ran it would fail: t exists.
            "ALTER TABLE t ADD COLUMN b INTEGER DEFAULT 9;",
        ]);

        Assert.Equal(2, HistorySchema.GetVersion(connection));
        Assert.Equal(7L, Scalar(connection, "SELECT a FROM t;"));
        Assert.Equal(9L, Scalar(connection, "SELECT b FROM t;"));
    }

    [Fact]
    public void Failed_step_changes_nothing_and_leaves_the_version_alone()
    {
        using SqliteConnection connection = OpenRaw();
        HistorySchema.Upgrade(connection, ["CREATE TABLE t (a INTEGER);"]);

        Assert.ThrowsAny<SqliteException>(() => HistorySchema.Upgrade(connection,
        [
            "CREATE TABLE t (a INTEGER);",
            "INSERT INTO t VALUES (1); THIS IS NOT SQL;",
        ]));

        Assert.Equal(1, HistorySchema.GetVersion(connection));
        Assert.Equal(0L, Scalar(connection, "SELECT COUNT(*) FROM t;"));
    }

    [Fact]
    public void Database_from_a_newer_version_is_refused()
    {
        using (SqliteConnection connection = OpenRaw())
        {
            Scalar(connection, "PRAGMA user_version = 99;");
        }

        var error = Assert.Throws<HistoryException>(() => new SqliteHistoryStore(DbPath));

        Assert.Contains("99", error.Message);
    }

    [Fact]
    public void Damaged_file_gives_a_clear_error()
    {
        File.WriteAllText(DbPath, new string('x', 5000));

        var error = Assert.Throws<HistoryException>(() => new SqliteHistoryStore(DbPath));

        Assert.Contains(DbPath, error.Message);
    }

    [Fact]
    public void Fault_opens_closes_and_keeps_its_times_exactly()
    {
        var store = new SqliteHistoryStore(DbPath);
        DateTime raised = T0.AddMilliseconds(123);

        long id = store.OpenFault(Device, 4, "F004 Overcurrent", raised);
        Assert.Equal(id, store.GetOpenFault(Device.DeviceType, Device.Endpoint)?.Id);

        store.CloseFault(id, raised.AddSeconds(5));

        Assert.Null(store.GetOpenFault(Device.DeviceType, Device.Endpoint));
        FaultRecord fault = Assert.Single(store.GetFaults(null, false, 10));
        Assert.Equal(4, fault.FaultCode);
        Assert.Equal("F004 Overcurrent", fault.FaultLabel);
        Assert.Equal(raised, fault.RaisedAtUtc);
        Assert.Equal(DateTimeKind.Utc, fault.RaisedAtUtc.Kind);
        Assert.Equal(raised.AddSeconds(5), fault.ClearedAtUtc);
    }

    [Fact]
    public void Times_from_other_time_zones_are_stored_as_utc()
    {
        var store = new SqliteHistoryStore(DbPath);

        store.OpenFault(Device, 4, "F004", T0.ToLocalTime());

        Assert.Equal(T0, store.GetFaults(null, false, 1)[0].RaisedAtUtc);
    }

    [Fact]
    public void Database_refuses_a_second_open_fault_for_the_same_device()
    {
        var store = new SqliteHistoryStore(DbPath);
        store.OpenFault(Device, 4, "F004", T0);

        Assert.Throws<HistoryException>(() => store.OpenFault(Device, 2, "F002", T0));
        store.OpenFault(OtherDevice, 2, "F002", T0); // A different device is fine.
    }

    [Fact]
    public void Database_refuses_a_fault_code_of_zero()
    {
        Assert.Throws<HistoryException>(() => new SqliteHistoryStore(DbPath).OpenFault(Device, 0, "None", T0));
    }

    [Fact]
    public void Database_refuses_a_fault_that_clears_before_it_was_raised()
    {
        var store = new SqliteHistoryStore(DbPath);
        long id = store.OpenFault(Device, 4, "F004", T0);

        Assert.Throws<HistoryException>(() => store.CloseFault(id, T0.AddSeconds(-1)));
    }

    [Fact]
    public void Faults_can_be_filtered_and_come_newest_first()
    {
        var store = new SqliteHistoryStore(DbPath);
        store.CloseFault(store.OpenFault(Device, 4, "first", T0), T0.AddSeconds(1));
        store.OpenFault(Device, 2, "second", T0.AddMinutes(1));
        store.OpenFault(OtherDevice, 1, "other", T0.AddMinutes(2));

        Assert.Equal(["other", "second", "first"], store.GetFaults(null, false, 10).Select(f => f.FaultLabel));
        Assert.Equal(["second", "first"], store.GetFaults("type.a", false, 10).Select(f => f.FaultLabel));
        Assert.Equal(["other", "second"], store.GetFaults(null, true, 10).Select(f => f.FaultLabel));
        Assert.Equal(["second"], store.GetFaults("type.a", true, 10).Select(f => f.FaultLabel));
        Assert.Equal(["other"], store.GetFaults(null, false, 1).Select(f => f.FaultLabel));
    }

    [Fact]
    public void Summary_counts_each_fault_and_adds_up_cleared_time()
    {
        var store = new SqliteHistoryStore(DbPath);
        store.CloseFault(store.OpenFault(Device, 4, "F004", T0), T0.AddSeconds(10));
        store.CloseFault(store.OpenFault(Device, 4, "F004", T0.AddMinutes(1)), T0.AddMinutes(1).AddSeconds(5));
        store.OpenFault(Device, 4, "F004", T0.AddMinutes(2)); // Open, so it counts but adds no time.
        store.CloseFault(store.OpenFault(OtherDevice, 1, "Watchdog", T0), T0.AddSeconds(1));

        IReadOnlyList<FaultSummary> summary = store.GetFaultSummary(null);

        Assert.Equal(["F004", "Watchdog"], summary.Select(s => s.FaultLabel));
        Assert.Equal(3, summary[0].Count);
        Assert.Equal(15, summary[0].TotalClearedSeconds, precision: 1);
        Assert.Equal(T0.AddMinutes(2), summary[0].LastRaisedAtUtc);
        Assert.Equal(["Watchdog"], store.GetFaultSummary("type.b").Select(s => s.FaultLabel));
    }

    [Fact]
    public void Setup_event_keeps_all_its_values()
    {
        var store = new SqliteHistoryStore(DbPath);

        long id = store.RecordSetup(Device, SetupAction.Applied, "setup.json", T0,
        [
            new SetupValue("limit", "Current limit", 15, 7.5, "A"),
            new SetupValue("accel", "Acceleration time", 2000, 800, "ms"),
        ]);

        SetupEventDetail detail = store.GetSetup(id)!;
        Assert.Equal(SetupAction.Applied, detail.Event.Action);
        Assert.Equal("setup.json", detail.Event.FileName);
        Assert.Equal(2, detail.Event.ValueCount);
        Assert.Equal(["accel", "limit"], detail.Values.Select(v => v.ParameterId));
        Assert.Equal(15, detail.Values.Single(v => v.ParameterId == "limit").OldValue);
        Assert.Equal(7.5, detail.Values.Single(v => v.ParameterId == "limit").NewValue);
    }

    [Fact]
    public void Saved_setup_has_no_old_values()
    {
        var store = new SqliteHistoryStore(DbPath);

        long id = store.RecordSetup(Device, SetupAction.Saved, "s.json", T0, [new SetupValue("limit", "Limit", null, 7.5, "A")]);

        Assert.Null(store.GetSetup(id)!.Values[0].OldValue);
    }

    [Fact]
    public void Setup_event_with_no_values_still_appears()
    {
        var store = new SqliteHistoryStore(DbPath);

        // A partial apply can fail on its very first write, and the attempt should still be on record.
        store.RecordSetup(Device, SetupAction.PartlyApplied, "s.json", T0, []);

        SetupEvent setup = Assert.Single(store.GetSetups(null, 10));
        Assert.Equal(SetupAction.PartlyApplied, setup.Action);
        Assert.Equal(0, setup.ValueCount);
    }

    [Fact]
    public void Setup_event_is_stored_whole_or_not_at_all()
    {
        var store = new SqliteHistoryStore(DbPath);

        // The second value repeats a parameter, which breaks the primary key partway through.
        Assert.Throws<HistoryException>(() => store.RecordSetup(Device, SetupAction.Applied, "s.json", T0,
        [
            new SetupValue("limit", "Limit", 1, 2, "A"),
            new SetupValue("limit", "Limit", 3, 4, "A"),
        ]));

        Assert.Empty(store.GetSetups(null, 10));
    }

    [Fact]
    public void Deleting_an_event_deletes_its_values()
    {
        var store = new SqliteHistoryStore(DbPath);
        long id = store.RecordSetup(Device, SetupAction.Saved, "s.json", T0, [new SetupValue("a", "A", null, 1, "")]);

        using SqliteConnection connection = OpenRaw();
        Scalar(connection, $"DELETE FROM setup_event WHERE id = {id};");

        Assert.Equal(0L, Scalar(connection, "SELECT COUNT(*) FROM setup_event_value;"));
    }

    [Fact]
    public void Setups_can_be_filtered_and_come_newest_first()
    {
        var store = new SqliteHistoryStore(DbPath);
        store.RecordSetup(Device, SetupAction.Saved, "first.json", T0, []);
        store.RecordSetup(OtherDevice, SetupAction.Saved, "other.json", T0.AddMinutes(1), []);
        store.RecordSetup(Device, SetupAction.Applied, "second.json", T0.AddMinutes(2), []);

        Assert.Equal(["second.json", "other.json", "first.json"], store.GetSetups(null, 10).Select(s => s.FileName));
        Assert.Equal(["second.json", "first.json"], store.GetSetups("type.a", 10).Select(s => s.FileName));
        Assert.Equal(["second.json"], store.GetSetups(null, 1).Select(s => s.FileName));
    }

    [Fact]
    public void Unknown_setup_id_gives_null()
    {
        Assert.Null(new SqliteHistoryStore(DbPath).GetSetup(12345));
    }

    [Fact]
    public void Text_that_looks_like_sql_is_treated_as_plain_text()
    {
        var store = new SqliteHistoryStore(DbPath);
        const string attack = "x'; DROP TABLE fault_log; --";
        store.OpenFault(new DeviceIdentity(attack, attack, attack), 4, attack, T0);

        Assert.Equal(attack, Assert.Single(store.GetFaults(attack, false, 10)).FaultLabel);
        Assert.Empty(store.GetFaults("nothing' OR '1'='1", false, 10));
        Assert.Single(store.GetFaults(null, false, 10)); // The table is still there.
    }

    [Fact]
    public void Looking_up_one_devices_faults_uses_the_index()
    {
        _ = new SqliteHistoryStore(DbPath);
        using SqliteConnection connection = OpenRaw();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN SELECT * FROM fault_log WHERE device_type = 'a' ORDER BY raised_at_utc DESC;";
        using SqliteDataReader reader = command.ExecuteReader();

        Assert.True(reader.Read());
        Assert.Contains("ix_fault_log_device_time", reader.GetString(3));
    }

    [Fact]
    public async Task Reading_and_writing_at_the_same_time_works()
    {
        var store = new SqliteHistoryStore(DbPath);

        Task writer = Task.Run(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                store.RecordSetup(Device, SetupAction.Saved, $"{i}.json", T0.AddSeconds(i), [new SetupValue("a", "A", null, i, "")]);
            }
        }, TestContext.Current.CancellationToken);
        Task reader = Task.Run(() =>
        {
            for (int i = 0; i < 200; i++)
            {
                store.GetSetups(null, 10);
            }
        }, TestContext.Current.CancellationToken);

        await Task.WhenAll(writer, reader);

        Assert.Equal(50, store.GetSetups(null, 1000).Count);
    }
}
