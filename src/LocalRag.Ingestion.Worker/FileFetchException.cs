namespace LocalRag.Ingestion.Worker;

/// <summary>Why a linked file could not be fetched (development plan RF.5); reported first in the error text.</summary>
public enum FileFetchFailureReason
{
    /// <summary>The stored link cannot be resolved to an allowed URL under the file source.</summary>
    InvalidLink,

    /// <summary>The server answered 404 or 410.</summary>
    FileNotFound,

    /// <summary>The server answered 401 or 403: the credentials are missing, wrong or not authorised.</summary>
    AccessDenied,

    /// <summary>The server redirected to a login page or answered with HTML where a file was expected.</summary>
    LoginPage,

    /// <summary>A redirect left the allowed hosts, downgraded an authenticated request to HTTP, or there were too many.</summary>
    RedirectRejected,

    /// <summary>The file exceeds <c>Ingestion:MaxFileBytes</c>.</summary>
    TooLarge,

    /// <summary>Any other client error status.</summary>
    HttpError,

    /// <summary>A 5xx, 408 or 429 response, a timeout or a network error; the work item is retried.</summary>
    Unavailable,
}

public sealed class FileFetchException : Exception
{
    public FileFetchException(FileFetchFailureReason reason, string message, Exception? innerException = null)
        : base($"{reason}: {message}", innerException)
    {
        Reason = reason;
    }

    public FileFetchFailureReason Reason { get; }

    public bool IsTransient => Reason == FileFetchFailureReason.Unavailable;
}
