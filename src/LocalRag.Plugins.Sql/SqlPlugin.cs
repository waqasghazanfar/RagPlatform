using System.ComponentModel;
using System.Globalization;
using System;
using LocalRag.Data.Sql;
using LocalRag.Shared;
using Microsoft.SemanticKernel;

namespace LocalRag.Plugins.Sql;

/// <summary>
/// Semantic Kernel plugin exposing bounded, parameterized SQL lookups as
/// <c>[KernelFunction]</c>s. The LLM routes structured questions to these
/// functions via SK function-calling; each invocation records a
/// <see cref="Citation"/> of type <see cref="CitationSourceType.SqlRow"/>.
/// </summary>
public sealed class SqlPlugin
{
    public const string PluginName = "Sql";

    private readonly ISqlRepository _repository;
    private readonly SqlCitationCollector _citations;

    public SqlPlugin(ISqlRepository repository, SqlCitationCollector citations)
    {
        _repository = repository;
        _citations = citations;
    }

    [KernelFunction("GetOrderById")]
    [Description("Gets a single order by its numeric order id. Accepts ASCII or Arabic-Indic digits. Use when the user asks about a specific order, e.g. 'what is the status of order 123?'.")]
    public async Task<string> GetOrderByIdAsync(string orderId, CancellationToken cancellationToken = default)
    {
        var parsedOrderId = ParseOrderId(orderId);
        var order = await _repository.GetOrderByIdAsync(parsedOrderId, cancellationToken).ConfigureAwait(false);

        if (order is null)
        {
            return $"No order found with id {parsedOrderId}.";
        }

        _citations.Add(ToCitation(order));

        return $"Order #{order.OrderId}: customer '{order.CustomerName}', " +
               $"{order.DateLabel} {FormatDate(order)}, status '{order.Status}', " +
               $"{order.TotalLabel} {FormatTotal(order)}.";
    }

    [KernelFunction("SearchOrdersByCustomer")]
    [Description("Searches orders by customer name (partial match). Use when the user asks about a customer's orders.")]
    public async Task<string> SearchOrdersByCustomerAsync(string customerName, CancellationToken cancellationToken = default)
    {
        var orders = await _repository.SearchOrdersByCustomerAsync(customerName, cancellationToken).ConfigureAwait(false);

        if (orders.Count == 0)
        {
            return $"No orders found for customer '{customerName}'.";
        }

        foreach (var order in orders)
        {
            _citations.Add(ToCitation(order));
        }

        return string.Join("\n", orders.Select(order =>
            $"Order #{order.OrderId}: status '{order.Status}', " +
            $"{order.DateLabel} {FormatDate(order)}, {order.TotalLabel} {FormatTotal(order)}."));
    }

    // Tool results must not depend on the server's culture: a currency format would claim the server's
    // currency (the database stores none) and some cultures default to non-Gregorian calendars.
    private static string FormatDate(OrderRecord order) =>
        order.OrderDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "not recorded";

    private static string FormatTotal(OrderRecord order) =>
        order.TotalAmount.ToString("N2", CultureInfo.InvariantCulture);

    private static int ParseOrderId(string value)
    {
        var normalized = ArabicIndicDigitNormalizer.ToAscii(value);
        if (!int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out var orderId))
        {
            throw new ArgumentException("The order id must be an integer written with ASCII or Arabic-Indic digits.", nameof(value));
        }

        return orderId;
    }

    private static Citation ToCitation(OrderRecord order) => new()
    {
        SourceType = CitationSourceType.SqlRow,
        Label = $"Order #{order.OrderId}",
        Reference = order.OrderId.ToString(CultureInfo.InvariantCulture),
    };
}
