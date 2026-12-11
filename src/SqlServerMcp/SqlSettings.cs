using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace SqlServerMcp;

/// <summary>
/// The "SqlServer" section of appsettings.json. Any value can be overridden by an
/// environment variable using a double underscore, e.g. SqlServer__Password.
/// </summary>
public sealed class SqlServerOptions
{
    public const string SectionName = "SqlServer";

    // --- Connection ------------------------------------------------------
    /// <summary>Full connection string. If set, Server/Database/auth settings are ignored.</summary>
    public string? ConnectionString { get; set; }
    public string? Server { get; set; }
    public string? Database { get; set; }
    public string? User { get; set; }
    public string? Password { get; set; }
    /// <summary>Use Windows authentication instead of User/Password.</summary>
    public bool TrustedConnection { get; set; }
    public bool Encrypt { get; set; } = true;
    public bool TrustServerCertificate { get; set; }
    public int ConnectTimeoutSeconds { get; set; } = 10;
    public string ApplicationName { get; set; } = "sqlserver-mcp";

    // --- Limits ----------------------------------------------------------
    /// <summary>Hard cap on rows returned by any tool call.</summary>
    public int MaxRows { get; set; } = 200;
    /// <summary>Rows returned by run_query when the model doesn't ask for a number.</summary>
    public int DefaultQueryRows { get; set; } = 100;
    /// <summary>Rows returned by sample_rows when the model doesn't ask for a number.</summary>
    public int DefaultSampleRows { get; set; } = 5;
    /// <summary>Maximum tables/views returned by list_tables.</summary>
    public int ListTablesLimit { get; set; } = 5000;
    public int QueryTimeoutSeconds { get; set; } = 30;
}

/// <summary>Validated settings used at runtime.</summary>
public sealed record SqlSettings(
    string ConnectionString,
    int MaxRows,
    int DefaultQueryRows,
    int DefaultSampleRows,
    int ListTablesLimit,
    int QueryTimeoutSeconds)
{
    public static SqlSettings FromConfiguration(IConfiguration config)
    {
        var o = config.GetSection(SqlServerOptions.SectionName).Get<SqlServerOptions>()
            ?? throw new InvalidOperationException(
                $"Missing \"{SqlServerOptions.SectionName}\" section in appsettings.json.");

        SqlConnectionStringBuilder csb;
        if (!string.IsNullOrWhiteSpace(o.ConnectionString))
        {
            csb = new SqlConnectionStringBuilder(o.ConnectionString);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(o.Server) || string.IsNullOrWhiteSpace(o.Database))
                throw new InvalidOperationException(
                    "Set SqlServer:ConnectionString, or SqlServer:Server and SqlServer:Database in appsettings.json.");

            csb = new SqlConnectionStringBuilder
            {
                DataSource = o.Server,
                InitialCatalog = o.Database,
                Encrypt = o.Encrypt,
                TrustServerCertificate = o.TrustServerCertificate,
            };

            if (o.TrustedConnection)
            {
                csb.IntegratedSecurity = true; // Windows auth
            }
            else
            {
                if (string.IsNullOrWhiteSpace(o.User) || string.IsNullOrEmpty(o.Password))
                    throw new InvalidOperationException(
                        "Set SqlServer:User and SqlServer:Password, or SqlServer:TrustedConnection = true.");
                csb.UserID = o.User;
                csb.Password = o.Password;
            }
        }

        // Always applied, even with a full connection string.
        csb.ApplicationIntent = ApplicationIntent.ReadOnly;
        csb.ApplicationName = o.ApplicationName;
        csb.ConnectTimeout = Math.Max(1, o.ConnectTimeoutSeconds);

        var maxRows = Math.Max(1, o.MaxRows);
        return new SqlSettings(
            csb.ConnectionString,
            maxRows,
            Math.Clamp(o.DefaultQueryRows, 1, maxRows),
            Math.Clamp(o.DefaultSampleRows, 1, maxRows),
            Math.Max(1, o.ListTablesLimit),
            Math.Max(1, o.QueryTimeoutSeconds));
    }
}
