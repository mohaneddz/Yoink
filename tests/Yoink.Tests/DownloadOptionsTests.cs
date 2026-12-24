using Yoink.Domain.Media;
using Yoink.Domain.Settings;
using Yoink.Presentation.Services;
using Yoink.Presentation.ViewModels;
using Yoink.Application.Abstractions;
using Yoink.Shared;

namespace Yoink.Tests;

public class DownloadOptionsTests
{
    [Fact]
    public void Preferences_become_the_same_choice_everywhere()
    {
        var settings = new AppSettings { PreferredVideoContainer = "mkv", PreferredVideoQuality = "720p", DefaultSubtitleLanguage = "fr" };
        var request = DownloadOptions.CreateRequest(settings, "https://example.com", "Title", DownloadPreferences.From(settings).VideoChoice);
        Assert.Equal((DownloadKind.Video, "mkv", 720, true, "fr.*"),
            (request.Kind, request.VideoContainer, request.MaxHeight, request.EmbedSubtitles, request.SubtitleLanguages));
        var dialog = new BatchDownloadDialogViewModel(2, DownloadPreferences.From(settings));
        Assert.Equal(DownloadPreferences.From(settings).VideoChoice, dialog.ToChoice());
    }

    [Fact]
    public void An_audio_container_makes_an_audio_request()
    {
        var request = DownloadOptions.CreateRequest(new AppSettings(), "https://example.com", "Title", new BatchChoice("MP3", "192 kbps", "English", ""));
        Assert.Equal((DownloadKind.Audio, "mp3", "192K", 0, false), (request.Kind, request.AudioContainer, request.AudioQuality, request.MaxHeight, request.EmbedSubtitles));
    }

    [Theory]
    [InlineData("1080p HD", 1080)]
    [InlineData("Best", 0)]
    [InlineData(null, 0)]
    public void Height_reads_any_quality_label(string? label, int expected) => Assert.Equal(expected, DownloadOptions.Height(label));

    [Fact]
    public void Unknown_saved_values_fall_back_to_the_first_option() =>
        Assert.Equal(("MP4", "Best", "None"), (DownloadOptions.Match(DownloadOptions.VideoContainers, "avi"),
            DownloadOptions.Match(DownloadOptions.VideoQualities, "best"), DownloadOptions.LanguageLabel("xx")));

    [Fact]
    public async Task Stream_list_shows_every_usable_codec_once()
    {
        var vm = new DownloadViewModel(new Inspector(), null!, new TestSettings(), null!, null!) { SourceUrl = "https://example.com/video" };
        await vm.InspectCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "vp9-4k", "avc", "vp9" }, vm.VideoStreams.Select(stream => stream.FormatId));
        vm.Container = "WEBM";
        Assert.Equal(new[] { "vp9-4k", "vp9" }, vm.VideoStreams.Select(stream => stream.FormatId));
        vm.VideoCodec = "AV1";
        Assert.Empty(vm.VideoStreams);
        Assert.Contains("AV1 WEBM", vm.EmptyStreamsText);
        vm.SelectModeCommand.Execute(DownloadMode.Subtitles);
        Assert.Equal(new[] { "en-orig" }, vm.SubtitleStreams.Select(stream => stream.LanguageCode));
    }

    private sealed class Inspector : IMediaInspector
    {
        public MediaSourceKind DetectKind(string url) => MediaSourceKind.Video;
        public Task<Result<PlaylistMetadata>> InspectPlaylistAsync(string url, int? limit = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<MediaMetadata>> InspectAsync(string url, CancellationToken ct = default, bool forceRefresh = false) =>
            Task.FromResult(Result<MediaMetadata>.Success(new MediaMetadata
            {
                Id = "1", Title = "Synthetic", WebpageUrl = url,
                AutomaticCaptionLanguages = new[] { "en-orig", "de", "es", "it", "ja", "ko" },
                Formats = new[]
                {
                    Format("hls-avc", 1080, "avc1", "mp4", 5000, null), Format("avc", 1080, "avc1", "mp4", 4000, 9_000_000),
                    Format("vp9", 1080, "vp9", "webm", 6000, 8_000_000), Format("vp9-4k", 2160, "vp09.00", "webm", 9000, 20_000_000)
                }
            }));

        private static MediaFormat Format(string id, int height, string codec, string extension, double bitrate, long? size) => new()
        {
            FormatId = id, Height = height, VideoCodec = codec, AudioCodec = "none", Extension = extension, Fps = 30,
            TotalBitrateKbps = bitrate, FilesizeBytes = size
        };
    }
}
