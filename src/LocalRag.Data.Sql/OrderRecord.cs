namespace LocalRag.Data.Sql;

/// <summary>
/// A sales order as exposed to the SQL plugin by a reviewed schema-specific query.
/// </summary>
public sealed record OrderRecord(
    int OrderId,
    string CustomerName,
    DateTime? OrderDate,
    string Status,
    decimal TotalAmount)
{
    public string DateLabel { get; init; } = "date";

    public string TotalLabel { get; init; } = "total";
}
