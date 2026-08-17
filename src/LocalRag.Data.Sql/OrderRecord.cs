namespace LocalRag.Data.Sql;

/// <summary>
/// A single row from the <c>Orders</c> table. This is the bounded, reviewed
/// schema surface exposed to the SQL plugin (Phase 5). Adjust columns to match
/// the real database schema once it is known (see solution-design.md open items).
/// </summary>
public sealed record OrderRecord(
    int OrderId,
    string CustomerName,
    DateTime OrderDate,
    string Status,
    decimal TotalAmount);
