using Microsoft.Extensions.Logging.Abstractions;
using Yoink.Application.Abstractions;
using Yoink.Application.Downloads;
using Yoink.Domain.Media;
using Yoink.Domain.Settings;
using Yoink.Infrastructure.Processes;
using Yoink.Infrastructure.Ytdlp;
using Yoink.Shared;

namespace Yoink.Tests;

public class DownloadPerformanceTests
{
    [Theory]
    [InlineData(8, null, 8)]
    [InlineData(16, "socks5://localhost:9150", 4)]
    [InlineData(1, "socks5://localhost:9150", 1)]
    [InlineData(999, null, 16)]
    [InlineData(0, null, 1)]
    public void Fragment_parallelism_respects_requested_limit_and_proxy_capacity(int requested, string? proxy, int expected) =>
        Assert.Equal(expected, YtDlpDownloadEngine.EffectiveFragmentCount(requested, proxy));

    [Fact]
    public void Prepared_download_skips_extraction_and_retries_stale_links_quickly()
    {
        var engine = new YtDlpDownloadEngine(new ProcessRunner(), new TestTools(), new DirectProxy(),
            new TestSettings(), new PreparedDownloadCache(), NullLogger<YtDlpDownloadEngine>.Instance);
        var request = new DownloadRequest { Url = "https://example.com/video", OutputFolder = "downloads" };
        var prepared = engine.BuildArguments(request, "result.path", null, "prepared.info.json");
        Assert.Contains("--load-info-json", prepared);
        Assert.Contains("prepared.info.json", prepared);
        Assert.DoesNotContain(request.Url, prepared);
        Assert.Equal("1", prepared[prepared.IndexOf("--retries") + 1]);
        Assert.Contains("--continue", prepared);
        Assert.DoesNotContain("--user-agent", prepared);
        var fresh = engine.BuildArguments(request, "result.path", null);
        Assert.DoesNotContain("--load-info-json", fresh);
        Assert.Contains(request.Url, fresh);
        Assert.Equal("10", fresh[fresh.IndexOf("--retries") + 1]);
    }

    [Fact]
    public void Prepared_links_are_isolated_by_connection_settings_and_expire()
    {
        var clock = new TestClock();
        var cache = new PreparedDownloadCache(clock);
        var media = new MediaMetadata
        {
            Id = "test", Title = "Synthetic media", WebpageUrl = "https://example.com/video",
            Formats = new[] { new MediaFormat { FormatId = "hls", Height = 480 } }
        };
        cache.Store(media.WebpageUrl, "proxy-a", "cookies-a", "prepared-json", media);
        Assert.Equal("prepared-json", cache.Get(media.WebpageUrl, "proxy-a", "cookies-a"));
        Assert.Null(cache.Get(media.WebpageUrl, "proxy-b", "cookies-a"));
        Assert.Null(cache.Get(media.WebpageUrl, "proxy-a", "cookies-b"));
        clock.Now += PreparedDownloadCache.Lifetime + TimeSpan.FromSeconds(1);
        Assert.Null(cache.Get(media.WebpageUrl, "proxy-a", "cookies-a"));
    }

    [Theory]
    [InlineData(DownloadKind.Video, "webm", "m4a", false)]
    [InlineData(DownloadKind.Video, "mp4", "m4a", true)]
    [InlineData(DownloadKind.Audio, "mp4", "mp3", true)]
    [InlineData(DownloadKind.Audio, "mp4", "wav", false)]
    public void Thumbnails_are_embedded_only_where_the_container_allows_it(DownloadKind kind, string video, string audio, bool expected) =>
        Assert.Equal(expected, Arguments(new DownloadRequest
            { Url = "https://example.com", Kind = kind, VideoContainer = video, AudioContainer = audio, EmbedThumbnail = true }).Contains("--embed-thumbnail"));

    [Fact]
    public void Chosen_thumbnail_format_chapters_and_segments_reach_the_command_line()
    {
        var thumbnail = Arguments(new DownloadRequest { Url = "https://example.com", Kind = DownloadKind.Thumbnail, ThumbnailFormat = "PNG" });
        Assert.Equal("png", thumbnail[thumbnail.IndexOf("--convert-thumbnails") + 1]);
        var video = Arguments(new DownloadRequest { Url = "https://example.com", EmbedMetadata = true, EmbedChapters = false, VideoContainer = "webm" });
        Assert.Contains("--no-embed-chapters", video);
        Assert.Equal("webm/mkv", video[video.IndexOf("--merge-output-format") + 1]);
        Assert.Contains(YtDlpDownloadEngine.YouTubeSegments, video);
    }

    [Fact]
    public void Converted_files_are_reported_under_their_new_name()
    {
        var folder = Directory.CreateTempSubdirectory("yoink-converted-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "clip.en.srt"), "");
            var request = new DownloadRequest { Url = "https://example.com", Kind = DownloadKind.Subtitles, OutputFolder = folder };
            var fetched = Path.Combine(folder, "clip.en.vtt");
            Assert.Equal(Path.Combine(folder, "clip.en.srt"), YtDlpDownloadEngine.ConvertedPath(request, fetched));
            Assert.Equal("other.vtt", YtDlpDownloadEngine.ConvertedPath(request, "other.vtt"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Old_default_cache_time_is_upgraded_once_and_chosen_values_are_kept()
    {
        var old = new AppSettings { InspectionCacheMinutes = 2 };
        old.Upgrade();
        Assert.Equal(30, old.InspectionCacheMinutes);
        old.InspectionCacheMinutes = 2;
        old.Upgrade();
        Assert.Equal(2, old.InspectionCacheMinutes);
        var chosen = new AppSettings { InspectionCacheMinutes = 5 };
        chosen.Upgrade();
        Assert.Equal(5, chosen.InspectionCacheMinutes);
    }

    private static List<string> Arguments(DownloadRequest request) =>
        new YtDlpDownloadEngine(new ProcessRunner(), new TestTools(), new DirectProxy(), new TestSettings(),
            new PreparedDownloadCache(), NullLogger<YtDlpDownloadEngine>.Instance).BuildArguments(request, "result.path", null);

    private sealed class DirectProxy : IProxyResolver
    {
        public Task<string?> ResolveAsync(string url, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
