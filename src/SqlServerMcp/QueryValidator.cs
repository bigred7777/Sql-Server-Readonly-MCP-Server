using System.Text.RegularExpressions;

namespace SqlServerMcp;

/// <summary>
/// Rejects anything that isn't a single read-only SELECT / WITH query.
/// This is a second line of defense. The real guarantee is a read-only database login.
/// </summary>
public static partial class QueryValidator
{
    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE",
        "DROP", "ALTER", "CREATE", "RENAME",
        "GRANT", "REVOKE", "DENY",
        "EXEC", "EXECUTE", "SP_EXECUTESQL",
        "INTO",            // blocks SELECT ... INTO new_table
        "OPENROWSET", "OPENQUERY", "OPENDATASOURCE", "BULK",
        "BACKUP", "RESTORE", "DBCC", "KILL", "SHUTDOWN", "RECONFIGURE",
        "WAITFOR", "USE", "DECLARE", "SET",
    };

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)] private static partial Regex BlockComment();
    [GeneratedRegex(@"--[^\n]*")] private static partial Regex LineComment();
    [GeneratedRegex(@"N?'(?:[^']|'')*'")] private static partial Regex StringLiteral();
    [GeneratedRegex(@"\[(?:[^\]]|\]\])*\]")] private static partial Regex BracketIdent();
    [GeneratedRegex(@"""(?:[^""]|"""")*""")] private static partial Regex QuotedIdent();
    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*")] private static partial Regex Word();
    [GeneratedRegex(@"\b(xp|sp)_\w+", RegexOptions.IgnoreCase)] private static partial Regex SystemProc();

    /// <summary>Returns the query to run, or throws <see cref="QueryRejectedException"/>.</summary>
    public static string Validate(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            throw new QueryRejectedException("Query is empty.");

        var cleaned = BlockComment().Replace(sql, " ");
        cleaned = LineComment().Replace(cleaned, " ");
        cleaned = StringLiteral().Replace(cleaned, "''");
        cleaned = BracketIdent().Replace(cleaned, "[x]");
        cleaned = QuotedIdent().Replace(cleaned, "\"x\"");
        cleaned = cleaned.Trim().TrimEnd(';').Trim();

        if (cleaned.Contains(';'))
            throw new QueryRejectedException("Only one statement is allowed (remove extra ';').");

        var first = cleaned.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (!first.Equals("SELECT", StringComparison.OrdinalIgnoreCase) &&
            !first.Equals("WITH", StringComparison.OrdinalIgnoreCase))
            throw new QueryRejectedException("Only SELECT queries (optionally starting with WITH) are allowed.");

        var bad = Word().Matches(cleaned)
            .Select(m => m.Value.ToUpperInvariant())
            .Where(Forbidden.Contains)
            .Distinct()
            .Order()
            .ToList();
        if (bad.Count > 0)
            throw new QueryRejectedException($"Query contains disallowed keyword(s): {string.Join(", ", bad)}.");

        if (SystemProc().IsMatch(cleaned))
            throw new QueryRejectedException("Calling system stored procedures is not allowed.");

        return sql.Trim().TrimEnd(';');
    }
}

public sealed class QueryRejectedException(string message) : Exception(message);
