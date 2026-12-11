using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SqlServerMcp;

// MCP clients (Claude Desktop, Claude Code) start this process from their own working
// directory, so load appsettings.json from the folder the exe lives in, not the CWD.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

// stdout carries the MCP protocol, so ALL logging must go to stderr.
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

// Reads the "SqlServer" section of appsettings.json (env vars like SqlServer__Password override it).
builder.Services.AddSingleton(SqlSettings.FromConfiguration(builder.Configuration));
builder.Services.AddSingleton<SqlDatabase>();

builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new() { Name = "sql-server", Version = "1.0.0" };
        o.ServerInstructions =
            "Read-only access to a SQL Server database. Start with list_tables, then " +
            "describe_table before writing queries with run_query. Prefer aggregates " +
            "over pulling raw rows.";
    })
    .WithStdioServerTransport()
    .WithTools<SqlTools>();

await builder.Build().RunAsync();
