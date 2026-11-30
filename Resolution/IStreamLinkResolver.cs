namespace MediaPager.Plugins.Stream.StreamLink.Resolution;

internal sealed record ResolvedMedia(
    Uri Uri,
    string? ContentType = null,
    IReadOnlyDictionary<string, string>? RequestHeaders = null);

/// <summary>One independently replaceable resolver for a family of user-supplied links.</summary>
internal interface IStreamLinkResolver
{
    bool CanResolve(Uri input);

    Task<ResolvedMedia> ResolveAsync(Uri input, CancellationToken cancellationToken);
}

internal sealed class StreamLinkResolveException(
    string code,
    string message,
    string? remediation = null,
    Exception? innerException = null) : Exception(message, innerException)
{
    public string Code { get; } = code;
    public string? Remediation { get; } = remediation;
}
