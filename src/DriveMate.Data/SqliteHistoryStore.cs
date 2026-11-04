using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DriveMate.Data;

/// <summary>
/// Keeps history in a SQLite file, using plain SQL. Every value reaches SQL as a parameter
/// ($name), never pasted into the text, which is what prevents SQL injection.
/// Each call opens its own connection, so the screen and the local API can use it at the same time.
/// </summary>
public sealed class SqliteHistoryStore : IHistoryStore
{
    // A fixed width and always UTC, so comparing the text gives the same answer as comparing the times.
    private const string TimeFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    private readonly string _connectionString;

    /// <exception cref="HistoryException">The file can't be opened, is damaged, or comes from a newer version.</exception>
    public SqliteHistoryStore(string databasePath)
    {
        DatabasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false, // Holding files open for no benefit would stop them being moved or deleted.
            DefaultTimeout = 5, // Seconds to wait if another connection is busy writing.
        }.ToString();

        try
        {
            string? folder = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new HistoryException($"Couldn't create the folder for {databasePath}: {ex.Message}", ex);
        }

        Run($"open the history database at {databasePath}", connection =>
        {
            // WAL lets readers carry on while something is being written.
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode = WAL;";
            command.ExecuteNonQuery();

            HistorySchema.Upgrade(connection, HistorySchema.Migrations);
            return 0;
        });
    }

    public string DatabasePath { get; }

    public long OpenFault(DeviceIdentity device, int faultCode, string faultLabel, DateTime raisedAtUtc) =>
        Run("record a fault", connection =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO fault_log (device_type, device_name, endpoint, fault_code, fault_label, raised_at_utc)
                VALUES ($type, $name, $endpoint, $code, $label, $raised)
                RETURNING id;
                """;
            AddDevice(command, device);
            command.Parameters.AddWithValue("$code", faultCode);
            command.Parameters.AddWithValue("$label", faultLabel);
            command.Parameters.AddWithValue("$raised", ToText(raisedAtUtc));
            return (long)command.ExecuteScalar()!;
        });

    public void CloseFault(long faultId, DateTime clearedAtUtc) =>
        Run("record that a fault cleared", connection =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                UPDATE fault_log
                SET cleared_at_utc = $cleared
                WHERE id = $id AND cleared_at_utc IS NULL;
                """;
            command.Parameters.AddWithValue("$cleared", ToText(clearedAtUtc));
            command.Parameters.AddWithValue("$id", faultId);
            return command.ExecuteNonQuery();
        });

    public FaultRecord? GetOpenFault(string deviceType, string endpoint) =>
        Run("look up an open fault", connection =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"""
                {FaultColumns}
                WHERE device_type = $type AND endpoint = $endpoint AND cleared_at_utc IS NULL;
                """;
            command.Parameters.AddWithValue("$type", deviceType);
            command.Parameters.AddWithValue("$endpoint", endpoint);
            using SqliteDataReader reader = command.ExecuteReader();
            return reader.Read() ? ReadFault(reader) : null;
        });

    public IReadOnlyList<FaultRecord> GetFaults(string? deviceType, bool activeOnly, int limit) =>
        Run("read the fault log", connection =>
        {
            // Only fixed text is added here. The device type itself still goes in as a parameter.
            var conditions = new List<string>();
            if (deviceType is not null)
            {
                conditions.Add("device_type = $type");
            }

            if (activeOnly)
            {
                conditions.Add("cleared_at_utc IS NULL");
            }

            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"""
                {FaultColumns}
                {Where(conditions)}
                ORDER BY raised_at_utc DESC, id DESC
                LIMIT $limit;
                """;
            if (deviceType is not null)
            {
                command.Parameters.AddWithValue("$type", deviceType);
            }

            command.Parameters.AddWithValue("$limit", limit);

            var faults = new List<FaultRecord>();
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                faults.Add(ReadFault(reader));
            }

            return (IReadOnlyList<FaultRecord>)faults;
        });

    public IReadOnlyList<FaultSummary> GetFaultSummary(string? deviceType) =>
        Run("summarise the fault log", connection =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT device_name,
                       fault_code,
                       fault_label,
                       COUNT(*),
                       COALESCE(SUM((julianday(cleared_at_utc) - julianday(raised_at_utc)) * 86400.0), 0),
                       MAX(raised_at_utc)
                FROM fault_log
                {(deviceType is null ? "" : "WHERE device_type = $type")}
                GROUP BY device_type, device_name, fault_code, fault_label
                ORDER BY COUNT(*) DESC, MAX(raised_at_utc) DESC;
                """;
            if (deviceType is not null)
            {
                command.Parameters.AddWithValue("$type", deviceType);
            }

            var rows = new List<FaultSummary>();
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new FaultSummary(
                    reader.GetString(0),
                    reader.GetInt32(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetDouble(4),
                    FromText(reader.GetString(5))));
            }

            return (IReadOnlyList<FaultSummary>)rows;
        });

    public long RecordSetup(DeviceIdentity device, SetupAction action, string fileName, DateTime occurredAtUtc, IReadOnlyList<SetupValue> values) =>
        Run("record a setup event", connection =>
        {
            // A transaction: the event and all its values are stored together, or not at all.
            using SqliteTransaction transaction = connection.BeginTransaction();

            using SqliteCommand insertEvent = connection.CreateCommand();
            insertEvent.Transaction = transaction;
            insertEvent.CommandText = """
                INSERT INTO setup_event (device_type, device_name, endpoint, action, file_name, occurred_at_utc)
                VALUES ($type, $name, $endpoint, $action, $file, $occurred)
                RETURNING id;
                """;
            AddDevice(insertEvent, device);
            insertEvent.Parameters.AddWithValue("$action", ActionToText(action));
            insertEvent.Parameters.AddWithValue("$file", fileName);
            insertEvent.Parameters.AddWithValue("$occurred", ToText(occurredAtUtc));
            long eventId = (long)insertEvent.ExecuteScalar()!;

            foreach (SetupValue value in values)
            {
                using SqliteCommand insertValue = connection.CreateCommand();
                insertValue.Transaction = transaction;
                insertValue.CommandText = """
                    INSERT INTO setup_event_value (event_id, parameter_id, parameter_name, old_value, new_value, unit)
                    VALUES ($event, $id, $name, $old, $new, $unit);
                    """;
                insertValue.Parameters.AddWithValue("$event", eventId);
                insertValue.Parameters.AddWithValue("$id", value.ParameterId);
                insertValue.Parameters.AddWithValue("$name", value.ParameterName);
                insertValue.Parameters.AddWithValue("$old", value.OldValue is { } old ? old : DBNull.Value);
                insertValue.Parameters.AddWithValue("$new", value.NewValue);
                insertValue.Parameters.AddWithValue("$unit", value.Unit);
                insertValue.ExecuteNonQuery();
            }

            transaction.Commit();
            return eventId;
        });

    public IReadOnlyList<SetupEvent> GetSetups(string? deviceType, int limit) =>
        Run("read the setup history", connection =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"""
                {SetupColumns}
                {(deviceType is null ? "" : "WHERE e.device_type = $type")}
                GROUP BY e.id
                ORDER BY e.occurred_at_utc DESC, e.id DESC
                LIMIT $limit;
                """;
            if (deviceType is not null)
            {
                command.Parameters.AddWithValue("$type", deviceType);
            }

            command.Parameters.AddWithValue("$limit", limit);

            var events = new List<SetupEvent>();
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                events.Add(ReadSetup(reader));
            }

            return (IReadOnlyList<SetupEvent>)events;
        });

    public SetupEventDetail? GetSetup(long eventId) =>
        Run("read a setup event", connection =>
        {
            using SqliteCommand readEvent = connection.CreateCommand();
            readEvent.CommandText = $"""
                {SetupColumns}
                WHERE e.id = $id
                GROUP BY e.id;
                """;
            readEvent.Parameters.AddWithValue("$id", eventId);

            SetupEvent found;
            using (SqliteDataReader reader = readEvent.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }

                found = ReadSetup(reader);
            }

            using SqliteCommand readValues = connection.CreateCommand();
            readValues.CommandText = """
                SELECT parameter_id, parameter_name, old_value, new_value, unit
                FROM setup_event_value
                WHERE event_id = $id
                ORDER BY parameter_name;
                """;
            readValues.Parameters.AddWithValue("$id", eventId);

            var values = new List<SetupValue>();
            using (SqliteDataReader reader = readValues.ExecuteReader())
            {
                while (reader.Read())
                {
                    values.Add(new SetupValue(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.IsDBNull(2) ? null : reader.GetDouble(2),
                        reader.GetDouble(3),
                        reader.GetString(4)));
                }
            }

            return new SetupEventDetail(found, values);
        });

    private const string FaultColumns = """
        SELECT id, device_type, device_name, endpoint, fault_code, fault_label, raised_at_utc, cleared_at_utc
        FROM fault_log
        """;

    // LEFT JOIN keeps events with no value rows. A plain JOIN would silently drop them.
    private const string SetupColumns = """
        SELECT e.id, e.device_type, e.device_name, e.endpoint, e.action, e.file_name, e.occurred_at_utc, COUNT(v.parameter_id)
        FROM setup_event e
        LEFT JOIN setup_event_value v ON v.event_id = e.id
        """;

    private T Run<T>(string action, Func<SqliteConnection, T> work)
    {
        try
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            return work(connection);
        }
        catch (SqliteException ex)
        {
            throw new HistoryException($"Couldn't {action}: {ex.Message}", ex);
        }
    }

    private static string Where(List<string> conditions) =>
        conditions.Count == 0 ? "" : "WHERE " + string.Join(" AND ", conditions);

    private static void AddDevice(SqliteCommand command, DeviceIdentity device)
    {
        command.Parameters.AddWithValue("$type", device.DeviceType);
        command.Parameters.AddWithValue("$name", device.DeviceName);
        command.Parameters.AddWithValue("$endpoint", device.Endpoint);
    }

    private static FaultRecord ReadFault(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetInt32(4),
        reader.GetString(5),
        FromText(reader.GetString(6)),
        reader.IsDBNull(7) ? null : FromText(reader.GetString(7)));

    private static SetupEvent ReadSetup(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        ActionFromText(reader.GetString(4)),
        reader.GetString(5),
        FromText(reader.GetString(6)),
        reader.GetInt32(7));

    private static string ToText(DateTime time) =>
        time.ToUniversalTime().ToString(TimeFormat, CultureInfo.InvariantCulture);

    private static DateTime FromText(string text) =>
        DateTime.ParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static string ActionToText(SetupAction action) => action switch
    {
        SetupAction.Saved => "saved",
        SetupAction.Applied => "applied",
        SetupAction.PartlyApplied => "partly_applied",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown setup action."),
    };

    private static SetupAction ActionFromText(string text) => text switch
    {
        "saved" => SetupAction.Saved,
        "applied" => SetupAction.Applied,
        "partly_applied" => SetupAction.PartlyApplied,
        _ => throw new HistoryException($"The database holds an unknown setup action: {text}"),
    };
}
