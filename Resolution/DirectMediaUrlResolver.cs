namespace MediaPager.Plugins.Stream.StreamLink.Resolution;

internal sealed class DirectMediaUrlResolver : IStreamLinkResolver
{
    private static readonly IReadOnlyDictionary<string, string> ContentTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".m3u8"] = "application/vnd.apple.mpegurl",
            [".mp4"] = "video/mp4",
            [".m4v"] = "video/mp4",
            [".webm"] = "video/webm",
            [".mov"] = "video/quicktime",
            [".mp3"] = "audio/mpeg",
            [".m4a"] = "audio/mp4",
            [".aac"] = "audio/aac",
            [".ogg"] = "audio/ogg",
            [".opus"] = "audio/opus",
        };

    public bool CanResolve(Uri input) =>
        input.IsAbsoluteUri &&
        string.Equals(input.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        ContentTypes.ContainsKey(Path.GetExtension(input.AbsolutePath));

    public Task<ResolvedMedia> ResolveAsync(Uri input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(input.AbsolutePath);
        return Task.FromResult(new ResolvedMedia(input, ContentTypes[extension]));
    }
}
