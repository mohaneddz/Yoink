using Yoink.Application.Downloads;
using Yoink.Domain.Settings;
using Yoink.Shared;

namespace Yoink.Presentation.Services;

/// <summary>The formats, qualities and subtitle languages every page offers, and what they mean to yt-dlp.</summary>
public static class DownloadOptions
{
    public const string Best = "Best";
    public const string NoSubtitles = "None";

    public static IReadOnlyList<string> VideoContainers { get; } = new[] { "MP4", "MKV", "WEBM" };
    public static IReadOnlyList<string> AudioContainers { get; } = new[] { "M4A", "MP3", "OPUS", "FLAC", "WAV", "AAC" };
    public static IReadOnlyList<string> AllContainers { get; } = VideoContainers.Concat(AudioContainers).ToArray();
    public static IReadOnlyList<string> VideoQualities { get; } =
        new[] { Best, "2160p", "1440p", "1080p", "720p", "480p", "360p", "240p" };
    public static IReadOnlyList<string> AudioQualities { get; } =
        new[] { Best, "320 kbps", "256 kbps", "192 kbps", "128 kbps", "96 kbps" };
    public static IReadOnlyList<string> SubtitleFormats { get; } = new[] { "SRT", "VTT", "ASS" };
    public static IReadOnlyList<string> ThumbnailFormats { get; } = new[] { "JPG", "PNG", "WEBP" };

    private static readonly (string Code, string Label)[] Languages =
    {
        ("", NoSubtitles), ("en", "English"), ("ar", "Arabic"), ("fr", "French"), ("es", "Spanish"),
        ("de", "German"), ("ja", "Japanese"), ("all", "All")
    };

    public static IReadOnlyList<string> SubtitleLanguages { get; } = Languages.Select(language => language.Label).ToArray();

    public static bool IsAudio(string container) => AudioContainers.Contains(container, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> QualitiesFor(string container) => IsAudio(container) ? AudioQualities : VideoQualities;

    /// <summary>The option matching a saved value, or the first option when it is unknown.</summary>
    public static string Match(IReadOnlyList<string> options, string? saved) =>
        options.FirstOrDefault(option => option.Equals(saved, StringComparison.OrdinalIgnoreCase)) ?? options[0];

    public static string LanguageLabel(string? code) =>
        Languages.FirstOrDefault(language => language.Code.Equals(code, StringComparison.OrdinalIgnoreCase)).Label ?? NoSubtitles;

    public static string LanguageCode(string label) =>
        Languages.FirstOrDefault(language => language.Label == label).Code ?? string.Empty;

    /// <summary>Maximum height for labels such as "1080p" or "1080p HD"; 0 means no limit.</summary>
    public static int Height(string? quality) =>
        int.TryParse(new string((quality ?? string.Empty).TakeWhile(char.IsDigit).ToArray()), out var height) ? height : 0;

    public static string AudioQuality(string? quality) =>
        AudioQualities.Contains(quality) && Height(quality) is > 0 and var bitrate ? $"{bitrate}K" : "0";

    public static string SubtitleSelector(string label) => LanguageCode(label) switch
    {
        "" => "en.*",
        "all" => "all,-live_chat",
        var code => $"{code}.*"
    };

    /// <summary>Builds a video or audio request; the container decides which one it is.</summary>
    public static DownloadRequest CreateRequest(AppSettings settings, string url, string title, BatchChoice choice,
        string? filenameTemplate = null)
    {
        var audio = IsAudio(choice.Container);
        return new DownloadRequest
        {
            Url = url,
            KnownTitle = title,
            Kind = audio ? DownloadKind.Audio : DownloadKind.Video,
            VideoContainer = audio ? settings.PreferredVideoContainer : choice.Container.ToLowerInvariant(),
            AudioContainer = audio ? choice.Container.ToLowerInvariant() : settings.PreferredAudioContainer,
            MaxHeight = audio ? 0 : Height(choice.Quality),
            AudioQuality = audio ? AudioQuality(choice.Quality) : "0",
            EmbedSubtitles = !audio && choice.Subtitles != NoSubtitles,
            SubtitleLanguages = SubtitleSelector(choice.Subtitles),
            EmbedMetadata = true,
            EmbedThumbnail = audio,
            OutputFolder = string.IsNullOrWhiteSpace(choice.OutputFolder) ? settings.DefaultDownloadFolder : choice.OutputFolder,
            FilenameTemplate = string.IsNullOrWhiteSpace(filenameTemplate) ? settings.FilenameTemplate : filenameTemplate,
            CookiesFile = settings.CookiesFile,
            Proxy = settings.Proxy,
            SpeedLimitKbps = settings.DownloadSpeedLimitKbps
        };
    }
}

/// <summary>Format, quality, subtitles and folder applied to one or more downloads.</summary>
public sealed record BatchChoice(string Container, string Quality, string Subtitles, string OutputFolder);

/// <summary>The saved format preferences, as the labels shown in the option lists.</summary>
public sealed record DownloadPreferences(string OutputFolder, string FilenameTemplate, string VideoContainer, string VideoQuality,
    string AudioContainer, string AudioQuality, string Subtitles)
{
    public static DownloadPreferences From(AppSettings settings) => new(
        settings.DefaultDownloadFolder,
        settings.FilenameTemplate,
        DownloadOptions.Match(DownloadOptions.VideoContainers, settings.PreferredVideoContainer),
        DownloadOptions.Match(DownloadOptions.VideoQualities, settings.PreferredVideoQuality),
        DownloadOptions.Match(DownloadOptions.AudioContainers, settings.PreferredAudioContainer),
        DownloadOptions.Match(DownloadOptions.AudioQualities, settings.PreferredAudioQuality),
        DownloadOptions.LanguageLabel(settings.DefaultSubtitleLanguage));

    public BatchChoice VideoChoice => new(VideoContainer, VideoQuality, Subtitles, OutputFolder);

    /// <summary>The new preference when a page still shows the old one, otherwise what the user picked there.</summary>
    public static string Follow(string current, string before, string after) => current == before ? after : current;
}
