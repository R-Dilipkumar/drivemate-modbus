using Microsoft.Data.Sqlite;

namespace DriveMate.Data;

/// <summary>
/// The database layout, as numbered steps. A database file remembers how many steps it has had
/// (in user_version), so an older file gets only the steps it missed and keeps its data.
/// To change the layout, add a new step at the end. Never edit one that has been released.
/// </summary>
public static class HistorySchema
{
    public static readonly IReadOnlyList<string> Migrations =
    [
        // Step 1: the first layout.
        """
        CREATE TABLE fault_log (
            id             INTEGER PRIMARY KEY,
            device_type    TEXT    NOT NULL,
            device_name    TEXT    NOT NULL,
            endpoint       TEXT    NOT NULL,
            fault_code     INTEGER NOT NULL CHECK (fault_code <> 0),
            fault_label    TEXT    NOT NULL,
            raised_at_utc  TEXT    NOT NULL,
            cleared_at_utc TEXT,
            CHECK (cleared_at_utc IS NULL OR cleared_at_utc >= raised_at_utc)
        );

        -- Finds one device's faults, newest first, without reading the whole table.
        CREATE INDEX ix_fault_log_device_time ON fault_log (device_type, raised_at_utc DESC);

        -- The database itself guarantees a device can't have two faults open at once.
        CREATE UNIQUE INDEX ux_fault_log_one_open ON fault_log (device_type, endpoint)
            WHERE cleared_at_utc IS NULL;

        CREATE TABLE setup_event (
            id              INTEGER PRIMARY KEY,
            device_type     TEXT NOT NULL,
            device_name     TEXT NOT NULL,
            endpoint        TEXT NOT NULL,
            action          TEXT NOT NULL CHECK (action IN ('saved', 'applied', 'partly_applied')),
            file_name       TEXT NOT NULL,
            occurred_at_utc TEXT NOT NULL
        );

        CREATE INDEX ix_setup_event_device_time ON setup_event (device_type, occurred_at_utc DESC);

        -- One row per setting in an event. Deleting an event deletes its rows too.
        CREATE TABLE setup_event_value (
            event_id       INTEGER NOT NULL REFERENCES setup_event (id) ON DELETE CASCADE,
            parameter_id   TEXT    NOT NULL,
            parameter_name TEXT    NOT NULL,
            old_value      REAL,
            new_value      REAL    NOT NULL,
            unit           TEXT    NOT NULL,
            PRIMARY KEY (event_id, parameter_id)
        );
        """,
    ];

    /// <summary>Applies any missing steps, each one fully or not at all.</summary>
    /// <exception cref="HistoryException">The file comes from a newer version of DriveMate.</exception>
    public static void Upgrade(SqliteConnection connection, IReadOnlyList<string> migrations)
    {
        int currentVersion = GetVersion(connection);
        if (currentVersion > migrations.Count)
        {
            throw new HistoryException(
                $"This history database is version {currentVersion}, but this version of DriveMate only understands up to {migrations.Count}.");
        }

        for (int step = currentVersion; step < migrations.Count; step++)
        {
            using SqliteTransaction transaction = connection.BeginTransaction();
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;

            // user_version can't take a parameter, but step is a number from this loop, not outside text.
            command.CommandText = $"{migrations[step]}\nPRAGMA user_version = {step + 1};";
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public static int GetVersion(SqliteConnection connection)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar());
    }
}
