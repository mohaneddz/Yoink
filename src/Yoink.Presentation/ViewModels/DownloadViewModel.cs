using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yoink.Application.Abstractions;
using Yoink.Application.Downloads;
using Yoink.Domain.Media;
using Yoink.Domain.Settings;
using Yoink.Presentation.Navigation;
using Yoink.Presentation.Services;
using Yoink.Presentation.ViewModels.Models;
using Yoink.Shared;
using Yoink.Shared.Validation;

namespace Yoink.Presentation.ViewModels;

public enum DownloadMode
{
    Video,
    Audio,
    Subtitles,
    Thumbnail
}

/// <summary>Backs the Download page: paste, inspect, configure, and start/queue a download.</summary>
public partial class DownloadViewModel : ObservableObject, IRefreshablePage
{
    private readonly IMediaInspector _inspector;
    private readonly DownloadCoordinator _coordinator;
    private readonly ISettingsService _settings;
    private readonly ISystemAccess _system;
    private readonly INavigationService _navigation;

    private MediaMetadata? _metadata;
    private DownloadPreferences _preferences;

    public DownloadViewModel(
        IMediaInspector inspector,
        DownloadCoordinator coordinator,
        ISettingsService settings,
        ISystemAccess system,
        INavigationService navigation)
    {
        _inspector = inspector;
        _coordinator = coordinator;
        _settings = settings;
        _system = system;
        _navigation = navigation;

        _preferences = DownloadPreferences.From(settings.Current);
        _outputFolder = _preferences.OutputFolder;
        _fileNameTemplate = _preferences.FilenameTemplate;
        _container = _preferences.VideoContainer;
        _quality = _preferences.VideoQuality;
        _audioContainer = _preferences.AudioContainer;
        _audioQuality = _preferences.AudioQuality;
    }

    public Task RefreshIfChangedAsync()
    {
        var next = DownloadPreferences.From(_settings.Current);
        OutputFolder = DownloadPreferences.Follow(OutputFolder, _preferences.OutputFolder, next.OutputFolder);
        FileNameTemplate = DownloadPreferences.Follow(FileNameTemplate, _preferences.FilenameTemplate, next.FilenameTemplate);
        Container = DownloadPreferences.Follow(Container, _preferences.VideoContainer, next.VideoContainer);
        AudioContainer = DownloadPreferences.Follow(AudioContainer, _preferences.AudioContainer, next.AudioContainer);
        AudioQuality = DownloadPreferences.Follow(AudioQuality, _preferences.AudioQuality, next.AudioQuality);
        _preferences = next;
        return Task.CompletedTask;
    }

    // ---- Source bar ----
    [ObservableProperty] private string _sourceUrl = string.Empty;
    [ObservableProperty] private DetectedSourceType _detectedType = DetectedSourceType.Invalid;
    [ObservableProperty] private bool _hasInspectedMedia;
    [ObservableProperty] private bool _isInspecting;
    [ObservableProperty] private bool _isRefreshingStreams;
    [ObservableProperty] private string _statusMessage = string.Empty;

    // URL heuristics are not reliable enough to present as a detected type (a YouTube video URL
    // may include a radio/playlist query parameter). Only show a type after yt-dlp resolves it.
    public bool IsDetectedTypeValid => HasInspectedMedia && DetectedType != DetectedSourceType.Invalid;
    public string DetectedTypeDisplay => IsDetectedTypeValid ? DetectedType.ToString() : "—";

    partial void OnDetectedTypeChanged(DetectedSourceType value)
    {
        OnPropertyChanged(nameof(IsDetectedTypeValid));
        OnPropertyChanged(nameof(DetectedTypeDisplay));
    }

    partial void OnHasInspectedMediaChanged(bool value)
    {
        OnPropertyChanged(nameof(IsDetectedTypeValid));
        OnPropertyChanged(nameof(DetectedTypeDisplay));
        OnPropertyChanged(nameof(EmptyStreamsText));
    }

    private Task? _currentInspectTask;
    private int _inspectionVersion;
    private CancellationTokenSource? _inspectionCts;

    public string SourceDisplayName => SourceVideoQuality.SourceKey(_metadata?.WebpageUrl ?? SourceUrl)?.ToUpperInvariant() ?? "MEDIA";
    public string MaximumResolutionText => _metadata?.Formats.Where(f => f.HasVideo).Max(f => f.Height) is > 0 and var height
        ? $"{height}p" : string.Empty;
    public bool HasVideoResolution => !string.IsNullOrEmpty(MaximumResolutionText);
    public bool CanRefreshStreams => !IsInspecting && !IsRefreshingStreams && !string.IsNullOrWhiteSpace(SourceUrl);

