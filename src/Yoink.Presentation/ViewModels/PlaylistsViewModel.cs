using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yoink.Application.Abstractions;
using Yoink.Application.Downloads;
using Yoink.Domain.Media;
using Yoink.Presentation.Extensions;
using Yoink.Presentation.Navigation;
using Yoink.Presentation.Services;
using Yoink.Presentation.ViewModels.Models;
using Yoink.Shared;
using Yoink.Shared.Validation;
using PlaylistEntry = Yoink.Presentation.ViewModels.Models.PlaylistEntry;

namespace Yoink.Presentation.ViewModels;

/// <summary>Backs the Playlists page: inspect a playlist and batch-download/queue selected entries.</summary>
public partial class PlaylistsViewModel : ObservableObject, IRefreshablePage
{
    private readonly IMediaInspector _inspector;
    private readonly DownloadCoordinator _coordinator;
    private readonly ISettingsService _settings;
    private readonly ISystemAccess _system;
    private readonly INavigationService _navigation;
    private readonly ILibraryRepository _library;
    private readonly ICollectionView _filteredEntries;
    private static readonly TimeSpan ListingMaxAge = TimeSpan.FromMinutes(15);
    private DownloadPreferences _preferences;
    private CancellationTokenSource? _inspection;
    private bool _isChangingSelection;

    public PlaylistsViewModel(
        IMediaInspector inspector,
        DownloadCoordinator coordinator,
        ISettingsService settings,
        ISystemAccess system,
        INavigationService navigation,
        ILibraryRepository library)
    {
        _inspector = inspector;
        _coordinator = coordinator;
        _settings = settings;
        _system = system;
        _navigation = navigation;
        _library = library;

        _preferences = DownloadPreferences.From(settings.Current);
        _outputFolder = _preferences.OutputFolder;
        _commonFormat = _preferences.VideoContainer;
        _videoQuality = _preferences.VideoQuality;
        _subtitleLanguage = _preferences.Subtitles;
        _filteredEntries = CollectionViewSource.GetDefaultView(Entries);
        _filteredEntries.Filter = FilterEntry;
    }

    public Task RefreshIfChangedAsync()
    {
        var next = DownloadPreferences.From(_settings.Current);
        OutputFolder = DownloadPreferences.Follow(OutputFolder, _preferences.OutputFolder, next.OutputFolder);
        CommonFormat = DownloadPreferences.Follow(CommonFormat, _preferences.VideoContainer, next.VideoContainer);
        if (!IsAudio) VideoQuality = DownloadPreferences.Follow(VideoQuality, _preferences.VideoQuality, next.VideoQuality);
        SubtitleLanguage = DownloadPreferences.Follow(SubtitleLanguage, _preferences.Subtitles, next.Subtitles);
        _preferences = next;
        return Task.CompletedTask;
    }

