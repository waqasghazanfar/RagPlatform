namespace LocalRag.Data.Sql;

/// <summary>
/// Bounded, reviewed, parameterized SQL queries for structured lookups.
/// Deliberately NOT free-form Text-to-SQL: only these specific, read-only
/// methods are exposed to the LLM (see solution-design.md rationale).
/// </summary>
public interface ISqlRepository
{
    /// <summary>Returns a single order by id, or <c>null</c> if not found.</summary>
    Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default);

    /// <summary>Returns orders whose customer name contains the given text.</summary>
    Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
        string customerName,
        CancellationToken cancellationToken = default);
}
