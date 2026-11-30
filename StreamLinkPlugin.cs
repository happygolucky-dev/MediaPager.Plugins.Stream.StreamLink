using MediaPager.App.PluginContracts;
using MediaPager.Plugins.Stream.StreamLink.Resolution;

namespace MediaPager.Plugins.Stream.StreamLink;

public sealed class StreamLinkPlugin : IStreamProviderPlugin
{
    public const string PluginId = "mediapager.stream.streamlink";
    public const string SourceKey = "stream-link";
    public const string UiPath = "link/index.html";

    private readonly IReadOnlyList<IStreamLinkResolver> _resolvers;

    public StreamLinkPlugin(IPluginPublicHttpBroker publicHttp)
        : this([
            new DirectMediaUrlResolver(),
            new DailymotionResolver(publicHttp),
        ])
    {
    }

    internal StreamLinkPlugin(IReadOnlyList<IStreamLinkResolver> resolvers)
    {
        _resolvers = resolvers;
    }

    public PluginDescriptor Descriptor { get; } = new(
        PluginId,
        "StreamLink",
        "0.1.5",
        "HappyGoLucky Dev",
        "Play supported site links and direct HTTPS media URLs.");

    public StreamProviderMode Mode => StreamProviderMode.Online;

    // The plugin contributes a single custom Link page rather than a catalog tab.
    public IReadOnlyList<MediaKind> SupportedKinds { get; } = [];

    public IReadOnlyList<SourceDescriptor> Sources { get; } =
    [
        new SourceDescriptor(SourceKey, "Link", MediaKind.Movie, Icon: "link", CustomUi: true, UiUrl: UiPath),
    ];

    public Task<Paged<BrowseItem>> BrowseAsync(
        string sourceKey,
        string? query,
        int page,
        CancellationToken cancellationToken) =>
        Task.FromResult(new Paged<BrowseItem>([]));

    public Task<TitleDetails?> GetDetailsAsync(
        string sourceKey,
        string externalId,
        CancellationToken cancellationToken) =>
        Task.FromResult<TitleDetails?>(null);

    public async Task<StreamResult?> ResolveAsync(StreamResolveRequest request, CancellationToken cancellationToken)
    {
        if (!string.Equals(request.SourceKey, SourceKey, StringComparison.OrdinalIgnoreCase) ||
            request.Kind != MediaKind.Movie)
            return null;

        var externalId = NormalizeRouteValue(request.ExternalId);
        if (externalId.Length > 2048 ||
            !Uri.TryCreate(externalId, UriKind.Absolute, out var input) ||
            !string.Equals(input.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(input.Host) ||
            !string.IsNullOrEmpty(input.UserInfo))
        {
            throw CreateError(
                "stream-link.resolve.invalid-url",
                "Enter a valid HTTPS stream or Dailymotion URL without embedded credentials.");
        }

        var resolver = _resolvers.FirstOrDefault(candidate => candidate.CanResolve(input));
        if (resolver is null)
        {
            throw CreateError(
                "stream-link.resolve.unsupported-url",
                "This link type is not supported yet.",
                "Use a public Dailymotion link or a direct HTTPS .m3u8, .mp4, .m4v, .webm, .mov, or audio URL. New site resolvers can be added independently.");
        }

        try
        {
            var resolved = await resolver.ResolveAsync(input, cancellationToken);
            return new StreamResult(resolved.Uri)
            {
                ContentType = resolved.ContentType,
                RequestHeaders = resolved.RequestHeaders,
            };
        }
        catch (StreamLinkResolveException exception)
        {
            throw CreateError(exception.Code, exception.Message, exception.Remediation, exception);
        }
    }

    private static PluginOperationException CreateError(
        string code,
        string message,
        string? remediation = null,
        Exception? innerException = null) =>
        new(new PluginError(code, message, remediation), innerException);

    private static string NormalizeRouteValue(string value)
    {
        var trimmed = value.Trim();
        for (var attempt = 0; attempt < 3 && trimmed.StartsWith("https", StringComparison.OrdinalIgnoreCase); attempt++)
        {
            if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) break;
            var decoded = Uri.UnescapeDataString(trimmed);
            if (string.Equals(decoded, trimmed, StringComparison.Ordinal)) break;
            trimmed = decoded;
        }
        return trimmed;
    }
}