    [ObservableProperty] private string _playlistUrl = string.Empty;
    [ObservableProperty] private string _playlistThumbnailUrl = string.Empty;
    [ObservableProperty] private string _playlistTitle = "No playlist loaded";
    [ObservableProperty] private string _creator = string.Empty;
    [ObservableProperty] private string _videoCountText = "0 videos";
    [ObservableProperty] private string _totalDurationText = "—";
    [ObservableProperty] private string _visibility = "—";
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowEmptyState), nameof(ShowSkeleton))] private bool _isInspecting;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowEmptyState), nameof(ShowSkeleton))] private bool _hasPlaylist;
    public bool ShowEmptyState => !HasPlaylist && !IsInspecting;
    public bool ShowSkeleton => !HasPlaylist && IsInspecting;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isDetectedTypeValid;

    public string DetectedTypeDisplay => IsDetectedTypeValid ? "Playlist" : (string.IsNullOrWhiteSpace(PlaylistUrl) ? "—" : "Invalid");

    partial void OnIsDetectedTypeValidChanged(bool value) => OnPropertyChanged(nameof(DetectedTypeDisplay));

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private PlaylistFilter _selectedFilter = PlaylistFilter.All;

    [ObservableProperty] private bool _skipAlreadyDownloaded = true;
    [ObservableProperty] private bool _skipPrivateVideos = true;
    [ObservableProperty] private bool _skipUnavailableVideos;

    [ObservableProperty] private string _commonFormat;
    [ObservableProperty] private string _videoQuality;
    [ObservableProperty] private string _subtitleLanguage;
    [ObservableProperty] private string _namingTemplate = "%(playlist_index)02d - %(title)s [%(id)s].%(ext)s";
    [ObservableProperty] private string _outputFolder = string.Empty;
    [ObservableProperty] private bool _createSubfolder = true;
    [ObservableProperty] private string _numberingPattern = "Sequential (01, 02, 03)";

    public BulkObservableCollection<PlaylistEntry> Entries { get; } = new();
    public ICollectionView FilteredEntries => _filteredEntries;

    public IReadOnlyList<string> FormatOptions => DownloadOptions.AllContainers;
    public IReadOnlyList<string> VideoQualityOptions => DownloadOptions.QualitiesFor(CommonFormat);
    public IReadOnlyList<string> SubtitleOptions => DownloadOptions.SubtitleLanguages;
    public bool IsAudio => DownloadOptions.IsAudio(CommonFormat);
    public bool ShowSubtitles => !IsAudio;

    partial void OnCommonFormatChanged(string? oldValue, string newValue)
    {
        if (oldValue is not null && DownloadOptions.IsAudio(oldValue) == IsAudio) return;
        OnPropertyChanged(nameof(VideoQualityOptions));
        OnPropertyChanged(nameof(IsAudio));
        OnPropertyChanged(nameof(ShowSubtitles));
        VideoQuality = IsAudio ? _preferences.AudioQuality : _preferences.VideoQuality;
    }
    public ObservableCollection<string> NumberingOptions { get; } =
        new() { "Sequential (01, 02, 03)", "Plain (1, 2, 3)", "None" };

    public int TotalCount => Entries.Count;
    public int AvailableCount => Entries.Count(e => e.Availability == PlaylistEntryAvailability.Available);
    public int UnavailableCount => Entries.Count(e => e.Availability != PlaylistEntryAvailability.Available);
    public int SelectedCount => Entries.Count(e => e.IsSelected);
    public bool HasSelection => Entries.Any(e => e.IsSelected);

    private void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaylistEntry.IsSelected) && !_isChangingSelection) RaiseSelectionChanged();
    }

    private bool FilterEntry(object obj)
    {
        if (obj is not PlaylistEntry entry)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(SearchText) && !entry.Title.Contains(SearchText, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return SelectedFilter switch
        {
            PlaylistFilter.Available => entry.Availability == PlaylistEntryAvailability.Available,
            PlaylistFilter.Unavailable => entry.Availability != PlaylistEntryAvailability.Available,
            PlaylistFilter.Selected => entry.IsSelected,
            _ => true
        };
    }

    [RelayCommand]
    private void SelectFilter(PlaylistFilter filter)
    {
        SelectedFilter = filter;
        _filteredEntries.SafeRefresh();
    }

    partial void OnSearchTextChanged(string value) => _filteredEntries.SafeRefresh();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task Inspect()
    {
        if (string.IsNullOrWhiteSpace(PlaylistUrl))
        {
            StatusMessage = "Paste a playlist URL first.";
            return;
        }

        // Inspecting a playlist that is already open means the user wants the current version of it.
        var refresh = HasPlaylist;
        _inspection?.Cancel();
        using var inspection = new CancellationTokenSource();
        _inspection = inspection;
        var url = PlaylistUrl.Trim();
        IsInspecting = true;
        StatusMessage = refresh ? "Refreshing playlist…" : "Inspecting playlist…";
        try
        {
            if (!refresh && await _inspector.GetCachedPlaylistAsync(url, ct: inspection.Token) is { } saved)
            {
                inspection.Token.ThrowIfCancellationRequested();
                ApplyPlaylist(saved.Playlist);
                StatusMessage = string.Empty;
                if (saved.IsFresh(ListingMaxAge)) return;
                StatusMessage = "Checking for changes…";
            }

            var result = await _inspector.InspectPlaylistAsync(url, ct: inspection.Token);
            inspection.Token.ThrowIfCancellationRequested();
            if (result.IsFailure)
            {
                var error = result.Error ?? "Playlist inspection failed.";
                StatusMessage = HasPlaylist ? $"Could not refresh, so this list may be out of date. {error}" : error;
                return;
            }

            ApplyPlaylist(result.Value!);
            StatusMessage = Entries.Count == 0 ? "This playlist has no videos." : string.Empty;
        }
        catch (OperationCanceledException) when (inspection.IsCancellationRequested)
        {
            // The link changed; whatever replaced it owns the page now.
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_inspection, inspection)) StatusMessage = $"Could not inspect playlist: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_inspection, inspection))
            {
                _inspection = null;
                IsInspecting = false;
            }
        }
    }

    partial void OnPlaylistUrlChanged(string value)
    {
        var sanitized = TextSanitizer.TruncateToSingleLine(value);
        if (sanitized != value)
        {
            PlaylistUrl = sanitized;
            return;
        }

        IsDetectedTypeValid = !string.IsNullOrWhiteSpace(value) && (value.Contains("list=", StringComparison.OrdinalIgnoreCase) || value.Contains("/playlist", StringComparison.OrdinalIgnoreCase) || _inspector.DetectKind(value) == MediaSourceKind.Playlist);
        OnPropertyChanged(nameof(DetectedTypeDisplay));
        _inspection?.Cancel();
        if (HasPlaylist || IsInspecting)
        {
            HasPlaylist = false;
            PlaylistThumbnailUrl = string.Empty;
            PlaylistTitle = "No playlist loaded";
            Creator = string.Empty;
            VideoCountText = "0 videos";
            TotalDurationText = "—";
            foreach (var entry in Entries) entry.PropertyChanged -= OnEntryPropertyChanged;
            Entries.ReplaceAll(Array.Empty<PlaylistEntry>());
            RaiseCountsChanged();
            StatusMessage = "Link changed. Inspect it to load the new playlist.";
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task Paste()
    {
        var text = _system.ReadClipboardText();
        if (string.IsNullOrWhiteSpace(text)) return;
        PlaylistUrl = TextSanitizer.TruncateToSingleLine(text);
        await Inspect();
    }

    [RelayCommand]
    private void SelectAll() => SetSelection(true);

    [RelayCommand]
    private void ClearSelection() => SetSelection(false);

    private void SetSelection(bool selected)
    {
        _isChangingSelection = true;
        foreach (var entry in Entries) entry.IsSelected = selected;
        _isChangingSelection = false;
        RaiseSelectionChanged();
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
    }

    [RelayCommand]
    private async Task DownloadSelected() => await EnqueueSelected(start: true);

    [RelayCommand]
    private async Task AddSelectedToQueue() => await EnqueueSelected(start: false);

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
    private void InsertTemplateVariable(string token) => NamingTemplate += token;

    private async Task EnqueueSelected(bool start)
    {
        var selected = Entries.Where(e => e.IsSelected).ToList();
        if (selected.Count == 0)
        {
            StatusMessage = "Select at least one video.";
            return;
        }

        HashSet<string> already = new(StringComparer.OrdinalIgnoreCase);
        if (SkipAlreadyDownloaded)
        {
            var lib = await _library.GetAllAsync();
            already = lib.Select(l => l.SourceUrl).Where(u => !string.IsNullOrWhiteSpace(u))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        var settings = _settings.Current;
        var folder = OutputFolder;
        if (CreateSubfolder && PlaylistTitle is not ("No playlist loaded" or ""))
        {
            folder = Path.Combine(OutputFolder, FileNaming.SanitizeSegment(PlaylistTitle));
        }

        var choice = new BatchChoice(CommonFormat, VideoQuality, SubtitleLanguage, folder);
        var enqueued = 0;
        foreach (var entry in selected)
        {
            if (string.IsNullOrWhiteSpace(entry.Url)
                || (SkipUnavailableVideos && entry.Availability == PlaylistEntryAvailability.Unavailable)
                || (SkipPrivateVideos && entry.Availability == PlaylistEntryAvailability.Private)
                || already.Contains(entry.Url))
            {
                continue;
            }

            var request = DownloadOptions.CreateRequest(settings, entry.Url, entry.Title, choice,
                PlaylistFileNaming.Resolve(NamingTemplate, entry.Index, NumberingPattern));
            _coordinator.Enqueue(request, new EnqueueInfo(entry.Title, entry.Channel, VideoQuality, CommonFormat, entry.ThumbnailUrl), start);
            enqueued++;
        }

        var skipped = selected.Count - enqueued;
        var skippedText = skipped > 0 ? $" Skipped {skipped} already downloaded or unavailable." : string.Empty;
        StatusMessage = enqueued == 0
            ? $"Nothing was added.{skippedText}"
            : $"{(start ? "Started" : "Added")} {enqueued} {(enqueued == 1 ? "download" : "downloads")}.{skippedText}";
        if (enqueued > 0 && start) _navigation.Navigate(AppPage.Queue);
    }

    private void ApplyPlaylist(PlaylistMetadata m)
    {
        // Refreshing must not bring back videos the user already unticked.
        var unticked = Entries.Where(e => !e.IsSelected).Select(e => e.Url).ToHashSet(StringComparer.Ordinal);
        foreach (var e in Entries) e.PropertyChanged -= OnEntryPropertyChanged;

        PlaylistThumbnailUrl = m.ThumbnailUrl ?? m.Entries.FirstOrDefault(e => !string.IsNullOrEmpty(e.ThumbnailUrl))?.ThumbnailUrl ?? string.Empty;
        PlaylistTitle = m.Title;
        IsDetectedTypeValid = true;
        OnPropertyChanged(nameof(DetectedTypeDisplay));
        Creator = m.Uploader ?? string.Empty;
        Visibility = string.IsNullOrWhiteSpace(m.Availability) ? "Public" : Capitalize(m.Availability!);
        Description = m.Description ?? string.Empty;
        VideoCountText = m.Entries.Count == 1 ? "1 video" : $"{m.Entries.Count} videos";

        var totalSeconds = m.Entries.Sum(e => e.DurationSeconds ?? 0);
        TotalDurationText = Formatting.Eta(totalSeconds);

        var entries = new List<PlaylistEntry>(m.Entries.Count);
        var i = 0;
        foreach (var e in m.Entries)
        {
            i++;
            var entry = new PlaylistEntry
            {
                Index = i,
                Title = e.Title,
                Duration = Formatting.Duration(e.DurationSeconds),
                Channel = e.Uploader ?? m.Uploader ?? string.Empty,
                Availability = MapAvailability(e.Availability),
                ThumbnailUrl = e.ThumbnailUrl ?? string.Empty,
                IsSelected = !unticked.Contains(e.Url)
            };
            entry.Url = e.Url;
            entry.PropertyChanged += OnEntryPropertyChanged;
            entries.Add(entry);
        }

        Entries.ReplaceAll(entries);
        HasPlaylist = true;
        RaiseCountsChanged();
    }

    private void RaiseCountsChanged()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(AvailableCount));
        OnPropertyChanged(nameof(UnavailableCount));
        RaiseSelectionChanged();
    }

    private static PlaylistEntryAvailability MapAvailability(string availability) => availability.ToLowerInvariant() switch
    {
        "available" or "public" or "unlisted" => PlaylistEntryAvailability.Available,
        "private" or "needs_auth" or "premium_only" or "subscriber_only" => PlaylistEntryAvailability.Private,
        _ => PlaylistEntryAvailability.Unavailable
    };

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
