using MediaPager.App.PluginContracts;
using MediaPager.Plugins.Stream.StreamLink;
using MediaPager.Plugins.Stream.StreamLink.Resolution;
using Xunit;

namespace MediaPager.Plugins.Stream.StreamLink.Tests;

public sealed class StreamLinkPluginTests
{
    [Fact]
    public void DeclaresTheCustomLinkSourceAndUsesCommunityIdentity()
    {
        var plugin = new StreamLinkPlugin([]);

        Assert.Equal("HappyGoLucky Dev", plugin.Descriptor.Author);
        Assert.Equal("mediapager.stream.streamlink", plugin.Descriptor.Id);
        Assert.Empty(plugin.SupportedKinds);
        var source = Assert.Single(plugin.Sources);
        Assert.Equal("Link", source.Name);
        Assert.Equal("stream-link", source.Key);
        Assert.True(source.CustomUi);
        Assert.Equal("link/index.html", source.UiUrl);
    }

    [Fact]
    public async Task ResolvesViaTheFirstMatchingAdapterAndReturnsItsPlaybackMetadata()
    {
        var expected = new ResolvedMedia(
            new Uri("https://cdn.example/media/master.m3u8"),
            "application/vnd.apple.mpegurl",
            new Dictionary<string, string> { ["Referer"] = "https://www.dailymotion.com/" });
        var adapter = new StubResolver(_ => true, expected);
        var plugin = new StreamLinkPlugin([adapter]);

        var result = await plugin.ResolveAsync(
            new StreamResolveRequest(
                StreamLinkPlugin.SourceKey,
                "https://www.dailymotion.com/video/x123456",
                MediaKind.Movie),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(expected.Uri, result.UpstreamUri);
        Assert.Equal(expected.ContentType, result.ContentType);
        Assert.Same(expected.RequestHeaders, result.RequestHeaders);
        Assert.Equal(1, adapter.Calls);
    }

    [Theory]
    [InlineData("https%3A%2F%2Fwww.dailymotion.com%2Fvideo%2Fxbze5i6")]
    [InlineData("https:%2F%2Fwww.dailymotion.com%2Fvideo%2Fxbze5i6")]
    [InlineData("https%253A%252F%252Fwww.dailymotion.com%252Fvideo%252Fxbze5i6")]
    public async Task DecodesAnHttpsUrlThatArrivesPercentEncodedFromTheResolveRoute(string routeValue)
    {
        var expected = new ResolvedMedia(new Uri("https://cdn.example/video.mp4"), "video/mp4");
        var adapter = new StubResolver(
            uri => uri.Host.Equals("www.dailymotion.com", StringComparison.OrdinalIgnoreCase),
            expected);
        var plugin = new StreamLinkPlugin([adapter]);

        var result = await plugin.ResolveAsync(
            new StreamResolveRequest(
                StreamLinkPlugin.SourceKey,
                routeValue,
                MediaKind.Movie),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("https://cdn.example/video.mp4", result.UpstreamUri.AbsoluteUri);
        Assert.Equal("https://www.dailymotion.com/video/xbze5i6", adapter.LastInput?.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://www.dailymotion.com/video/x123456", true)]
    [InlineData("https://dailymotion.com/video/x123456", true)]
    [InlineData("https://dai.ly/x123456", true)]
    [InlineData("https://notdailymotion.com/video/x123456", false)]
    [InlineData("https://dailymotion.com.attacker.example/video/x123456", false)]
    public void DailymotionAdapterMatchesOnlyDailymotionHosts(string input, bool expected)
    {
        var adapter = new DailymotionResolver(new NoNetworkBroker());

        Assert.Equal(expected, adapter.CanResolve(new Uri(input)));
    }

    [Fact]
    public async Task DailymotionAdapterSelectsTheBestProgressiveQualityFromMetadata()
    {
        const string json = """
            {
              "qualities": {
                "360": [{ "type": "video/mp4", "url": "https://cdn.example/360.mp4" }],
                "720": [{ "type": "video/mp4", "url": "https://cdn.example/720.mp4?signature=temporary" }],
                "1080": [{ "type": "application/x-mpegURL", "url": "https://cdn.example/master.m3u8" }]
              }
            }
            """;
        var broker = new StubPublicHttpBroker(json);
        var adapter = new DailymotionResolver(broker);

        var result = await adapter.ResolveAsync(
            new Uri("https://www.dailymotion.com/video/x123456"),
            CancellationToken.None);

        Assert.Equal("https://www.dailymotion.com/player/metadata/video/x123456", broker.RequestedUri?.AbsoluteUri);
        Assert.Equal("https://cdn.example/720.mp4?signature=temporary", result.Uri.AbsoluteUri);
        Assert.Equal("video/mp4", result.ContentType);
        Assert.Equal("https://www.dailymotion.com/video/x123456", result.RequestHeaders?["Referer"]);
        Assert.Equal("https://www.dailymotion.com", result.RequestHeaders?["Origin"]);
        Assert.StartsWith("Mozilla/5.0", result.RequestHeaders?["User-Agent"]);
    }

    [Fact]
    public async Task DailymotionAdapterFallsBackToAdaptivePlaylistWhenNoProgressiveFormatExists()
    {
        const string json = """
            {
              "qualities": {
                "auto": [{ "type": "application/x-mpegURL", "url": "https://cdn.example/master.m3u8" }]
              }
            }
            """;
        var adapter = new DailymotionResolver(new StubPublicHttpBroker(json));

        var result = await adapter.ResolveAsync(
            new Uri("https://dai.ly/x123456"),
            CancellationToken.None);

        Assert.Equal("https://cdn.example/master.m3u8", result.Uri.AbsoluteUri);
        Assert.Equal("application/vnd.apple.mpegurl", result.ContentType);
    }

    [Fact]
    public async Task DailymotionAdapterRejectsDrmProtectedItems()
    {
        var adapter = new DailymotionResolver(new StubPublicHttpBroker("""{"has_drm":true}"""));

        var error = await Assert.ThrowsAsync<StreamLinkResolveException>(() => adapter.ResolveAsync(
            new Uri("https://www.dailymotion.com/video/x123456"),
            CancellationToken.None));

        Assert.Equal("stream-link.resolve.drm-unsupported", error.Code);
    }

    [Fact]
    public async Task DailymotionAdapterExplainsWhenTheUpstreamSaysTheVideoWasDeleted()
    {
        const string json = """
            {
              "error": {
                "title": "Content deleted.",
                "message": "This video is no longer available because it has been deleted.",
                "code": "DM002",
                "status_code": "410"
              }
            }
            """;
        var adapter = new DailymotionResolver(new StubPublicHttpBroker(json));

        var error = await Assert.ThrowsAsync<StreamLinkResolveException>(() => adapter.ResolveAsync(
            new Uri("https://www.dailymotion.com/video/xbze5i6"),
            CancellationToken.None));

        Assert.Equal("stream-link.resolve.video-removed", error.Code);
        Assert.Contains("deleted", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NoPlayableFormatErrorReportsMetadataShapeWithoutLeakingTheMediaUrl()
    {
        const string json = """
            {
              "qualities": {
                "auto": [{ "type": "video/mp4", "url": "http://private-cdn.example/secret.m3u8?token=redacted" }]
              }
            }
            """;
        var adapter = new DailymotionResolver(new StubPublicHttpBroker(json));

        var error = await Assert.ThrowsAsync<StreamLinkResolveException>(() => adapter.ResolveAsync(
            new Uri("https://www.dailymotion.com/video/x123456"),
            CancellationToken.None));

        Assert.Contains("qualities=[auto]", error.Message);
        Assert.Contains("types=[video/mp4]", error.Message);
        Assert.Contains("rejectedUrls=1", error.Message);
        Assert.DoesNotContain("private-cdn.example", error.Message);
        Assert.DoesNotContain("token=redacted", error.Message);
    }

    [Theory]
    [InlineData("https://cdn.example/live/master.m3u8", "application/vnd.apple.mpegurl")]
    [InlineData("https://cdn.example/video/movie.mp4?token=abc", "video/mp4")]
    [InlineData("https://cdn.example/audio/track.m4a", "audio/mp4")]
    public async Task DirectMediaAdapterAcceptsKnownHttpsMediaTypes(string input, string contentType)
    {
        var adapter = new DirectMediaUrlResolver();
        var uri = new Uri(input);

        Assert.True(adapter.CanResolve(uri));
        var result = await adapter.ResolveAsync(uri, CancellationToken.None);
        Assert.Equal(uri, result.Uri);
        Assert.Equal(contentType, result.ContentType);
    }

    [Fact]
    public void DirectMediaAdapterDoesNotHandleWebPagesOrHttpLinks()
    {
        var adapter = new DirectMediaUrlResolver();

        Assert.False(adapter.CanResolve(new Uri("https://example.com/watch/123")));
        Assert.False(adapter.CanResolve(new Uri("http://cdn.example/movie.mp4")));
    }

    private sealed class StubResolver(Func<Uri, bool> predicate, ResolvedMedia result) : IStreamLinkResolver
    {
        public int Calls { get; private set; }
        public Uri? LastInput { get; private set; }

        public bool CanResolve(Uri input) => predicate(input);

        public Task<ResolvedMedia> ResolveAsync(Uri input, CancellationToken cancellationToken)
        {
            Calls++;
            LastInput = input;
            return Task.FromResult(result);
        }
    }

    private sealed class NoNetworkBroker : IPluginPublicHttpBroker
    {
        public Task<PluginPublicHttpResponse> GetAsync(Uri uri, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The test only checks resolver URL matching.");
    }

    private sealed class StubPublicHttpBroker(string json, Uri? finalUri = null) : IPluginPublicHttpBroker
    {
        private readonly byte[] _content = System.Text.Encoding.UTF8.GetBytes(json);

        public Uri? RequestedUri { get; private set; }

        public Task<PluginPublicHttpResponse> GetAsync(Uri uri, CancellationToken cancellationToken = default)
        {
            RequestedUri = uri;
            return Task.FromResult(new PluginPublicHttpResponse(
                _content,
                "application/json",
                finalUri ?? uri));
        }
    }
}
