namespace LocalRag.Data.Sql;

/// <summary>
/// A sales order as exposed to the SQL plugin: the bounded, reviewed schema surface (Phase 5).
/// Currently read from the AdventureWorks sample schema (<c>Sales.SalesOrderHeader</c>), the test
/// database until the real schema is supplied; adjust the query, not this shape, when it is.
/// </summary>
public sealed record OrderRecord(
    int OrderId,
    string CustomerName,
    DateTime OrderDate,
    string Status,
    decimal TotalAmount);
