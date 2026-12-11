using SqlServerMcp;

string[] allowed =
[
    "SELECT * FROM dbo.Orders",
    "select top 10 id, name from customers where name = 'O''Brien';",
    "WITH x AS (SELECT 1 AS a) SELECT a FROM x",
    "SELECT [Update], [Delete] FROM dbo.AuditLog",
    "SELECT * FROM t WHERE note = 'please DELETE me; now'",
    "-- DROP TABLE x\nSELECT 1",
    "SELECT COUNT(*) FROM sales.Orders GROUP BY CustomerId",
];

string[] rejected =
[
    "",
    "DELETE FROM dbo.Orders",
    "UPDATE t SET a = 1",
    "SELECT 1; DROP TABLE t",
    "SELECT * INTO newtable FROM t",
    "EXEC sp_who",
    "SELECT * FROM OPENROWSET('SQLNCLI', 'x', 'SELECT 1')",
    "WITH x AS (SELECT 1 a) DELETE FROM t",
    "SELECT 1 /* ; */ ; TRUNCATE TABLE t",
    "SELECT * FROM master..xp_cmdshell",
    "DECLARE @a int; SELECT @a",
    "SELECT 1 WAITFOR DELAY '00:00:10'",
];

var failures = 0;
foreach (var sql in allowed)
{
    try { QueryValidator.Validate(sql); }
    catch (QueryRejectedException ex) { failures++; Console.WriteLine($"FAIL (should allow): {sql} -> {ex.Message}"); }
}
foreach (var sql in rejected)
{
    try { QueryValidator.Validate(sql); failures++; Console.WriteLine($"FAIL (should reject): {sql}"); }
    catch (QueryRejectedException) { }
}

Console.WriteLine(failures == 0
    ? $"All {allowed.Length + rejected.Length} validator tests passed."
    : $"{failures} test(s) failed.");
return failures == 0 ? 0 : 1;
