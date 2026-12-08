namespace StreamHub.Models;

public sealed record HDFullMatch(
    string Title, string Url, string? ImageUrl, string RawLanguages, string MediaType, string? Year);

public enum HDFullFailure
{
    Disabled, DomainDiscovery, Cloudflare, Http, Connection, Timeout, Credentials, Session, SessionExpired, SessionUnconfirmed, Verification, Parse, InvalidSource, NotFound
}

public sealed class HDFullException : Exception
{
    public HDFullException(HDFullFailure failure, string message, Exception? inner = null)
        : base(message, inner) => Failure = failure;

    public HDFullFailure Failure { get; }
}

public enum HDFullVersionKind { Direct, Embed, Unavailable }

public sealed record HDFullVersion(
    HDFullVersionKind Kind, Uri? Url, string? Provider, string? Language, string? Subtitles, string? Quality,
    string? Error = null);

public sealed record HDFullPlayback(Uri Page, IReadOnlyList<HDFullVersion> Versions, string? Diagnostic = null, string? DiagnosticReport = null);

public sealed record HDFullAccountStatus(string Username, string Host, bool Connected, string? Message = null);
