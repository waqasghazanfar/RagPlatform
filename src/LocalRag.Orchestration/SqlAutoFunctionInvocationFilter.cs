using LocalRag.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;

namespace LocalRag.Orchestration;

internal sealed class SqlAutoFunctionInvocationFilter : IAutoFunctionInvocationFilter
{
    internal const int MaximumFunctionInvocationRounds = 3;

    private readonly ILogger<SqlAutoFunctionInvocationFilter> _logger;

    public SqlAutoFunctionInvocationFilter(ILogger<SqlAutoFunctionInvocationFilter> logger) => _logger = logger;

    public async Task OnAutoFunctionInvocationAsync(
        AutoFunctionInvocationContext context,
        Func<AutoFunctionInvocationContext, Task> next)
    {
        using var activity = LocalRagTelemetry.ActivitySource.StartActivity("sql.tool");
        activity?.SetTag("sql.function", context.Function.Name);
        var argumentNames = context.Arguments is { } arguments
            ? string.Join(", ", arguments.Keys.OrderBy(name => name, StringComparer.Ordinal))
            : "<none>";
        _logger.LogInformation(
            "Invoking SQL function {PluginName}.{FunctionName} with arguments {ArgumentNames} in round {RequestSequenceIndex}.",
            context.Function.PluginName,
            context.Function.Name,
            argumentNames,
            context.RequestSequenceIndex);

        if (ShouldTerminate(context.RequestSequenceIndex))
        {
            context.Terminate = true;
            _logger.LogWarning(
                "Stopping automatic SQL function invocation after {MaximumRounds} rounds.",
                MaximumFunctionInvocationRounds);
            return;
        }

        LocalRagTelemetry.RecordSqlToolCall();
        await next(context).ConfigureAwait(false);
    }

    internal static bool ShouldTerminate(int requestSequenceIndex) =>
        requestSequenceIndex >= MaximumFunctionInvocationRounds;
}
