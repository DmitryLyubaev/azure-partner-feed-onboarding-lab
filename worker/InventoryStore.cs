using Microsoft.Data.Sqlite;

namespace Feed.Worker;

public sealed class InventoryStore
{
    private readonly string connectionString;

    public InventoryStore(string path)
    {
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 10 }.ToString();
        using var connection = Open();
        using var create = connection.CreateCommand();
        create.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS warehouse_map (
              warehouse_code TEXT PRIMARY KEY,
              destination TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS deliveries (
              tracking_id TEXT PRIMARY KEY,
              warehouse_code TEXT NOT NULL,
              sku TEXT NOT NULL,
              delta INTEGER NOT NULL,
              handled_count INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS applied_updates (
              tracking_id TEXT PRIMARY KEY,
              destination TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS stock (
              destination TEXT NOT NULL,
              sku TEXT NOT NULL,
              quantity INTEGER NOT NULL,
              PRIMARY KEY (destination, sku)
            );
            """;
        create.ExecuteNonQuery();
    }

    internal void Map(string code, string destination)
    {
        using var connection = Open();
        using var insert = Command(connection, null, """
            INSERT INTO warehouse_map (warehouse_code, destination) VALUES ($code, $destination)
            ON CONFLICT (warehouse_code) DO UPDATE SET destination = excluded.destination
            """, ("$code", code), ("$destination", destination));
        insert.ExecuteNonQuery();
    }

    internal UpdateOutcome Handle(InventoryUpdate update)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var delivery = Command(connection, transaction, """
            INSERT INTO deliveries (tracking_id, warehouse_code, sku, delta, handled_count)
            VALUES ($id, $code, $sku, $delta, 1)
            ON CONFLICT (tracking_id) DO UPDATE SET handled_count = deliveries.handled_count + 1
            WHERE deliveries.warehouse_code = excluded.warehouse_code
              AND deliveries.sku = excluded.sku AND deliveries.delta = excluded.delta
            """, ("$id", update.TrackingId), ("$code", update.WarehouseCode), ("$sku", update.Sku), ("$delta", update.Delta));
        if (delivery.ExecuteNonQuery() == 0) return UpdateOutcome.ConflictingTrackingId;

        using var mapping = Command(connection, transaction,
            "SELECT destination FROM warehouse_map WHERE warehouse_code = $code", ("$code", update.WarehouseCode));
        if (mapping.ExecuteScalar() is not string destination)
        {
            transaction.Commit();
            return UpdateOutcome.MissingMapping;
        }

        using var apply = Command(connection, transaction, """
            INSERT INTO applied_updates (tracking_id, destination) VALUES ($id, $destination)
            ON CONFLICT (tracking_id) DO NOTHING
            """, ("$id", update.TrackingId), ("$destination", destination));
        if (apply.ExecuteNonQuery() != 0)
        {
            using var change = Command(connection, transaction, """
                INSERT INTO stock (destination, sku, quantity) VALUES ($destination, $sku, $delta)
                ON CONFLICT (destination, sku) DO UPDATE SET quantity = stock.quantity + excluded.quantity
                """, ("$destination", destination), ("$sku", update.Sku), ("$delta", update.Delta));
            change.ExecuteNonQuery();
        }
        transaction.Commit();
        return UpdateOutcome.Complete;
    }

    internal InventoryState? Status(string trackingId)
    {
        using var connection = Open();
        using var query = Command(connection, null, """
            SELECT d.tracking_id, COALESCE(a.destination, m.destination), COALESCE(s.quantity, 0),
                   CASE WHEN a.tracking_id IS NULL THEN 0 ELSE 1 END, d.handled_count
            FROM deliveries d
            LEFT JOIN warehouse_map m ON m.warehouse_code = d.warehouse_code
            LEFT JOIN applied_updates a ON a.tracking_id = d.tracking_id
            LEFT JOIN stock s ON s.sku = d.sku AND s.destination = COALESCE(a.destination, m.destination)
            WHERE d.tracking_id = $id
            """, ("$id", trackingId));
        using var row = query.ExecuteReader();
        if (!row.Read()) return null;
        return new InventoryState(row.GetString(0), row.IsDBNull(1) ? null : row.GetString(1),
            row.GetInt64(2), row.GetInt32(3), row.GetInt32(4));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction,
        string sql, params (string Key, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (key, value) in parameters) command.Parameters.AddWithValue(key, value);
        return command;
    }
}

internal enum UpdateOutcome { Complete, MissingMapping, ConflictingTrackingId }
internal sealed record InventoryState(string TrackingId, string? Destination, long Stock, int AppliedUpdateCount, int HandledCount);
