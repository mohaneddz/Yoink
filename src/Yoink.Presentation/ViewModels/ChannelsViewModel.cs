using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yoink.Application.Abstractions;
using Yoink.Application.Downloads;
using Yoink.Domain.Entities;
using Yoink.Domain.Media;
using Yoink.Presentation.Extensions;
using Yoink.Presentation.Navigation;
using Yoink.Presentation.Services;
using Yoink.Presentation.ViewModels.Models;
using Yoink.Shared;
using Yoink.Shared.Validation;

namespace Yoink.Presentation.ViewModels;

/// <summary>Backs the Channels page: follow channels, review uploads, and queue their content.</summary>
public partial class ChannelsViewModel : ObservableObject
{
    private readonly ISavedChannelRepository _repository;
    private readonly IMediaInspector _inspector;
    private readonly DownloadCoordinator _coordinator;
    private readonly ISettingsService _settings;
    private readonly ISystemAccess _system;
    private readonly INavigationService _navigation;
    private readonly ILibraryRepository _library;
    /// <summary>Uploads fetched per tab at a time. The watcher uses the same number so its checks fill the cache for this page.</summary>
    internal const int PageSize = 50;

    private static readonly TimeSpan ListingMaxAge = TimeSpan.FromMinutes(5);
    private CancellationTokenSource? _uploadsLoad;
    private SavedChannel? _uploadsChannel;

