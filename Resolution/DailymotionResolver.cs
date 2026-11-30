// C# adaptation of VLC's share/lua/playlist/dailymotion.lua resolver logic.
// Original VLC script copyright (C) 2007-2020 VideoLAN; see LICENSE.
// Adapted and modified by HappyGoLucky Dev, 2026.
// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Text.Json;
using MediaPager.App.PluginContracts;

namespace MediaPager.Plugins.Stream.StreamLink.Resolution;

/// <summary>
/// Dailymotion adapter based on the public player metadata endpoint used by
/// VLC's share/lua/playlist/dailymotion.lua resolver.
/// </summary>
internal sealed class DailymotionResolver(IPluginPublicHttpBroker publicHttp) : IStreamLinkResolver
{
    private const int MaximumMetadataBytes = 2 * 1024 * 1024;
    private const string MetadataEndpoint = "https://www.dailymotion.com/player/metadata/video/";
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36";

    public bool CanResolve(Uri input) => TryGetVideoId(input, out _);

    public async Task<ResolvedMedia> ResolveAsync(Uri input, CancellationToken cancellationToken)
    {
        if (!TryGetVideoId(input, out var videoId))
            throw new StreamLinkResolveException(
                "stream-link.resolve.invalid-dailymotion-url",
                "Enter a Dailymotion video or embed URL.");

        var metadataUri = new Uri(MetadataEndpoint + Uri.EscapeDataString(videoId));
        var response = await publicHttp.GetAsync(metadataUri, cancellationToken);
        if (response.Content.Length > MaximumMetadataBytes)
            throw new StreamLinkResolveException(
                "stream-link.resolve.metadata-too-large",
                "Dailymotion returned an unexpectedly large metadata response.");
        if (!string.Equals(response.FinalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !IsDailymotionHost(response.FinalUri.IdnHost))
            throw new StreamLinkResolveException(
                "stream-link.resolve.unexpected-redirect",
                "Dailymotion metadata redirected to an unsupported host.");

        try
        {
            using var document = JsonDocument.Parse(response.Content);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new JsonException("Expected a video-info object.");

            if (root.TryGetProperty("error", out var providerError) &&
                providerError.ValueKind == JsonValueKind.Object)
            {
                var errorCode = GetString(providerError, "code");
                var statusCode = GetString(providerError, "status_code");
                if (string.Equals(errorCode, "DM002", StringComparison.OrdinalIgnoreCase) || statusCode == "410")
                    throw new StreamLinkResolveException(
                        "stream-link.resolve.video-removed",
                        "Dailymotion reports this video was deleted or is no longer available.",
                        "Try a currently available public Dailymotion video URL.");

                var diagnostic = string.Join(", ", new[]
                {
                    string.IsNullOrWhiteSpace(errorCode) ? null : $"code {errorCode}",
                    string.IsNullOrWhiteSpace(statusCode) ? null : $"status {statusCode}",
                }.Where(value => value is not null));
                throw new StreamLinkResolveException(
                    "stream-link.resolve.provider-error",
                    string.IsNullOrEmpty(diagnostic)
                        ? "Dailymotion returned a playback metadata error."
                        : $"Dailymotion returned a playback metadata error ({diagnostic}).",
                    "Confirm the video is publicly playable, then retry.");
            }

            if (root.TryGetProperty("has_drm", out var drm) && drm.ValueKind == JsonValueKind.True)
                throw new StreamLinkResolveException(
                    "stream-link.resolve.drm-unsupported",
                    "This Dailymotion item is DRM-protected and cannot be played by StreamLink.");

            var selected = SelectPlayableQuality(root);
            return new ResolvedMedia(selected.Uri, selected.ContentType, BuildPlaybackHeaders(videoId));
        }
        catch (JsonException exception)
        {
            throw new StreamLinkResolveException(
                "stream-link.resolve.invalid-metadata",
                "Dailymotion returned invalid playback metadata.",
                "Retry later; Dailymotion may have changed its playback response.",
                exception);
        }
    }

    internal static bool TryGetVideoId(Uri input, out string videoId)
    {
        videoId = string.Empty;
        if (!input.IsAbsoluteUri ||
            !string.Equals(input.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(input.UserInfo) ||
            !IsDailymotionHost(input.IdnHost))
            return false;

        var segments = input.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? candidate = null;
        if (input.IdnHost.Equals("dai.ly", StringComparison.OrdinalIgnoreCase))
        {
            candidate = segments.FirstOrDefault();
        }
        else if (segments.Length >= 2 && segments[0].Equals("video", StringComparison.OrdinalIgnoreCase))
        {
            candidate = segments[1];
        }
        else if (segments.Length >= 3 && segments[0].Equals("embed", StringComparison.OrdinalIgnoreCase) &&
                 segments[1].Equals("video", StringComparison.OrdinalIgnoreCase))
        {
            candidate = segments[2];
        }

        candidate = candidate?.Split('_', 2)[0];
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > 64 ||
            candidate.Any(character => !char.IsAsciiLetterOrDigit(character)))
            return false;

        videoId = candidate;
        return true;
    }

    internal static bool IsDailymotionHost(string host)
    {
        var normalized = host.TrimEnd('.');
        return normalized.Equals("dailymotion.com", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith(".dailymotion.com", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("dai.ly", StringComparison.OrdinalIgnoreCase);
    }

    private static QualityCandidate SelectPlayableQuality(JsonElement root)
    {
        if (!root.TryGetProperty("qualities", out var qualities) || qualities.ValueKind != JsonValueKind.Object)
        {
            var rootKeys = root.ValueKind == JsonValueKind.Object
                ? FormatDiagnosticValues(root.EnumerateObject().Select(property => property.Name))
                : "(not-an-object)";
            throw NoPlayableQuality($"qualities=missing; rootKeys=[{rootKeys}]");
        }

        var progressive = new List<QualityCandidate>();
        var adaptive = new List<QualityCandidate>();
        var qualityNames = new List<string>();
        var observedTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var formatCount = 0;
        var httpsUrlCount = 0;
        var rejectedUrlCount = 0;
        var missingUrlCount = 0;
        foreach (var quality in qualities.EnumerateObject())
        {
            qualityNames.Add(quality.Name);
            var height = int.TryParse(quality.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedHeight)
                ? parsedHeight
                : 0;
            if (quality.Value.ValueKind != JsonValueKind.Array) continue;

            foreach (var format in quality.Value.EnumerateArray())
            {
                if (format.ValueKind != JsonValueKind.Object) continue;
                formatCount++;
                var type = GetString(format, "type")?.Split(';', 2)[0].Trim();
                if (!string.IsNullOrWhiteSpace(type)) observedTypes.Add(type);
                var rawUrl = GetString(format, "url");
                if (string.IsNullOrWhiteSpace(rawUrl))
                {
                    missingUrlCount++;
                    continue;
                }
                if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) ||
                    !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                    !string.IsNullOrEmpty(uri.UserInfo))
                {
                    rejectedUrlCount++;
                    continue;
                }
                httpsUrlCount++;

                if (type?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true)
                    progressive.Add(new QualityCandidate(height, uri, type));
                else if (type?.Equals("application/x-mpegURL", StringComparison.OrdinalIgnoreCase) == true ||
                         type?.Equals("application/vnd.apple.mpegurl", StringComparison.OrdinalIgnoreCase) == true)
                    adaptive.Add(new QualityCandidate(height, uri, "application/vnd.apple.mpegurl"));
            }
        }

        return progressive.OrderByDescending(item => item.Height).FirstOrDefault() ??
               adaptive.OrderByDescending(item => item.Height).FirstOrDefault() ??
               throw NoPlayableQuality(
                   $"qualities=[{FormatDiagnosticValues(qualityNames)}]; formats={formatCount}; " +
                   $"types=[{FormatDiagnosticValues(observedTypes)}]; httpsUrls={httpsUrlCount}; " +
                   $"rejectedUrls={rejectedUrlCount}; missingUrls={missingUrlCount}");
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static string FormatDiagnosticValues(IEnumerable<string> values) =>
        string.Join(",", values
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .Select(value => new string(value.Where(character => !char.IsControl(character)).Take(64).ToArray())));

    private static IReadOnlyDictionary<string, string> BuildPlaybackHeaders(string videoId) =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["User-Agent"] = BrowserUserAgent,
            ["Referer"] = $"https://www.dailymotion.com/video/{videoId}",
            ["Origin"] = "https://www.dailymotion.com",
        };

    private static StreamLinkResolveException NoPlayableQuality(string diagnostic) => new(
        "stream-link.resolve.no-playable-format",
        $"Dailymotion did not provide a supported HTTPS playback format ({diagnostic}).",
        "The video may be private, unavailable, DRM-protected, or no longer supported.");

    private sealed record QualityCandidate(int Height, Uri Uri, string ContentType);
}
