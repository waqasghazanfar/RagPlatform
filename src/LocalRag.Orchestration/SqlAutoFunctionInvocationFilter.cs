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
        var argumentNames = string.Join(", ", context.Arguments.Keys.OrderBy(name => name, StringComparer.Ordinal));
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

        await next(context).ConfigureAwait(false);
    }

    internal static bool ShouldTerminate(int requestSequenceIndex) =>
        requestSequenceIndex >= MaximumFunctionInvocationRounds;
}