    public ChannelsViewModel(
        ISavedChannelRepository repository,
        IMediaInspector inspector,
        DownloadCoordinator coordinator,
        ISettingsService settings,
        ISystemAccess system,
        INavigationService navigation,
        ILibraryRepository library)
    {
        _repository = repository;
        _inspector = inspector;
        _coordinator = coordinator;
        _settings = settings;
        _system = system;
        _navigation = navigation;
        _library = library;
        _uploadsView = CollectionViewSource.GetDefaultView(Uploads);
        _uploadsView.Filter = FilterUpload;
        Channels.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoChannels));
        _ = LoadAsync();
    }

    [ObservableProperty] private string _addChannelUrl = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNoChannels))] private bool _isLoadingChannels = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBusy))] private bool _isAddingChannel;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBusy), nameof(ShowUploadsSkeleton), nameof(ShowNoUploads))]
    private bool _isLoadingUploads;
    [ObservableProperty] private string _uploadsMessage = string.Empty;
    [ObservableProperty] private bool _canLoadMore;

    public bool IsBusy => IsAddingChannel || IsLoadingUploads;
    public bool HasNoChannels => !IsLoadingChannels && Channels.Count == 0;
    public int VisibleUploadCount => (_uploadsView as CollectionView)?.Count ?? Uploads.Count;
    public bool ShowUploadsSkeleton => IsLoadingUploads && VisibleUploadCount == 0;
    public bool ShowNoUploads => !IsLoadingUploads && VisibleUploadCount == 0;

    private readonly ICollectionView _uploadsView;
    private int _uploadLimit = PageSize;

    public ObservableCollection<SavedChannel> Channels { get; } = new();
    public BulkObservableCollection<ChannelUpload> Uploads { get; } = new();
    public ICollectionView UploadsView => _uploadsView;

    [ObservableProperty] private SavedChannel? _selectedChannel;
    [ObservableProperty] private string _selectedTab = "Recent Uploads";

    public int SelectedUploadCount => Uploads.Count(u => u.IsSelected);
    public bool HasSelectedUploads => Uploads.Any(u => u.IsSelected);

    /// <summary>Preset defaults used to seed the "Download selected" dialog.</summary>
    public string PresetFormatText => _settings.Current.PreferredVideoContainer.ToUpperInvariant();
    public string PresetFolderText => _settings.Current.DefaultDownloadFolder;

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedUploadCount));
        OnPropertyChanged(nameof(HasSelectedUploads));
    }

    [RelayCommand]
    private void SelectTab(string tab) => SelectedTab = tab;

    partial void OnSelectedTabChanged(string value)
    {
        _uploadsView.SafeRefresh();
        RaiseUploadsChanged();
    }

    private void RaiseUploadsChanged()
    {
        OnPropertyChanged(nameof(VisibleUploadCount));
        OnPropertyChanged(nameof(ShowUploadsSkeleton));
        OnPropertyChanged(nameof(ShowNoUploads));
        RaiseSelectionChanged();
    }

    private bool FilterUpload(object obj)
    {
        if (obj is not ChannelUpload upload)
        {
            return false;
        }

        return SelectedTab?.ToLowerInvariant() switch
        {
            "videos" => upload.Type == ChannelUploadType.Video,
            "shorts" => upload.Type == ChannelUploadType.Short,
            "livestreams" => upload.Type == ChannelUploadType.Live,
            "playlists" => upload.Type == ChannelUploadType.Playlist,
            _ => true
        };
    }

    [RelayCommand]
    private async Task LoadMore()
    {
        if (IsLoadingUploads) return;
        if (SelectedChannel is not null)
        {
            _uploadLimit += PageSize;
            await LoadUploadsAsync(SelectedChannel);
        }
    }

    [RelayCommand]
    private async Task SelectChannel(SavedChannel channel)
    {
        SelectedChannel = channel;
        await LoadUploadsAsync(channel);
    }

    partial void OnSelectedChannelChanged(SavedChannel? value)
    {
        foreach (var c in Channels)
        {
            c.IsSelected = c == value;
        }
    }

    public async Task LoadAsync()
    {
        IsLoadingChannels = true;
        try
        {
            var entries = await _repository.GetAllAsync();
            Channels.Clear();
            foreach (var e in entries) Channels.Add(Map(e));
        }
        catch (Exception ex) { StatusMessage = $"Could not load channels: {ex.Message}"; }
        finally { IsLoadingChannels = false; }

        if (Channels.Count > 0)
        {
            await SelectChannel(Channels[0]);
        }
    }

    partial void OnAddChannelUrlChanged(string value)
    {
        var sanitized = TextSanitizer.TruncateToSingleLine(value);
        if (sanitized != value)
        {
            AddChannelUrl = sanitized;
        }
    }

    [RelayCommand]
    private async Task AddChannel()
    {
        if (IsAddingChannel) return;
        var raw = TextSanitizer.TruncateToSingleLine(AddChannelUrl);
        if (string.IsNullOrWhiteSpace(raw))
        {
            StatusMessage = "Paste a channel URL first.";
            return;
        }

        var url = TextSanitizer.NormalizeChannelInput(raw);
        var baseCandidate = StripTabSuffix(url);

        if (Channels.Any(c => string.Equals(c.ChannelUrl, url, StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(c.ChannelUrl, baseCandidate, StringComparison.OrdinalIgnoreCase)))
        {
            StatusMessage = "Channel already saved.";
            return;
        }

        IsAddingChannel = true;
        StatusMessage = "Fetching channel…";
        SavedChannel channel;
        try
        {
            // Try videos tab first for yt-dlp flat-playlist metadata, fallback to base and raw url
            var result = await _inspector.InspectPlaylistAsync($"{baseCandidate}/videos", limit: PageSize);
            if (HasNoListing(result))
            {
                result = await _inspector.InspectPlaylistAsync(baseCandidate, limit: PageSize);
            }
            if (HasNoListing(result))
            {
                result = await _inspector.InspectPlaylistAsync(url, limit: PageSize);
            }

            if (result.IsFailure)
            {
                StatusMessage = result.Error ?? "Could not fetch channel.";
                return;
            }

            var meta = result.Value!;
            var resolvedChannelUrl = NormalizeChannelUrl(meta.ChannelUrl) ?? baseCandidate;
            var entry = new SavedChannelEntry
            {
                ChannelUrl = resolvedChannelUrl,
                ChannelId = meta.ChannelId ?? string.Empty,
                Name = !string.IsNullOrWhiteSpace(meta.Title) ? meta.Title : (meta.Uploader ?? "Channel"),
                Handle = meta.Uploader ?? string.Empty,
                Verified = false,
                VideoCount = meta.Entries.Count,
                RecentUploadIdsJson = ChannelUploadTracker.Compare(null, meta.Entries).Snapshot,
                SubscriberCount = meta.SubscriberCount ?? 0,
                Description = meta.Description ?? string.Empty,
                AvatarUrl = meta.ThumbnailUrl ?? string.Empty,
                AddedAt = DateTimeOffset.Now,
                LastCheckedAt = DateTimeOffset.Now
            };
            await _repository.AddAsync(entry);

            channel = Map(entry);
            Channels.Add(channel);
            AddChannelUrl = string.Empty;
            StatusMessage = $"Added {channel.Name}.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not add channel.", ex);
            StatusMessage = $"Could not add this channel: {ex.Message}";
            return;
        }
        finally
        {
            IsAddingChannel = false;
        }

        await SelectChannel(channel);
    }

    private static bool HasNoListing(Result<PlaylistMetadata> result) => result.IsFailure || result.Value!.Entries.Count == 0;

    private static readonly (string Suffix, ChannelUploadType Type)[] ChannelTabs =
    {
        ("videos", ChannelUploadType.Video),
        ("shorts", ChannelUploadType.Short),
        ("streams", ChannelUploadType.Live),
        ("playlists", ChannelUploadType.Playlist)
    };

    [RelayCommand]
    private async Task RefreshUploads()
    {
        if (SelectedChannel is not null) await LoadUploadsAsync(SelectedChannel, forceRefresh: true);
    }

    /// <summary>
    /// Shows saved listings right away, then refreshes only the tabs that are old or missing. Each tab
    /// appears as soon as it arrives instead of waiting for the slowest one.
    /// </summary>
    private async Task LoadUploadsAsync(SavedChannel channel, bool forceRefresh = false)
    {
        _uploadsLoad?.Cancel();
        using var load = new CancellationTokenSource();
        _uploadsLoad = load;
        if (!ReferenceEquals(_uploadsChannel, channel))
        {
            _uploadsChannel = channel;
            _uploadLimit = PageSize;
            CanLoadMore = false;
            Uploads.ReplaceAll(Array.Empty<ChannelUpload>());
        }

        UploadsMessage = string.Empty;
        IsLoadingUploads = true;
        RaiseUploadsChanged();
        try
        {
            if (string.IsNullOrWhiteSpace(channel.ChannelUrl))
            {
                UploadsMessage = "This channel has no link to load uploads from.";
                return;
            }

            var downloaded = (await _library.GetAllAsync(load.Token)).Select(entry => entry.SourceUrl)
                .Where(url => !string.IsNullOrEmpty(url)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var baseUrl = StripTabSuffix(channel.ChannelUrl);
            var limit = _uploadLimit;
            var urls = ChannelTabs.Select(tab => $"{baseUrl}/{tab.Suffix}").ToArray();

            var saved = await Task.WhenAll(urls.Select(url => _inspector.GetCachedPlaylistAsync(url, limit, load.Token)));
            load.Token.ThrowIfCancellationRequested();
            var tabs = saved.Select(listing => listing?.Playlist).ToArray();
            if (tabs.Any(tab => tab is not null)) ShowUploads(tabs, downloaded, limit);

            var pending = Enumerable.Range(0, urls.Length)
                .Where(i => forceRefresh || saved[i] is null || !saved[i]!.IsFresh(ListingMaxAge))
                .Select(async i => (Index: i, Result: await _inspector.InspectPlaylistAsync(urls[i], limit, load.Token)))
                .ToList();
            string? error = null;
            while (pending.Count > 0)
            {
                var finished = await Task.WhenAny(pending);
                pending.Remove(finished);
                var (index, result) = await finished;
                load.Token.ThrowIfCancellationRequested();
                if (result.IsFailure)
                {
                    error ??= result.Error ?? "The source did not respond.";
                    continue;
                }

                tabs[index] = result.Value;
                ShowUploads(tabs, downloaded, limit);
                if (ChannelTabs[index].Type == ChannelUploadType.Video) await SaveCheckAsync(channel, result.Value!);
            }

            if (error is null) return;
            if (tabs.All(tab => tab is null)) UploadsMessage = $"Could not load uploads. {error}";
            else StatusMessage = "Some uploads could not be refreshed, so this list may be out of date.";
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
            // Another channel was selected; its own load owns the list now.
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not load channel uploads.", ex);
            if (ReferenceEquals(_uploadsLoad, load)) UploadsMessage = $"Could not load uploads. {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_uploadsLoad, load))
            {
                _uploadsLoad = null;
                IsLoadingUploads = false;
                if (UploadsMessage.Length == 0) UploadsMessage = "Nothing here yet. Try another tab or refresh the uploads.";
                RaiseUploadsChanged();
            }
        }
    }

    private void ShowUploads(IReadOnlyList<PlaylistMetadata?> tabs, HashSet<string> downloaded, int limit)
    {
        // Rows already on screen are reused so selections and seen marks survive a refresh.
        var shown = Uploads.GroupBy(upload => (upload.Type, upload.Url)).ToDictionary(group => group.Key, group => group.First());
        var merged = new List<ChannelUpload>();
        for (var i = 0; i < tabs.Count; i++)
        {
            foreach (var entry in tabs[i]?.Entries ?? Array.Empty<Yoink.Domain.Media.PlaylistEntry>())
            {
                var type = ChannelTabs[i].Type;
                if (!shown.TryGetValue((type, entry.Url), out var upload))
                {
                    upload = new ChannelUpload { Type = type, Url = entry.Url };
                    upload.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName == nameof(ChannelUpload.IsSelected)) RaiseSelectionChanged();
                    };
                }

                upload.Title = entry.Title;
                upload.ThumbnailUrl = entry.ThumbnailUrl ?? string.Empty;
                upload.UploadDate = entry.UploadDate;
                upload.DateText = Formatting.RelativeDate(entry.UploadDate);
                upload.DurationText = Formatting.Duration(entry.DurationSeconds);
                upload.ViewsText = entry.ViewCount is { } views ? $"{Formatting.Count(views)} views" : string.Empty;
                upload.Downloaded |= downloaded.Contains(entry.Url);
                upload.IsSeen |= upload.Downloaded;
                merged.Add(upload);
            }
        }

        Uploads.ReplaceAll(merged.OrderByDescending(upload => upload.UploadDate ?? DateOnly.MinValue).ToList());
        CanLoadMore = tabs.Any(tab => tab?.Entries.Count >= limit);
        RaiseUploadsChanged();
    }

    private async Task SaveCheckAsync(SavedChannel channel, PlaylistMetadata uploads)
    {
        channel.LastCheckedAtRaw = DateTimeOffset.Now;
        channel.LastCheckedText = Formatting.ShortDate(channel.LastCheckedAtRaw);
        ApplyCheckFrequency(channel);
        var entry = (await _repository.GetAllAsync()).FirstOrDefault(item => item.Id == channel.EntryId);
        if (entry is null) return;
        entry.LastCheckedAt = channel.LastCheckedAtRaw;
        // These uploads are on screen now, so the watcher should not announce them as new.
        entry.RecentUploadIdsJson = ChannelUploadTracker.Compare(entry.RecentUploadIdsJson, uploads.Entries).Snapshot;
        await _repository.UpdateAsync(entry);
    }

    private static string StripTabSuffix(string channelUrl)
    {
        var trimmed = channelUrl.Trim().TrimEnd('/');
        return TabSuffixRegex().Replace(trimmed, string.Empty);
    }

    private static string? NormalizeChannelUrl(string? channelUrl) =>
        string.IsNullOrWhiteSpace(channelUrl) ? null : StripTabSuffix(channelUrl);

    [System.Text.RegularExpressions.GeneratedRegex(@"/(videos|shorts|streams|playlists|about|community)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex TabSuffixRegex();

    [RelayCommand]
    private void AddSelectedToQueue()
    {
        var selected = Uploads.Where(u => u.IsSelected).ToList();
        if (selected.Count == 0)
        {
            StatusMessage = "Select uploads to queue.";
            return;
        }

        foreach (var upload in selected)
        {
            Enqueue(upload, start: false);
        }

        StatusMessage = $"{selected.Count} added to queue.";
        _navigation.Navigate(AppPage.Queue);
    }

    /// <summary>
    /// Queues every selected upload and starts them immediately in the current preset. Invoked by the
    /// Channels page after the user confirms the "Download selected" dialog.
    /// </summary>
    public void DownloadSelected(BatchDownloadOptions options)
    {
        var selected = Uploads.Where(u => u.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        foreach (var upload in selected)
        {
            Enqueue(upload, start: true, options);
        }

        StatusMessage = $"Downloading {selected.Count} {(selected.Count == 1 ? "video" : "videos")}…";
        _navigation.Navigate(AppPage.Queue);
    }

    [RelayCommand]
    private void DownloadLatest()
    {
        var latest = Uploads.FirstOrDefault(u => u.Type != ChannelUploadType.Live);
        if (latest is null)
        {
            StatusMessage = "No uploads to download.";
            return;
        }

        Enqueue(latest, start: true);
        _navigation.Navigate(AppPage.Queue);
    }

    [RelayCommand]
    private void DownloadUpload(ChannelUpload? upload)
    {
        if (upload is null) return;
        if (string.IsNullOrWhiteSpace(upload.Url)) { StatusMessage = "This upload has no downloadable URL."; return; }
        Enqueue(upload, start: true);
        StatusMessage = $"Downloading {upload.Title}…";
        _navigation.Navigate(AppPage.Queue);
    }

    [RelayCommand]
    private void QueueUpload(ChannelUpload? upload)
    {
        if (upload is null) return;
        if (string.IsNullOrWhiteSpace(upload.Url)) { StatusMessage = "This upload has no downloadable URL."; return; }
        Enqueue(upload, start: false);
        StatusMessage = $"Added {upload.Title} to queue.";
        _navigation.Navigate(AppPage.Queue);
    }

    private void Enqueue(ChannelUpload upload, bool start, BatchDownloadOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(upload.Url))
        {
            return;
        }

        var settings = _settings.Current;
        var isAudio = options?.IsAudio == true;
        var outputFolder = string.IsNullOrWhiteSpace(options?.OutputFolder) ? settings.DefaultDownloadFolder : options.OutputFolder;

        DownloadRequest request;
        string container;
        if (isAudio)
        {
            container = string.IsNullOrWhiteSpace(options?.Container) ? settings.PreferredAudioContainer : options!.Container;
            request = new DownloadRequest
            {
                Url = upload.Url,
                Kind = DownloadKind.Audio,
                AudioContainer = container.ToLowerInvariant(),
                AudioQuality = MapAudioQuality(options?.Quality),
                OutputFolder = outputFolder,
                FilenameTemplate = settings.FilenameTemplate,
                EmbedMetadata = true,
                EmbedThumbnail = true,
                CookiesFile = settings.CookiesFile,
                Proxy = settings.Proxy,
                SpeedLimitKbps = settings.DownloadSpeedLimitKbps,
                KnownTitle = upload.Title
            };
        }
        else
        {
            container = string.IsNullOrWhiteSpace(options?.Container) ? settings.PreferredVideoContainer : options!.Container;
            var embedSubtitles = !string.IsNullOrWhiteSpace(options?.SubtitleLanguage) && options.SubtitleLanguage != "None";
            request = new DownloadRequest
            {
                Url = upload.Url,
                Kind = DownloadKind.Video,
                MaxHeight = ParseHeight(options?.Quality),
                VideoContainer = container.ToLowerInvariant(),
                AudioContainer = settings.PreferredAudioContainer,
                OutputFolder = outputFolder,
                FilenameTemplate = settings.FilenameTemplate,
                EmbedMetadata = true,
                EmbedSubtitles = embedSubtitles,
                SubtitleLanguages = MapSubtitleLang(options?.SubtitleLanguage),
                CookiesFile = settings.CookiesFile,
                Proxy = settings.Proxy,
                SpeedLimitKbps = settings.DownloadSpeedLimitKbps,
                KnownTitle = upload.Title
            };
        }

        var qualityLabel = string.IsNullOrWhiteSpace(options?.Quality) ? "Best" : options.Quality;
        _coordinator.Enqueue(request, new EnqueueInfo(upload.Title, SelectedChannel?.Name ?? string.Empty, qualityLabel, container.ToUpperInvariant(), upload.ThumbnailUrl), start);
        upload.Downloaded = true;
        upload.IsSeen = true;
    }

    private static string MapAudioQuality(string? label) => label switch
    {
        null or "Best" => "0",
        _ => new string(label.TakeWhile(char.IsDigit).ToArray()) is { Length: > 0 } k ? $"{k}K" : "0"
    };

    private static int ParseHeight(string? quality)
    {
        if (string.IsNullOrWhiteSpace(quality))
        {
            return 0;
        }

        var digits = new string(quality.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var h) ? h : 0;
    }

    private static string MapSubtitleLang(string? label) => label switch
    {
        null or "None" or "English" => "en.*",
        "All" => ".*",
        "Spanish" => "es.*",
        "French" => "fr.*",
        "German" => "de.*",
        "Japanese" => "ja.*",
        _ => $"{label}.*"
    };

    [RelayCommand]
    private void SelectUnseen()
    {
        foreach (var upload in Uploads)
        {
            upload.IsSelected = !upload.IsSeen && !upload.Downloaded;
        }
        RaiseSelectionChanged();
    }

    [RelayCommand]
    private void SelectAll()
    {
        var allSelected = Uploads.Count > 0 && Uploads.All(u => u.IsSelected);
        foreach (var upload in Uploads)
        {
            upload.IsSelected = !allSelected;
        }
        RaiseSelectionChanged();
    }

    [RelayCommand]
    private void MarkAllAsSeen()
    {
        foreach (var upload in Uploads)
        {
            upload.IsSeen = true;
        }
        StatusMessage = "All uploads marked as seen.";
    }

    [RelayCommand]
    private void ToggleSeen(ChannelUpload? upload)
    {
        if (upload is not null)
        {
            upload.IsSeen = !upload.IsSeen;
        }
    }

    [RelayCommand]
    private async Task UnfollowChannel()
    {
        if (SelectedChannel is not { } channel)
        {
            return;
        }

        try
        {
            if (channel.EntryId > 0) await _repository.DeleteAsync(channel.EntryId);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not unfollow {channel.Name}: {ex.Message}";
            return;
        }

        _uploadsLoad?.Cancel();
        Channels.Remove(channel);
        Uploads.ReplaceAll(Array.Empty<ChannelUpload>());
        CanLoadMore = false;
        RaiseUploadsChanged();
        StatusMessage = $"Unfollowed {channel.Name}.";
        SelectedChannel = Channels.FirstOrDefault();
        if (SelectedChannel is not null)
        {
            await LoadUploadsAsync(SelectedChannel);
        }
    }

    [RelayCommand]
    private void OpenChannel()
    {
        if (!string.IsNullOrWhiteSpace(SelectedChannel?.ChannelUrl))
        {
            _system.OpenUrl(SelectedChannel.ChannelUrl);
        }
    }

    public ObservableCollection<int> CheckFrequencyOptions { get; } = new() { 1, 3, 6, 12, 24 };

    [RelayCommand]
    private async Task SetCheckFrequency(int hours)
    {
        if (SelectedChannel is null || hours <= 0)
        {
            return;
        }

        SelectedChannel.CheckFrequencyHours = hours;
        ApplyCheckFrequency(SelectedChannel);

        if (SelectedChannel.EntryId > 0)
        {
            var entries = await _repository.GetAllAsync();
            var entry = entries.FirstOrDefault(x => x.Id == SelectedChannel.EntryId);
            if (entry is not null)
            {
                entry.CheckFrequencyHours = hours;
                await _repository.UpdateAsync(entry);
            }
        }
    }

    private static void ApplyCheckFrequency(SavedChannel channel)
    {
        channel.CheckFrequencyText = FormatFrequency(channel.CheckFrequencyHours);
        channel.NextCheckText = ComputeNextCheck(channel);
    }

    internal static string FormatFrequency(int hours) => hours switch
    {
        1 => "1 hour",
        24 => "24 hours (daily)",
        _ => $"{hours} hours"
    };

    private static string ComputeNextCheck(SavedChannel channel) =>
        channel.LastCheckedAtRaw is { } last ? Formatting.ShortDate(last.AddHours(channel.CheckFrequencyHours)) : "Pending";

    private static SavedChannel Map(SavedChannelEntry e)
    {
        var channel = new SavedChannel
        {
            EntryId = e.Id,
            ChannelUrl = e.ChannelUrl,
            Name = e.Name,
            Handle = e.Handle,
            Initial = string.IsNullOrEmpty(e.Name) ? "?" : e.Name[..1].ToUpperInvariant(),
            AvatarUrl = e.AvatarUrl,
            Verified = e.Verified,
            SubscriberCountText = e.SubscriberCount > 0 ? Formatting.Count(e.SubscriberCount) : "—",
            Description = e.Description,
            LastCheckedAtRaw = e.LastCheckedAt,
            LastCheckedText = Formatting.ShortDate(e.LastCheckedAt),
            CheckFrequencyHours = e.CheckFrequencyHours <= 0 ? 6 : e.CheckFrequencyHours
        };
        ApplyCheckFrequency(channel);
        return channel;
    }
}
