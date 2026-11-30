# MediaPager.Plugins.Stream.StreamLink

Community stream provider that adds a **Link** tab under Stream. Paste a public
Dailymotion page URL or a direct HTTPS media URL and select **Play**; MediaPager
then resolves and opens it in its normal playback surface.

## Resolver design

The input UI and MediaPager playback integration are separate from link handling.
Each site or URL family implements `IStreamLinkResolver` with `CanResolve` and
`ResolveAsync`, and is registered in `StreamLinkPlugin`. The initial adapters are:

- `DailymotionResolver`, which calls the public Dailymotion player metadata
  endpoint and selects its best supported HTTPS format. Its resolution flow is
  ported from VLC's
  [`dailymotion.lua`](https://github.com/videolan/vlc/blob/master/share/lua/playlist/dailymotion.lua).
- `DirectMediaUrlResolver`, which passes supported HTTPS media URLs through to
  the host playback proxy.

To add a site, implement a resolver in `Resolution/` and register it in the
plugin constructor. The UI and host play-message contract do not need changes.

The resolver uses MediaPager's bounded `public-http-fetch` host capability for
Dailymotion metadata. It does not launch a subprocess, invoke yt-dlp, use cookies,
or download/record media. Playback forwards a browser user-agent, Dailymotion
referer, and origin through the host proxy because Dailymotion requires them for
its HLS playlist and media requests. DRM-protected items are not supported. The
host still applies its HTTPS/public-destination validation before playback.

## Requirements

- .NET 10
- Direct links must use HTTPS and end in a supported media extension, such as
  `.m3u8`, `.mp4`, `.m4v`, `.webm`, `.mov`, `.mp3`, `.m4a`, `.aac`, `.ogg`, or `.opus`.

Only public Dailymotion page URLs are accepted by the initial site resolver.
Other site pages can be supported by adding their own adapter. StreamLink does
not save or download media.

## Build and test

```sh
dotnet build MediaPager.Plugins.Stream.StreamLink.csproj
dotnet test tests/MediaPager.Plugins.Stream.StreamLink.Tests/MediaPager.Plugins.Stream.StreamLink.Tests.csproj
```

The project references the workspace's `Official/MediaPager.App.PluginContracts`
project when that source tree is present, or a sibling contract checkout when
built as a standalone Community repository.

The Dailymotion resolver is adapted from VideoLAN's GPL-2.0-or-later VLC
playlist script; this plugin is therefore licensed GPL-2.0-or-later.
