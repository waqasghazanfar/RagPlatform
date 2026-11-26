using System.Text.RegularExpressions;
using LocalRag.Shared;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Validates file sources and file-link mappings at startup, so a misconfigured base URL, a missing secret or a
/// mapping bound to an unknown source fails fast instead of on every record. Mappings saved on the Admin page are
/// checked when they are processed.
/// </summary>
public sealed partial class IngestionOptionsValidator : IValidateOptions<IngestionOptions>
{
    public ValidateOptionsResult Validate(string? name, IngestionOptions options)
    {
        var errors = new List<string>();
        if (options.MaxFileBytes is < 1 or > IngestionOptions.MaximumFileBytes)
        {
            errors.Add($"Ingestion:MaxFileBytes must be between 1 and {IngestionOptions.MaximumFileBytes}.");
        }

        if (options.FileDownloadTimeout <= TimeSpan.Zero || options.FileDownloadTimeout > TimeSpan.FromHours(1))
        {
            errors.Add("Ingestion:FileDownloadTimeout must be positive and at most one hour.");
        }

        if (options.FileMissingDeleteAfter is < 1 or > 10)
        {
            errors.Add("Ingestion:FileMissingDeleteAfter must be between 1 and 10.");
        }

        foreach (var (id, source) in options.FileSources)
        {
            ValidateFileSource(id, source, errors);
        }

        foreach (var mapping in options.Sources)
        {
            if (mapping.ContentKind == IngestionContentKind.SqlRecord)
            {
                try
                {
                    mapping.GetRecordReadColumns();
                    foreach (var binding in mapping.RecordFileColumns)
                    {
                        if (!options.FileSources.ContainsKey(binding.FileSource))
                        {
                            errors.Add($"Mapping '{mapping.TableName}' file column '{binding.Column}' refers to an unknown file source.");
                        }
                    }
                }
                catch (InvalidOperationException exception)
                {
                    errors.Add($"Mapping '{mapping.TableName}': {exception.Message}");
                }
            }
            else if (mapping.RecordFileColumns.Count > 0)
            {
                errors.Add($"Mapping '{mapping.TableName}' sets record file columns, which only SqlRecord mappings use.");
            }

            if (mapping.ContentKind == IngestionContentKind.FileLink)
            {
                if (string.IsNullOrWhiteSpace(mapping.FileSource) || !options.FileSources.ContainsKey(mapping.FileSource))
                {
                    errors.Add($"Mapping '{mapping.TableName}' is a FileLink mapping; set FileSource to one of the Ingestion:FileSources ids.");
                }
            }
            else if (!string.IsNullOrWhiteSpace(mapping.FileSource))
            {
                errors.Add($"Mapping '{mapping.TableName}' sets FileSource, which only FileLink mappings use.");
            }
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static void ValidateFileSource(string id, FileSourceOptions source, List<string> errors)
    {
        var prefix = $"Ingestion:FileSources:{id}";
        if (string.IsNullOrWhiteSpace(id))
        {
            errors.Add("Ingestion:FileSources ids must not be empty.");
            return;
        }

        if (!FileLinkResolver.TryParseBaseUrl(source.BaseUrl, out var baseUrl, out var baseUrlError))
        {
            errors.Add($"{prefix}:{baseUrlError}");
            return;
        }

        foreach (var host in source.AllowedHosts)
        {
            if (Uri.CheckHostName(host?.Trim()) == UriHostNameType.Unknown)
            {
                errors.Add($"{prefix}:AllowedHosts entries must be host names without a scheme or path ('{host}').");
            }
        }

        if (source.AllowedHosts.Length > 0 &&
            !source.AllowedHosts.Any(host => string.Equals(host?.Trim(), baseUrl.Host, StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add($"{prefix}:AllowedHosts must include the BaseUrl host '{baseUrl.Host}'.");
        }

        var auth = source.Auth;
        if (auth.Mode != FileSourceAuthMode.None && baseUrl.Scheme != Uri.UriSchemeHttps)
        {
            errors.Add($"{prefix}:Auth:Mode {auth.Mode} requires an HTTPS BaseUrl, so credentials are never sent in clear text.");
        }

        switch (auth.Mode)
        {
            case FileSourceAuthMode.Basic:
                if (string.IsNullOrWhiteSpace(auth.UserName) || auth.UserName.Contains(':'))
                {
                    errors.Add($"{prefix}:Auth:UserName is required for Basic authentication and must not contain ':'.");
                }

                ValidateSecret(prefix, "Password", auth.Password, auth.PasswordFile, errors);
                break;
            case FileSourceAuthMode.Header:
                if (string.IsNullOrWhiteSpace(auth.HeaderName) || !HeaderToken().IsMatch(auth.HeaderName.Trim()))
                {
                    errors.Add($"{prefix}:Auth:HeaderName must be a valid HTTP header name.");
                }

                ValidateSecret(prefix, "HeaderValue", auth.HeaderValue, auth.HeaderValueFile, errors);
                break;
        }
    }

    private static void ValidateSecret(string prefix, string name, string? value, string? file, List<string> errors)
    {
        var hasValue = !string.IsNullOrEmpty(value);
        var hasFile = !string.IsNullOrWhiteSpace(file);
        if (hasValue == hasFile)
        {
            errors.Add($"{prefix}:Auth: set exactly one of {name} and {name}File.");
        }
        else if (hasFile && !File.Exists(file))
        {
            errors.Add($"{prefix}:Auth:{name}File does not exist.");
        }
    }

    [GeneratedRegex("^[!#$%&'*+.^_`|~0-9A-Za-z-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderToken();
}
