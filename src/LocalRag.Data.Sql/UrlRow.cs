namespace LocalRag.Data.Sql;

/// <summary>A row's key together with the URL string it references.</summary>
public sealed record UrlRow(string Key, string Url);
