using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;

namespace SqlServerMcp;

public sealed record QueryResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<object?[]> Rows,
    int RowCount,
    bool Truncated,
    string? Note = null);

/// <summary>
/// Opens a connection per call, runs everything inside a transaction that is
/// always rolled back, and converts results to JSON-friendly values.
/// </summary>
public sealed class SqlDatabase(SqlSettings settings, ILogger<SqlDatabase> logger)
{
    public int MaxRows => settings.MaxRows;
    public int DefaultQueryRows => settings.DefaultQueryRows;
    public int DefaultSampleRows => settings.DefaultSampleRows;
    public int ListTablesLimit => settings.ListTablesLimit;

    public int Clamp(int requested) => Math.Clamp(requested, 1, settings.MaxRows);

    public async Task<T> WithReadOnlyAsync<T>(
        Func<SqlConnection, SqlTransaction, Task<T>> work, CancellationToken ct)
    {
        await using var conn = new SqlConnection(settings.ConnectionString);
        try
        {
            await conn.OpenAsync(ct);
        }
        catch (SqlException ex)
        {
            logger.LogError(ex, "Connection failed");
            throw new McpException($"Could not connect to SQL Server: {ex.Message}");
        }

        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            return await work(conn, tx);
        }
        catch (SqlException ex)
        {
            // Surface the DB error text so the model can fix its query.
            throw new McpException($"SQL Server error: {ex.Message}");
        }
        finally
        {
            try { await tx.RollbackAsync(CancellationToken.None); }
            catch (Exception ex) { logger.LogDebug(ex, "Rollback failed (connection may be closed)"); }
        }
    }

    public SqlCommand Command(SqlConnection conn, SqlTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = settings.QueryTimeoutSeconds };
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    public static async Task<QueryResult> ReadAsync(SqlDataReader reader, int limit, CancellationToken ct)
    {
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var rows = new List<object?[]>();
        var truncated = false;

        while (await reader.ReadAsync(ct))
        {
            if (rows.Count == limit) { truncated = true; break; }
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
                row[i] = ToJsonSafe(reader.IsDBNull(i) ? null : reader.GetValue(i));
            rows.Add(row);
        }

        return new QueryResult(columns, rows, rows.Count, truncated);
    }

    public static object? ToJsonSafe(object? value) => value switch
    {
        null => null,
        string or bool or int or long or short or byte or double or float => value,
        decimal d => d,
        DateTime dt => dt.ToString("O"),
        DateTimeOffset dto => dto.ToString("O"),
        TimeSpan ts => ts.ToString("c"),
        Guid g => g.ToString(),
        byte[] bytes => $"<binary {bytes.Length} bytes>",
        _ => value.ToString(),
    };

    public static string QuoteIdent(string name) => "[" + name.Replace("]", "]]") + "]";
}
