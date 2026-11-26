namespace LocalRag.Data.Sql;

/// <summary>A row's key and the value of a text, HTML or XML column; <c>null</c> when the column is NULL.</summary>
public sealed record TextRow(string Key, string? Text);
