using LocalRag.Shared;

namespace LocalRag.Plugins.Sql;

/// <summary>
/// Collects <see cref="Citation"/>s produced by the SQL plugin during a single
/// chat turn. Uses <see cref="AsyncLocal{T}"/> so a singleton instance can safely
/// isolate concurrent requests without sharing state between circuits.
/// </summary>
public sealed class SqlCitationCollector
{
    private readonly AsyncLocal<List<Citation>?> _current = new();

    /// <summary>
    /// Starts a new collection scope and returns the list that citations will be
    /// added to for the duration of the current async flow.
    /// </summary>
    public IReadOnlyList<Citation> Begin()
    {
        var list = new List<Citation>();
        _current.Value = list;
        return list;
    }

    /// <summary>
    /// Re-establishes a scope returned by <see cref="Begin"/> in the current async flow. An async
    /// iterator resumes on its consumer's execution context after every <c>yield return</c>, so
    /// the scope must be re-attached before the plugin can run again.
    /// </summary>
    public void Attach(IReadOnlyList<Citation> scope) =>
        _current.Value = scope as List<Citation>
            ?? throw new ArgumentException("The scope must be one returned by Begin().", nameof(scope));

    public void Add(Citation citation) => _current.Value?.Add(citation);

    /// <summary>Ends the current scope, clearing per-flow state.</summary>
    public void End() => _current.Value = null;
}
