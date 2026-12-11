using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace SqlServerMcp;

[McpServerToolType]
public sealed class SqlTools(SqlDatabase db)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static string ToJson(object value) => JsonSerializer.Serialize(value, Json);

    // ------------------------------------------------------------------
    [McpServerTool(Name = "list_tables", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List tables and views in the database. Use this first to discover what data exists. " +
                 "Returns schema, name, and type (BASE TABLE or VIEW).")]
    public Task<string> ListTables(
        [Description("Optional schema to filter by, e.g. 'dbo' or 'sales'.")] string? schema = null,
        CancellationToken ct = default) =>
        db.WithReadOnlyAsync(async (conn, tx) =>
        {
            await using var cmd = db.Command(conn, tx, """
                SELECT TABLE_SCHEMA, TABLE_NAME, TABLE_TYPE
                FROM INFORMATION_SCHEMA.TABLES
                WHERE (@schema IS NULL OR TABLE_SCHEMA = @schema)
                ORDER BY TABLE_SCHEMA, TABLE_NAME
                """, ("@schema", schema));
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            return ToJson(await SqlDatabase.ReadAsync(reader, db.ListTablesLimit, ct));
        }, ct);

    // ------------------------------------------------------------------
    [McpServerTool(Name = "describe_table", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Describe a table: columns (name, type, nullable, default), primary key, and foreign keys. " +
                 "Call this before writing a query so you use real column names and know how tables join.")]
    public Task<string> DescribeTable(
        [Description("Table name, without schema.")] string table,
        [Description("Schema name. Defaults to 'dbo'.")] string schema = "dbo",
        CancellationToken ct = default) =>
        db.WithReadOnlyAsync(async (conn, tx) =>
        {
            var columns = new List<object>();
            await using (var cmd = db.Command(conn, tx, """
                SELECT COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH,
                       NUMERIC_PRECISION, NUMERIC_SCALE, IS_NULLABLE, COLUMN_DEFAULT
                FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = @schema AND TABLE_NAME = @table
                ORDER BY ORDINAL_POSITION
                """, ("@schema", schema), ("@table", table)))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                while (await r.ReadAsync(ct))
                {
                    var type = r.GetString(1);
                    if (!r.IsDBNull(2))
                    {
                        var len = r.GetInt32(2);
                        type += len == -1 ? "(max)" : $"({len})";
                    }
                    else if (type is "decimal" or "numeric" && !r.IsDBNull(3))
                    {
                        type += $"({r.GetByte(3)},{r.GetInt32(4)})";
                    }

                    columns.Add(new
                    {
                        name = r.GetString(0),
                        type,
                        nullable = r.GetString(5) == "YES",
                        @default = r.IsDBNull(6) ? null : r.GetString(6),
                    });
                }
            }

            if (columns.Count == 0)
                throw new McpException($"Table {schema}.{table} not found. Use list_tables to see available tables.");

            var primaryKey = new List<string>();
            await using (var cmd = db.Command(conn, tx, """
                SELECT kcu.COLUMN_NAME
                FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS tc
                JOIN INFORMATION_SCHEMA.KEY_COLUMN_USAGE kcu
                  ON tc.CONSTRAINT_NAME = kcu.CONSTRAINT_NAME
                 AND tc.TABLE_SCHEMA = kcu.TABLE_SCHEMA
                WHERE tc.CONSTRAINT_TYPE = 'PRIMARY KEY'
                  AND tc.TABLE_SCHEMA = @schema AND tc.TABLE_NAME = @table
                ORDER BY kcu.ORDINAL_POSITION
                """, ("@schema", schema), ("@table", table)))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                while (await r.ReadAsync(ct)) primaryKey.Add(r.GetString(0));
            }

            var foreignKeys = new List<object>();
            await using (var cmd = db.Command(conn, tx, """
                SELECT c.name, rs.name, rt.name, rc.name
                FROM sys.foreign_key_columns fkc
                JOIN sys.tables  t  ON fkc.parent_object_id = t.object_id
                JOIN sys.schemas s  ON t.schema_id = s.schema_id
                JOIN sys.columns c  ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
                JOIN sys.tables  rt ON fkc.referenced_object_id = rt.object_id
                JOIN sys.schemas rs ON rt.schema_id = rs.schema_id
                JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
                WHERE s.name = @schema AND t.name = @table
                """, ("@schema", schema), ("@table", table)))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                while (await r.ReadAsync(ct))
                    foreignKeys.Add(new { column = r.GetString(0), references = $"{r.GetString(1)}.{r.GetString(2)}.{r.GetString(3)}" });
            }

            return ToJson(new { table = $"{schema}.{table}", columns, primaryKey, foreignKeys });
        }, ct);

    // ------------------------------------------------------------------
    [McpServerTool(Name = "sample_rows", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Return the first few rows of a table to see what the data looks like (formats, typical values, nulls).")]
    public Task<string> SampleRows(
        [Description("Table name, without schema.")] string table,
        [Description("Schema name. Defaults to 'dbo'.")] string schema = "dbo",
        [Description("Number of rows. Omit to use the server default.")] int? limit = null,
        CancellationToken ct = default) =>
        db.WithReadOnlyAsync(async (conn, tx) =>
        {
            await using (var check = db.Command(conn, tx,
                "SELECT 1 FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = @schema AND TABLE_NAME = @table",
                ("@schema", schema), ("@table", table)))
            {
                if (await check.ExecuteScalarAsync(ct) is null)
                    throw new McpException($"Table {schema}.{table} not found.");
            }

            var n = db.Clamp(limit ?? db.DefaultSampleRows);
            // Identifiers can't be parameters; the table was verified above and is bracket-quoted.
            await using var cmd = db.Command(conn, tx,
                $"SELECT TOP ({n}) * FROM {SqlDatabase.QuoteIdent(schema)}.{SqlDatabase.QuoteIdent(table)}");
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            return ToJson(await SqlDatabase.ReadAsync(reader, n, ct));
        }, ct);

    // ------------------------------------------------------------------
    [McpServerTool(Name = "run_query", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Run a single read-only T-SQL query and return the results.
        Rules: exactly one statement starting with SELECT or WITH; no INSERT/UPDATE/DELETE/DDL/EXEC,
        no SELECT ... INTO, no variables. Results are capped at max_rows; if "truncated" is true,
        add WHERE filters, TOP, or aggregation. Prefer aggregates (COUNT, SUM, GROUP BY) over raw rows.
        Use describe_table first to get exact column names.
        """)]
    public Task<string> RunQuery(
        [Description("The T-SQL SELECT query to run.")] string sql,
        [Description("Maximum rows to return. Omit to use the server default; the server enforces an upper limit.")] int? maxRows = null,
        CancellationToken ct = default)
    {
        string query;
        try
        {
            query = QueryValidator.Validate(sql);
        }
        catch (QueryRejectedException ex)
        {
            throw new McpException(ex.Message); // McpException text is shown to the model
        }

        var n = db.Clamp(maxRows ?? db.DefaultQueryRows);
        return db.WithReadOnlyAsync(async (conn, tx) =>
        {
            await using var cmd = db.Command(conn, tx, query);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (reader.FieldCount == 0)
                throw new McpException("Query returned no result set.");

            var result = await SqlDatabase.ReadAsync(reader, n, ct);
            if (result.Truncated)
                result = result with
                {
                    Note = $"Only the first {n} rows are shown. Add WHERE filters, TOP, or aggregation to narrow the result."
                };
            return ToJson(result);
        }, ct);
    }
}
