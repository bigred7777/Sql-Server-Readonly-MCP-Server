# SQL Server MCP server (C#, read-only)

An MCP server that lets Claude (or any MCP client) explore and query a SQL Server database **read-only**.

| Tool             | What it does                                               |
| ---------------- | ---------------------------------------------------------- |
| `list_tables`    | Lists tables and views, optionally filtered by schema      |
| `describe_table` | Columns, types, nullability, primary key, foreign keys     |
| `sample_rows`    | First N rows of a table                                    |
| `run_query`      | Runs one read-only `SELECT` / `WITH` query, with a row cap |

Built on the official [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) (`ModelContextProtocol` 2.4) and `Microsoft.Data.SqlClient`, targeting .NET 10.

## Safety layers

1. **Read-only login (the real guarantee).** Give the server a login with only `db_datareader`. Everything else is defense in depth.
2. **Query validation.** One statement, must start with `SELECT` or `WITH`. Write, DDL, `EXEC`, `SELECT INTO`, `OPENROWSET`, `xp_`/`sp_` calls, variables, and `WAITFOR` are rejected. Comments and string literals are stripped first, so `WHERE note = 'delete me'` still works.
3. **Always rolled back.** Every call runs inside a transaction that is rolled back.
4. **Limits.** Row cap (`MaxRows`, default 200), command timeout (`QueryTimeoutSeconds`, default 30s), and `ApplicationIntent=ReadOnly`, which routes to a readable secondary on Always On availability groups.

### Create a read-only login

```sql
CREATE LOGIN mcp_reader WITH PASSWORD = 'use-a-strong-password';
USE YourDatabase;
CREATE USER mcp_reader FOR LOGIN mcp_reader;
ALTER ROLE db_datareader ADD MEMBER mcp_reader;
-- Optional: hide sensitive tables
-- DENY SELECT ON dbo.Salaries TO mcp_reader;
```

## Build

```bash
cd src/SqlServerMcp
dotnet build -c Release
```

Run the validator tests (no database needed):

```bash
dotnet run --project tests/QueryValidator.Tests
```

## Configuration

All settings live in the `SqlServer` section of `src/SqlServerMcp/appsettings.json`. The file is copied next to the exe at build time, and the server reads it from there, so it's found no matter which folder the MCP client launches from.

```json
"SqlServer": {
  "ConnectionString": "",
  "Server": "localhost",
  "Database": "YourDatabase",
  "User": "mcp_reader",
  "Password": "",
  "TrustedConnection": false,
  "Encrypt": true,
  "TrustServerCertificate": true,
  "ConnectTimeoutSeconds": 10,
  "ApplicationName": "sqlserver-mcp",
  "MaxRows": 20000,
  "DefaultQueryRows": 1000,
  "DefaultSampleRows": 50,
  "ListTablesLimit": 5000,
  "QueryTimeoutSeconds": 30
}
```

| Setting                  | Default         | Notes                                                                                                                      |
| ------------------------ | --------------- | -------------------------------------------------------------------------------------------------------------------------- |
| `ConnectionString`       | empty           | Full connection string. If set, the connection and auth settings below it are ignored. Read-only intent is still enforced. |
| `Server`                 |                 | e.g. `localhost`, `host,1433`, `myserver.database.windows.net`                                                             |
| `Database`               |                 |                                                                                                                            |
| `User` / `Password`      |                 | Required unless `TrustedConnection` is `true`                                                                              |
| `TrustedConnection`      | `false`         | `true` for Windows authentication                                                                                          |
| `Encrypt`                | `true`          |                                                                                                                            |
| `TrustServerCertificate` | `false`         | `true` for local/dev servers with self-signed certificates                                                                 |
| `ConnectTimeoutSeconds`  | `10`            |                                                                                                                            |
| `ApplicationName`        | `sqlserver-mcp` | Shows up in SQL Server activity monitor and audit logs                                                                     |
| `MaxRows`                | `200`           | Hard cap on rows from any tool call                                                                                        |
| `DefaultQueryRows`       | `100`           | Rows `run_query` returns when the model doesn't ask for a number                                                           |
| `DefaultSampleRows`      | `5`             | Rows `sample_rows` returns by default                                                                                      |
| `ListTablesLimit`        | `5000`          | Max tables/views from `list_tables`                                                                                        |
| `QueryTimeoutSeconds`    | `30`            | Per-command timeout                                                                                                        |

### Keeping the password out of the file

Any setting can be overridden with an environment variable. Use the section name, two underscores, then the setting name, for example `SqlServer__Password`. That lets you leave `Password` empty in `appsettings.json` and set it in the MCP client config instead (see below).

You can also put machine-specific values in `appsettings.Production.json` next to the exe (it's git-ignored).

## Test with MCP Inspector

```bash
npx @modelcontextprotocol/inspector dotnet run --project src/SqlServerMcp
```

## Connect it to Claude

**Claude Code**

```bash
claude mcp add sqlserver \
  -e SqlServer__Password=... \
  -- dotnet run --project /abs/path/SqlServerMcp/src/SqlServerMcp
```

**Claude Desktop** (`claude_desktop_config.json`). For faster startup, publish first (`dotnet publish -c Release -o out`) and point at the exe. Everything else comes from `out/appsettings.json`:

```json
{
  "mcpServers": {
    "sqlserver": {
      "command": "C:\\path\\to\\SqlServerMcp\\out\\SqlServerMcp.exe",
      "env": {
        "SqlServer__Password": "..."
      }
    }
  }
}
```

## Notes

- **Logging goes to stderr.** stdout carries the MCP protocol, so never `Console.WriteLine` in this process.
- **Errors reach the model on purpose.** Tools throw `McpException` for bad queries, missing tables, and SQL errors, so the model sees the message and can fix its query. Other exceptions are hidden from the client by the SDK.
- **Extending.** Add a method to `SqlTools` with `[McpServerTool]` and a `[Description]`. The description is what the model reads to decide when to call it, so be specific.
- **Remote/HTTP.** To share it with a team, switch to the `ModelContextProtocol.AspNetCore` package and `.WithHttpTransport()`, and put auth in front of it.