    partial void OnIsInspectingChanged(bool value)
    {
        RefreshStreamsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(EmptyStreamsText));
    }

    partial void OnIsRefreshingStreamsChanged(bool value) => RefreshStreamsCommand.NotifyCanExecuteChanged();

    // ---- Media preview ----
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _thumbnailUrl = string.Empty;
    [ObservableProperty] private string _channelName = string.Empty;
    [ObservableProperty] private string _durationText = "—";
    [ObservableProperty] private string _detailsText = string.Empty;
    [ObservableProperty] private string _descriptionPreview = string.Empty;
    [ObservableProperty] private string _subtitleAvailabilityText = "—";
    [ObservableProperty] private string _fetchingDetailsText = "Fetching media information and streams from URL…";

    // ---- Download mode ----
    [ObservableProperty] private DownloadMode _selectedMode = DownloadMode.Video;

    [RelayCommand]
    private void SelectMode(DownloadMode mode) => SelectedMode = mode;

    // ---- Video controls ----
    [ObservableProperty] private string _quality;
    [ObservableProperty] private string _container;
    [ObservableProperty] private string _videoCodec = "Any";
    [ObservableProperty] private string _audioQuality;
    [ObservableProperty] private string _audioContainer;
    [ObservableProperty] private string _subtitleLanguage = "en";
    [ObservableProperty] private string _subtitleFormat = "SRT";
    [ObservableProperty] private string _thumbnailFormat = "JPG";
    [ObservableProperty] private string? _embeddedSubtitle = NoSubtitle.Code;
    [ObservableProperty] private bool _embedMetadata = true;
    [ObservableProperty] private bool _embedThumbnail = true;
    [ObservableProperty] private string _chapters = "Embed as chapters";
    [ObservableProperty] private string _outputFolder;
    [ObservableProperty] private string _fileNameTemplate;

    private static readonly SubtitleLanguageOption NoSubtitle = new("None", DownloadOptions.NoSubtitles);

    public IReadOnlyList<string> ContainerOptions => DownloadOptions.VideoContainers;
    public IReadOnlyList<string> VideoCodecOptions { get; } = new[] { "Any", "H.264 (AVC)", "H.265 (HEVC)", "VP9", "AV1" };
    public IReadOnlyList<string> AudioQualityOptions => DownloadOptions.AudioQualities;
    public IReadOnlyList<string> AudioContainerOptions => DownloadOptions.AudioContainers;
    public ObservableCollection<SubtitleLanguageOption> SubtitleOptions { get; } = new() { NoSubtitle };
    public IReadOnlyList<string> SubtitleFormatOptions => DownloadOptions.SubtitleFormats;
    public IReadOnlyList<string> ThumbnailFormatOptions => DownloadOptions.ThumbnailFormats;
    public IReadOnlyList<string> ChapterOptions { get; } = new[] { "Ignore", "Embed as chapters", "Split by chapter" };

    /// <summary>Metadata and cover art can only go into video and audio files.</summary>
    public bool CanEmbedDetails => SelectedMode is DownloadMode.Video or DownloadMode.Audio;

    // ---- Available streams ----
    public ObservableCollection<StreamOption> VideoStreams { get; } = new();
    public ObservableCollection<StreamOption> AudioStreams { get; } = new();
    public ObservableCollection<StreamOption> SubtitleStreams { get; } = new();

    [ObservableProperty] private StreamOption? _selectedVideoStream;
    [ObservableProperty] private StreamOption? _selectedAudioStream;
    [ObservableProperty] private StreamOption? _selectedSubtitleStream;

    public string StreamCountText => SelectedMode switch
    {
        DownloadMode.Audio => Counted(AudioStreams.Count, "audio stream"),
        DownloadMode.Subtitles => Counted(SubtitleStreams.Count, "subtitle track"),
        _ => Counted(VideoStreams.Count, "video stream")
    };

    private static string Counted(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>Why the stream list is empty; blank while it has rows.</summary>
    public string EmptyStreamsText
    {
        get
        {
            var count = SelectedMode switch
            {
                DownloadMode.Audio => AudioStreams.Count,
                DownloadMode.Subtitles => SubtitleStreams.Count,
                _ => VideoStreams.Count
            };
            if (count > 0) return string.Empty;
            if (IsInspecting) return "Loading streams…";
            if (!HasInspectedMedia) return string.IsNullOrWhiteSpace(SourceUrl) ? "Paste a link to see what you can download." : "No streams to show for this link.";
            return SelectedMode switch
            {
                DownloadMode.Audio => "The source did not list a separate audio track. Yoink will take the audio from the video.",
                DownloadMode.Subtitles => "This source has no subtitles.",
                _ when _metadata?.Formats.Any(f => f.HasVideo) == true => $"No {(VideoCodec == "Any" ? Container : $"{VideoCodec} {Container}")} stream here. Try another format or codec.",
                _ => "The source did not list its streams. Yoink will download the best version it finds."
            };
        }
    }

    private void RaiseStreamsChanged()
    {
        OnPropertyChanged(nameof(StreamCountText));
        OnPropertyChanged(nameof(SelectedStreamText));
        OnPropertyChanged(nameof(EmptyStreamsText));
    }

    public string SelectedStreamText => CurrentSelectedStream() is { } stream
        ? $"Selected: {stream.Resolution}"
        : "No stream selected";

    partial void OnSelectedVideoStreamChanged(StreamOption? value) => OnPropertyChanged(nameof(SelectedStreamText));
    partial void OnSelectedAudioStreamChanged(StreamOption? value) => OnPropertyChanged(nameof(SelectedStreamText));
    partial void OnSelectedSubtitleStreamChanged(StreamOption? value)
    {
        if (!string.IsNullOrWhiteSpace(value?.LanguageCode))
        {
            SubtitleLanguage = value.LanguageCode;
        }
        OnPropertyChanged(nameof(SelectedStreamText));
    }

    partial void OnSubtitleLanguageChanged(string value)
    {
        var matchingStream = SubtitleStreams.FirstOrDefault(stream =>
            string.Equals(stream.LanguageCode, value, StringComparison.OrdinalIgnoreCase));
        if (!ReferenceEquals(SelectedSubtitleStream, matchingStream))
        {
            SelectedSubtitleStream = matchingStream;
        }
    }

    partial void OnSelectedModeChanged(DownloadMode value)
    {
        OnPropertyChanged(nameof(CanEmbedDetails));
        RaiseStreamsChanged();
    }

    // Choosing a quality preset clears any explicit stream pick so the height-based selector applies.
    partial void OnQualityChanged(string value)
    {
        if (SelectedVideoStream is not null && SelectedVideoStream.Height != DownloadOptions.Height(value))
        {
            SelectedVideoStream = null;
        }
    }

    partial void OnSourceUrlChanged(string value)
    {
        var sanitized = TextSanitizer.TruncateToSingleLine(value);
        if (sanitized != value)
        {
            SourceUrl = sanitized;
            return;
        }

        // Do not show a speculative URL-based type while inspection is in flight.
        _inspectionVersion++;
        _inspectionCts?.Cancel();
        _currentInspectTask = null;
        IsInspecting = false;
        IsRefreshingStreams = false;
        HasInspectedMedia = false;
        DetectedType = DetectedSourceType.Invalid;
        ThumbnailUrl = string.Empty;
        ClearStreams();
        _metadata = null;
        NotifyMediaBadges();
        RefreshStreamsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(StreamCountText));
        if (!string.IsNullOrWhiteSpace(value) && Uri.TryCreate(value.Trim(), UriKind.Absolute, out _))
        {
            _currentInspectTask = InspectMediaAsync(debounce: true);
        }
    }

    [RelayCommand]
    private Task Inspect() => _currentInspectTask = InspectMediaAsync();

    private async Task InspectMediaAsync(bool debounce = false, bool refresh = false)
    {
        if (string.IsNullOrWhiteSpace(SourceUrl))
        {
            StatusMessage = "Paste a URL first.";
            return;
        }

        _inspectionCts?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _inspectionCts = cancellation;
        var sourceUrl = SourceUrl.Trim();
        var inspectionVersion = ++_inspectionVersion;
        IsInspecting = !refresh;
        IsRefreshingStreams = refresh;
        StatusMessage = refresh ? "Refreshing available streams..." : "Fetching media details...";
        try
        {
            // Typing or replacing a URL should launch only the final lookup.
            if (debounce) await Task.Delay(300, cancellation.Token);
            var result = await _inspector.InspectAsync(sourceUrl, cancellation.Token, forceRefresh: refresh);
            if (inspectionVersion != _inspectionVersion) return;
            if (result.IsSuccess && !result.Value!.Formats.Any(f => f.HasVideo || f.HasAudio))
            {
                StatusMessage = "No streams returned; retrying discovery once...";
                await Task.Delay(350, cancellation.Token);
                result = await _inspector.InspectAsync(sourceUrl, cancellation.Token, forceRefresh: true);
                if (inspectionVersion != _inspectionVersion) return;
            }

            if (result.IsFailure)
            {
                var error = result.Error ?? "Inspection failed.";
                StatusMessage = error.Contains("PhantomJS", StringComparison.OrdinalIgnoreCase)
                    ? "The source requires browser verification. Try a different proxy connection or provide a cookies file in Settings."
                    : error;
                if (!refresh)
                {
                    HasInspectedMedia = false;
                    ThumbnailUrl = string.Empty;
                }
                return;
            }

            ApplyMetadata(result.Value!, preserveSelection: refresh);
            HasInspectedMedia = true;
            StatusMessage = VideoStreams.Count == 0 && AudioStreams.Count == 0
                ? "No streams listed. Refresh to look again, or download the best version Yoink finds."
                : refresh ? "Streams refreshed." : string.Empty;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Superseded URL lookups stop their external process instead of competing for bandwidth.
        }
        catch (Exception ex)
        {
            if (inspectionVersion == _inspectionVersion) StatusMessage = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_inspectionCts, cancellation)) _inspectionCts = null;
            if (inspectionVersion == _inspectionVersion)
            {
                IsInspecting = false;
                IsRefreshingStreams = false;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshStreams))]
    private Task RefreshStreams() => _currentInspectTask = InspectMediaAsync(refresh: true);

    [RelayCommand]
    private async Task StartDownload()
    {
        if (await EnqueueAsync(start: true)) _navigation.Navigate(AppPage.Queue);
    }

    [RelayCommand]
    private async Task AddToQueue()
    {
        if (await EnqueueAsync(start: false)) StatusMessage = "Added to queue.";
    }

    private async Task<bool> EnqueueAsync(bool start)
    {
        if (string.IsNullOrWhiteSpace(SourceUrl))
        {
            StatusMessage = "Paste a URL first.";
            return false;
        }

        if (_currentInspectTask is { IsCompleted: false } running) await running;
        else if (!HasInspectedMedia) await (_currentInspectTask = InspectMediaAsync());

        // The lookup already explained why it failed; queueing the same link would only fail again.
        if (!HasInspectedMedia) return false;
        if (SelectedMode == DownloadMode.Subtitles && SelectedSubtitleStream is null)
        {
            StatusMessage = SubtitleStreams.Count == 0 ? "This source has no subtitles to download." : "Choose a subtitle language first.";
            return false;
        }

        var (request, info) = BuildRequest();
        _coordinator.Enqueue(request, info, start);
        return true;
    }

    [RelayCommand]
    private void Paste()
    {
        var text = _system.ReadClipboardText();
        if (!string.IsNullOrWhiteSpace(text))
        {
            SourceUrl = TextSanitizer.TruncateToSingleLine(text);
        }
    }

    [RelayCommand]
    private void ClearSource()
    {
        SourceUrl = string.Empty;
        ThumbnailUrl = string.Empty;
        HasInspectedMedia = false;
        ClearStreams();
        _metadata = null;
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(StreamCountText));
    }

    [RelayCommand]
    private void BrowseOutputFolder()
    {
        var picked = _system.PickFolder(OutputFolder);
        if (picked is not null)
        {
            OutputFolder = picked;
        }
    }

    [RelayCommand]
    private void InsertTemplateVariable(string token) => FileNameTemplate += token;

    private (DownloadRequest Request, EnqueueInfo Info) BuildRequest()
    {
        var kind = SelectedMode switch
        {
            DownloadMode.Audio => DownloadKind.Audio,
            DownloadMode.Subtitles => DownloadKind.Subtitles,
            DownloadMode.Thumbnail => DownloadKind.Thumbnail,
            _ => DownloadKind.Video
        };

        var settings = _settings.Current;
        var title = _metadata?.Title ?? SourceUrl;
        var channel = _metadata?.Channel ?? string.Empty;
        var embeddedSubtitle = EmbeddedSubtitle is null || EmbeddedSubtitle == NoSubtitle.Code ? null : EmbeddedSubtitle;

        var request = new DownloadRequest
        {
            Url = SourceUrl.Trim(),
            Kind = kind,
            // Explicit format/height selection is only meaningful for a video download.
            FormatId = kind switch
            {
                DownloadKind.Video => SelectedVideoStream?.FormatId,
                DownloadKind.Audio => SelectedAudioStream?.FormatId,
                _ => null
            },
            MaxHeight = kind == DownloadKind.Video && SelectedVideoStream?.Height > 0 ? SelectedVideoStream.Height : kind == DownloadKind.Video ? DownloadOptions.Height(Quality) : 0,
            VideoContainer = Container.ToLowerInvariant(),
            AudioContainer = AudioContainer.ToLowerInvariant(),
            VideoCodecPreference = VideoCodec == "Any" ? null : VideoCodec,
            AudioQuality = DownloadOptions.AudioQuality(AudioQuality),
            OutputFolder = string.IsNullOrWhiteSpace(OutputFolder) ? settings.DefaultDownloadFolder : OutputFolder,
            FilenameTemplate = string.IsNullOrWhiteSpace(FileNameTemplate) ? settings.FilenameTemplate : FileNameTemplate,
            EmbedSubtitles = kind == DownloadKind.Video && embeddedSubtitle is not null,
            EmbedMetadata = EmbedMetadata,
            EmbedThumbnail = EmbedThumbnail,
            EmbedChapters = Chapters != "Ignore",
            SplitChapters = Chapters == "Split by chapter",
            SubtitleLanguages = (kind == DownloadKind.Subtitles ? SelectedSubtitleStream?.LanguageCode : embeddedSubtitle) ?? "en.*",
            SubtitleFormat = SubtitleFormat.ToLowerInvariant(),
            ThumbnailFormat = ThumbnailFormat.ToLowerInvariant(),
            CookiesFile = settings.CookiesFile,
            Proxy = settings.Proxy,
            SpeedLimitKbps = settings.DownloadSpeedLimitKbps,
            KnownTitle = title
        };

        var qualityLabel = kind switch
        {
            DownloadKind.Video => SelectedVideoStream?.Resolution ?? Quality,
            DownloadKind.Audio => SelectedAudioStream?.Resolution ?? AudioQuality,
            DownloadKind.Subtitles => SelectedSubtitleStream?.Resolution ?? LanguageDisplayName(SubtitleLanguage),
            _ => "Thumbnail"
        };
        var formatLabel = kind switch
        {
            DownloadKind.Audio => AudioContainer,
            DownloadKind.Subtitles => SubtitleFormat,
            DownloadKind.Thumbnail => ThumbnailFormat,
            _ => Container
        };

        return (request, new EnqueueInfo(title, channel, qualityLabel, formatLabel, _metadata?.ThumbnailUrl, null));
    }

    private void ApplyMetadata(MediaMetadata m, bool preserveSelection = false)
    {
        _metadata = m;
        NotifyMediaBadges();
        Title = m.Title;
        ThumbnailUrl = m.ThumbnailUrl ?? string.Empty;
        ChannelName = m.Channel ?? m.Uploader ?? string.Empty;
        DurationText = Formatting.Duration(m.DurationSeconds);
        DetailsText = string.Join(" • ", new[]
        {
            m.ViewCount is { } views ? $"{Formatting.FullCount(views)} views" : null,
            m.LikeCount is { } likes ? $"{Formatting.Count(likes)} likes" : null,
            m.UploadDate is { } date ? Formatting.ShortDate(date) : null
        }.Where(part => part is not null));
        DescriptionPreview = Truncate(m.Description, 220);
        DetectedType = MapKind(m.SourceKind);

        var subCount = m.SubtitleLanguages.Count(IsUsableSubtitleLanguage);
        SubtitleAvailabilityText = subCount > 0 ? $"Subtitles available ({subCount})"
            : m.AutomaticCaptionLanguages.Count > 0 ? "Automatic captions only" : "No subtitles";

        RebuildSubtitleOptions(m);
        ChooseQuality(m, preserveSelection);
        RebuildStreams(m);
    }

    private static bool IsWatermarked(MediaFormat f) =>
        f.FormatNote?.Contains("watermark", StringComparison.OrdinalIgnoreCase) == true
        || f.FormatId.Contains("download", StringComparison.OrdinalIgnoreCase)
        || f.FormatId.Contains("wmk", StringComparison.OrdinalIgnoreCase);

    private void RebuildFilteredStreams()
    {
        if (_metadata is not null)
        {
            RebuildStreams(_metadata);
        }
    }

    private void RebuildStreams(MediaMetadata m)
    {
        var previousVideo = SelectedVideoStream;
        var previousAudio = SelectedAudioStream;
        var previousSubtitle = SelectedSubtitleStream;
        ClearStreams();
        var videoFormats = m.Formats
            .Where(f => f.HasVideo && f.Height is > 0)
            .Where(IsCompatibleVideoContainer)
            .Where(IsCompatibleVideoCodec)
            // Sources often list the same picture several times (another protocol or a slightly lower bitrate).
            .GroupBy(f => (f.Height, Fps: Math.Round(f.Fps ?? 0), Codec: ShortCodec(f.VideoCodec), f.IsHdr, Watermarked: IsWatermarked(f)))
            .Select(group => group.OrderByDescending(f => f.FilesizeBytes is > 0).ThenByDescending(Bitrate).First())
            .OrderBy(f => IsWatermarked(f) ? 1 : 0)
            .ThenByDescending(f => f.Height)
            .ThenByDescending(f => Container == "MP4" && f.Extension == "mp4")
            .ThenByDescending(Bitrate)
            .ToList();

        var best = videoFormats.FirstOrDefault(f => !IsWatermarked(f)) ?? videoFormats.FirstOrDefault();
        foreach (var f in videoFormats)
        {
            var resLabel = FormatResolution(f);
            if (IsWatermarked(f))
            {
                resLabel += " (Watermarked)";
            }

            VideoStreams.Add(new StreamOption
            {
                FormatId = f.FormatId,
                Height = f.Height ?? 0,
                Resolution = resLabel,
                Format = Container,
                VideoCodec = ShortCodec(f.VideoCodec),
                AudioCodec = f.HasAudio ? ShortCodec(f.AudioCodec) : "AUTO",
                Fps = (int)Math.Round(f.Fps ?? 0),
                Hdr = f.IsHdr,
                Size = FormatStreamSize(f, m.DurationSeconds),
                IsRecommended = ReferenceEquals(f, best)
            });
        }

        var audioFormats = m.Formats
            .Where(f => IsKnownAudio(f) && !f.HasVideo)
            .Where(IsCompatibleAudioContainer)
            .OrderByDescending(f => f.AudioBitrateKbps ?? f.TotalBitrateKbps ?? 0)
            .ThenByDescending(f => f.EffectiveSizeBytes ?? 0)
            .ToList();

        // Some extractors expose only combined A/V formats. They are still valid audio sources
        // because yt-dlp/ffmpeg can extract the selected audio track from them.
        if (audioFormats.Count == 0)
        {
            audioFormats = m.Formats
                .Where(IsKnownAudio)
                .Where(IsCompatibleAudioContainer)
                .OrderByDescending(f => f.AudioBitrateKbps ?? f.TotalBitrateKbps ?? 0)
                .ThenByDescending(f => f.EffectiveSizeBytes ?? 0)
                .ToList();
        }

        foreach (var f in audioFormats)
        {
            var bitrate = f.AudioBitrateKbps;
            AudioStreams.Add(new StreamOption
            {
                FormatId = f.FormatId,
                Resolution = bitrate is > 0 ? $"{bitrate:0} kbps" : FriendlyAudioQuality(f.FormatNote),
                Format = AudioContainer,
                VideoCodec = "—",
                AudioCodec = ShortCodec(f.AudioCodec),
                Size = FormatStreamSize(f, m.DurationSeconds),
                IsRecommended = ReferenceEquals(f, audioFormats.FirstOrDefault())
            });
        }

        foreach (var code in m.SubtitleLanguages
                     .Where(IsUsableSubtitleLanguage)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(LanguageDisplayName))
        {
            SubtitleStreams.Add(CreateSubtitleStream(code, false));
        }

        foreach (var code in UsefulAutomaticCaptions(m)) SubtitleStreams.Add(CreateSubtitleStream(code, true));

        var targetHeight = previousVideo?.Height ?? DownloadOptions.Height(Quality);
        var closestHeight = targetHeight > 0
            ? SourceVideoQuality.ClosestHeight(VideoStreams.Select(stream => stream.Height), targetHeight)
            : null;
        SelectedVideoStream = VideoStreams.FirstOrDefault(stream => stream.FormatId == previousVideo?.FormatId)
            ?? (closestHeight is { } height ? VideoStreams.FirstOrDefault(stream => stream.Height == height) : null)
            ?? VideoStreams.FirstOrDefault(stream => stream.IsRecommended) ?? VideoStreams.FirstOrDefault();
        SelectedAudioStream = AudioStreams.FirstOrDefault(stream => stream.FormatId == previousAudio?.FormatId)
            ?? AudioStreams.FirstOrDefault(stream => stream.IsRecommended) ?? AudioStreams.FirstOrDefault();
        var preferredSubtitle = SubtitleStreams.FirstOrDefault(stream => stream.LanguageCode == previousSubtitle?.LanguageCode)?.LanguageCode
            ?? PreferredSubtitle(SubtitleStreams.Select(stream => stream.LanguageCode!));
        SelectedSubtitleStream = SubtitleStreams.FirstOrDefault(stream => stream.LanguageCode == preferredSubtitle) ?? SubtitleStreams.FirstOrDefault();
        RaiseStreamsChanged();
    }

    private void NotifyMediaBadges()
    {
        OnPropertyChanged(nameof(SourceDisplayName));
        OnPropertyChanged(nameof(MaximumResolutionText));
        OnPropertyChanged(nameof(HasVideoResolution));
    }

    private static string FormatStreamSize(MediaFormat format, double? duration)
    {
        var size = format.EstimateSizeBytes(duration);
        return size is > 0
            ? (format.FilesizeBytes is > 0 ? string.Empty : "\u2248 ") + Formatting.Bytes(size)
            : "\u2014";
    }

    private static double Bitrate(MediaFormat format) => format.TotalBitrateKbps ?? format.VideoBitrateKbps ?? 0;

    private void ChooseQuality(MediaMetadata m, bool preserveSelection)
    {
        var previousHeight = SelectedVideoStream?.Height ?? DownloadOptions.Height(Quality);
        var heights = m.Formats.Where(f => f.HasVideo && f.Height is > 0).Select(f => f.Height!.Value).Distinct().ToList();
        var key = SourceVideoQuality.SourceKey(SourceUrl);
        var saved = _settings.Current.SourceVideoQualities;
        var preferred = preserveSelection ? previousHeight
            : key is not null && saved is not null && saved.TryGetValue(key, out var remembered) ? remembered
            : DownloadOptions.Height(_preferences.VideoQuality);
        var closest = preferred > 0 ? SourceVideoQuality.ClosestHeight(heights, preferred) : null;
        Quality = closest is { } height ? $"{height}p" : DownloadOptions.Best;
    }

    private void RebuildSubtitleOptions(MediaMetadata m)
    {
        var languages = m.SubtitleLanguages.Where(IsUsableSubtitleLanguage).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        SubtitleOptions.Clear();
        SubtitleOptions.Add(NoSubtitle);
        foreach (var option in languages.Select(code => new SubtitleLanguageOption(code, LanguageDisplayName(code))).OrderBy(option => option.DisplayName))
        {
            SubtitleOptions.Add(option);
        }

        EmbeddedSubtitle = PreferredSubtitle(languages) ?? NoSubtitle.Code;
        SubtitleLanguage = EmbeddedSubtitle;
    }

    private string? PreferredSubtitle(IEnumerable<string> codes)
    {
        var preferred = DownloadOptions.LanguageCode(_preferences.Subtitles);
        if (preferred.Length == 0) return null;
        return codes.Where(code => code.Equals(preferred, StringComparison.OrdinalIgnoreCase)
                || code.StartsWith(preferred + "-", StringComparison.OrdinalIgnoreCase))
            .OrderBy(code => code.Length).FirstOrDefault();
    }

    /// <summary>YouTube offers machine translations into every language; only the spoken and preferred ones are worth listing.</summary>
    private IEnumerable<string> UsefulAutomaticCaptions(MediaMetadata m)
    {
        var preferred = DownloadOptions.LanguageCode(_preferences.Subtitles);
        var few = m.AutomaticCaptionLanguages.Count <= 5;
        return m.AutomaticCaptionLanguages
            .Where(IsUsableSubtitleLanguage)
            .Except(m.SubtitleLanguages, StringComparer.OrdinalIgnoreCase)
            .Where(code => few || code.EndsWith("-orig", StringComparison.OrdinalIgnoreCase)
                || code.Equals(preferred, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(LanguageDisplayName);
    }

    partial void OnContainerChanged(string value) => RebuildFilteredStreams();

    partial void OnVideoCodecChanged(string value) => RebuildFilteredStreams();

    partial void OnAudioContainerChanged(string value) => RebuildFilteredStreams();

    private StreamOption? CurrentSelectedStream() => SelectedMode switch
    {
        DownloadMode.Video => SelectedVideoStream,
        DownloadMode.Audio => SelectedAudioStream,
        DownloadMode.Subtitles => SelectedSubtitleStream,
        _ => null
    };

    private void ClearStreams()
    {
        VideoStreams.Clear();
        AudioStreams.Clear();
        SubtitleStreams.Clear();
        SelectedVideoStream = null;
        SelectedAudioStream = null;
        SelectedSubtitleStream = null;
        RaiseStreamsChanged();
    }

    private bool IsCompatibleVideoContainer(MediaFormat format)
    {
        var extension = format.Extension?.TrimStart('.').ToLowerInvariant();
        return Container.ToUpperInvariant() switch
        {
            // MP4 and MKV can hold any of these codecs, whichever container the source delivers them in.
            "WEBM" => extension == "webm",
            _ => true
        };
    }

    private bool IsCompatibleVideoCodec(MediaFormat format)
    {
        if (VideoCodec == "Any")
        {
            return true;
        }

        var selectedCodec = VideoCodec switch
        {
            "H.264 (AVC)" => "H.264",
            "H.265 (HEVC)" => "H.265",
            _ => VideoCodec
        };
        return string.Equals(ShortCodec(format.VideoCodec), selectedCodec, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsCompatibleAudioContainer(MediaFormat format)
    {
        var extension = format.Extension?.TrimStart('.').ToLowerInvariant();
        var codec = ShortCodec(format.AudioCodec);
        return AudioContainer.ToUpperInvariant() switch
        {
            "M4A" or "AAC" => extension is "m4a" or "mp4" || codec == "AAC",
            "OPUS" => extension is "webm" or "opus" || codec == "Opus",
            // These are conversion targets; any known source audio stream can produce them.
            "MP3" or "FLAC" or "WAV" => true,
            _ => true
        };
    }

    private static bool IsKnownAudio(MediaFormat format) =>
        format.HasAudio
        && !string.Equals(format.AudioCodec, "unknown", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(format.AudioCodec, "none", StringComparison.OrdinalIgnoreCase);

    private static bool IsUsableSubtitleLanguage(string code) =>
        !string.IsNullOrWhiteSpace(code)
        && !code.Equals("live_chat", StringComparison.OrdinalIgnoreCase);

    private static string FriendlyAudioQuality(string? formatNote)
    {
        if (string.IsNullOrWhiteSpace(formatNote))
        {
            return "Audio track";
        }

        var note = formatNote.Split(',')[0].Trim();
        return note.Length == 0 ? "Audio track" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(note);
    }

    private static StreamOption CreateSubtitleStream(string code, bool automatic) => new()
    {
        LanguageCode = code,
        Resolution = LanguageDisplayName(code),
        Format = automatic ? "AUTO" : "MANUAL",
        VideoCodec = "—",
        AudioCodec = "—",
        Size = "—",
        IsAutomaticSubtitle = automatic
    };

    private static string LanguageDisplayName(string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return "None";
        }

        var isOriginal = code.EndsWith("-orig", StringComparison.OrdinalIgnoreCase);
        var normalized = code.Replace("-orig", string.Empty, StringComparison.OrdinalIgnoreCase);
        try
        {
            var culture = CultureInfo.GetCultureInfo(normalized);
            return isOriginal ? $"{culture.EnglishName} (Original)" : culture.EnglishName;
        }
        catch (CultureNotFoundException)
        {
            var baseCode = normalized.Split('-', '_')[0];
            try
            {
                var name = CultureInfo.GetCultureInfo(baseCode).EnglishName;
                return isOriginal ? $"{name} (Original)" : name;
            }
            catch (CultureNotFoundException)
            {
                return code;
            }
        }
    }

    private static string FormatResolution(MediaFormat f)
    {
        var label = f.Height switch
        {
            >= 4320 => "4320p 8K",
            >= 2160 => "2160p 4K",
            >= 1440 => "1440p 2K",
            >= 1080 => "1080p HD",
            >= 720 => "720p HD",
            { } h => $"{h}p",
            _ => f.Resolution ?? "—"
        };
        return f.IsHdr ? $"{label} HDR" : label;
    }

    private static string ShortCodec(string? codec)
    {
        if (string.IsNullOrWhiteSpace(codec) || codec == "none")
        {
            return "—";
        }

        var c = codec.ToLowerInvariant();
        if (c.StartsWith("avc")) return "H.264";
        if (c.StartsWith("hev") || c.StartsWith("hvc")) return "H.265";
        if (c.StartsWith("vp9") || c.StartsWith("vp09")) return "VP9";
        if (c.StartsWith("av01")) return "AV1";
        if (c.StartsWith("mp4a")) return "AAC";
        if (c.StartsWith("opus")) return "Opus";
        return codec.Split('.')[0].ToUpperInvariant();
    }

    private static DetectedSourceType MapKind(MediaSourceKind kind) => kind switch
    {
        MediaSourceKind.Video => DetectedSourceType.Video,
        MediaSourceKind.Short => DetectedSourceType.Short,
        MediaSourceKind.Playlist => DetectedSourceType.Playlist,
        MediaSourceKind.Channel => DetectedSourceType.Channel,
        MediaSourceKind.Livestream => DetectedSourceType.Livestream,
        MediaSourceKind.AudioOnly => DetectedSourceType.AudioOnly,
        MediaSourceKind.Unsupported => DetectedSourceType.Unsupported,
        _ => DetectedSourceType.Invalid
    };

    private static string Truncate(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length <= max ? text : text[..max].TrimEnd() + "…";
    }
}
