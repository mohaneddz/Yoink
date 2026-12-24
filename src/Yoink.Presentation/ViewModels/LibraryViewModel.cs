using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yoink.Application.Abstractions;
using Yoink.Domain.Entities;
using Yoink.Presentation.Extensions;
using Yoink.Presentation.Navigation;
using Yoink.Presentation.Services;
using Yoink.Presentation.ViewModels.Models;
using Yoink.Shared;

namespace Yoink.Presentation.ViewModels;

/// <summary>Backs the Library page: browse, search, and manage downloaded media from the store.</summary>
public partial class LibraryViewModel : ObservableObject, IRefreshablePage
{
    private const int GridPageSize = 60;

    private readonly ILibraryRepository _repository;
    private readonly ISavedChannelRepository _channels;
    private readonly ISystemAccess _system;
    private readonly IFfmpegService _ffmpeg;
    private readonly ISettingsService _settings;
    private readonly List<LibraryItem> _all = new();
    private int _loadVersion;
    private (int Library, int Channels) _loadedData = (-1, -1);
    private int _gridLimit = GridPageSize;

    public LibraryViewModel(
        ILibraryRepository repository,
        ISavedChannelRepository channels,
        ISystemAccess system,
        IFfmpegService ffmpeg, ISettingsService settings)
    {
        _repository = repository;
        _channels = channels;
        _system = system;
        _ffmpeg = ffmpeg;
        _settings = settings;
        settings.Changed += (_, _) => UiDispatcher.Run(() => { ApplyView(); _ = BuildGroupsAsync(); });
        _ = LoadAsync();
    }

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _sortBy = "Date Downloaded (Newest)";
    [ObservableProperty] private LibraryMediaFilter _selectedFilter = LibraryMediaFilter.All;
    [ObservableProperty] private LibraryViewMode _viewMode = LibraryViewMode.Grid;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _emptyMessage = "Downloaded media will appear here.";

    public BulkObservableCollection<LibraryItem> RecentDownloads { get; } = new();

    /// <summary>The part of <see cref="RecentDownloads"/> shown as cards. Cards are costly to lay out, so they come in pages.</summary>
    public BulkObservableCollection<LibraryItem> GridItems { get; } = new();
    public BulkObservableCollection<LibraryGroupSummary> Playlists { get; } = new();
    public BulkObservableCollection<LibraryGroupSummary> Channels { get; } = new();

    public int HiddenGridItemCount => RecentDownloads.Count - GridItems.Count;
    public bool HasMoreGridItems => HiddenGridItemCount > 0;
    public ObservableCollection<string> SortOptions { get; } = new()
    {
        "Date Downloaded (Newest)", "Date Downloaded (Oldest)", "Title (A–Z)", "Title (Z–A)", "File Size (Largest)"
    };

    [ObservableProperty] private LibraryItem? _selectedItem;
    [ObservableProperty] private string _selectedTagsText = string.Empty;

    partial void OnSelectedItemChanged(LibraryItem? value) =>
        SelectedTagsText = value is null ? string.Empty : string.Join(", ", value.Tags);

    partial void OnSearchTextChanged(string value) => ApplyViewFromTop();
    partial void OnSortByChanged(string value) => ApplyViewFromTop();
    partial void OnSelectedFilterChanged(LibraryMediaFilter value) => ApplyViewFromTop();

    private void ApplyViewFromTop()
    {
        _gridLimit = GridPageSize;
        ApplyView();
    }

    [RelayCommand] private void SelectMediaFilter(LibraryMediaFilter filter) => SelectedFilter = filter;
    [RelayCommand] private void SetViewMode(LibraryViewMode mode) => ViewMode = mode;
    [RelayCommand]
    private void SelectItem(LibraryItem item)
    {
        var additive = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control);
        if (additive)
        {
            item.IsSelected = !item.IsSelected;
        }
        else
        {
            foreach (var other in RecentDownloads) other.IsSelected = other == item;
        }

        SelectedItem = item;
    }
    [RelayCommand] private void ClearSearch() => SearchText = string.Empty;
    [RelayCommand] private async Task Refresh() => await LoadAsync();

    [RelayCommand]
    private void ShowMore()
    {
        _gridLimit += GridPageSize;
        UpdateGridItems();
    }

    public Task RefreshIfChangedAsync()
    {
        if (_loadedData != (_repository.Version, _channels.Version)) return LoadAsync();
        // Files can be moved or deleted outside the app without the database changing.
        return RefreshMissingFilesAsync(_all.ToArray(), _loadVersion);
    }

    public async Task LoadAsync()
    {
        var version = ++_loadVersion;
        var loading = (_repository.Version, _channels.Version);
        _loadedData = loading;
        IsLoading = _all.Count == 0;
        try
        {
            var entries = await _repository.GetAllAsync();
            if (version != _loadVersion) return;
            var mapped = await Task.Run(() => entries.Select(Map).ToList());
            if (version != _loadVersion) return;
            var previous = _all.Where(item => item.IsSelected || item.IsMissing).ToDictionary(item => item.EntryId);
            foreach (var item in mapped)
            {
                if (!previous.TryGetValue(item.EntryId, out var old)) continue;
                item.IsSelected = old.IsSelected;
                item.IsMissing = old.IsMissing;
            }
            var selectedId = SelectedItem?.EntryId;
            _all.Clear();
            _all.AddRange(mapped);
            if (selectedId is not null) SelectedItem = _all.FirstOrDefault(item => item.EntryId == selectedId);
            ApplyView();
            _ = RefreshMissingFilesAsync(mapped, version);
            await BuildGroupsAsync();
            if (version != _loadVersion) return;
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            if (version != _loadVersion) return;
            _loadedData = (-1, -1);
            StatusMessage = $"Could not load library: {ex.Message}";
            EmptyMessage = "Could not load the library. Use Rescan library to try again.";
        }
        finally { if (version == _loadVersion) IsLoading = false; }
    }

    private async Task RefreshMissingFilesAsync(IReadOnlyList<LibraryItem> items, int version)
    {
        // Disk and network paths can stall. Check them after the library is visible.
        var missing = await Task.Run(() => items.Where(item => !File.Exists(item.FilePath)).ToHashSet());
        if (version != _loadVersion) return;
        foreach (var item in items) item.IsMissing = missing.Contains(item);
    }

    private bool IsVisible(LibraryItem item) => !_settings.Current.HidePrivateVideos
        || !Yoink.Domain.Media.SourcePrivacy.IsPrivateSource(item.SourceUrl);

    private void ApplyView()
    {
        var selected = SelectedItem;
        IEnumerable<LibraryItem> query = _all.Where(IsVisible).Where(i => MatchesFilter(i.Kind, SelectedFilter));

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var q = SearchText.Trim();
            query = query.Where(i =>
                i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Channel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        query = SortBy switch
        {
            "Date Downloaded (Oldest)" => query.OrderBy(i => i.DownloadedAt),
            "Title (A–Z)" => query.OrderBy(i => i.Title),
            "Title (Z–A)" => query.OrderByDescending(i => i.Title),
            "File Size (Largest)" => query.OrderByDescending(i => i.FileSizeBytes),
            _ => query.OrderByDescending(i => i.DownloadedAt)
        };

        RecentDownloads.ReplaceAll(query.ToList());
        UpdateGridItems();
        SelectedItem = selected is not null && RecentDownloads.Contains(selected) ? selected : RecentDownloads.FirstOrDefault();
        EmptyMessage = _all.Count == 0
            ? "Downloaded media will appear here once a download completes."
            : "No media matches these filters. Try another type or clear the search.";
    }

    private void UpdateGridItems()
    {
        GridItems.ReplaceAll(RecentDownloads.Take(_gridLimit).ToList());
        OnPropertyChanged(nameof(HiddenGridItemCount));
        OnPropertyChanged(nameof(HasMoreGridItems));
    }

    private async Task BuildGroupsAsync()
    {
        var savedChannels = await _channels.GetAllAsync();
        // Two followed channels can share a name.
        var channelMap = savedChannels.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().AvatarUrl, StringComparer.OrdinalIgnoreCase);

        var channels = new List<LibraryGroupSummary>();
        foreach (var group in _all.Where(IsVisible).Where(i => !string.IsNullOrWhiteSpace(i.Channel))
                     .GroupBy(i => i.Channel).OrderByDescending(g => g.Count()))
        {
            channelMap.TryGetValue(group.Key, out var avatarUrl);
            channels.Add(new LibraryGroupSummary
            {
                Name = group.Key,
                ItemCountText = $"{group.Count()} item{(group.Count() == 1 ? "" : "s")}",
                UpdatedText = string.Empty,
                IconKey = "IconUser",
                AvatarUrl = avatarUrl ?? string.Empty
            });
        }

        Channels.ReplaceAll(channels);

        foreach (var item in _all)
        {
            if (channelMap.TryGetValue(item.Channel, out var av) && !string.IsNullOrWhiteSpace(av))
            {
                item.ChannelAvatarUrl = av;
            }
        }

        var folders = new List<LibraryGroupSummary>();
        foreach (var group in _all.Where(IsVisible).Where(i => !string.IsNullOrWhiteSpace(i.FilePath))
                     .GroupBy(i => Path.GetFileName(Path.GetDirectoryName(i.FilePath) ?? string.Empty))
                     .Where(g => !string.IsNullOrWhiteSpace(g.Key))
                     .OrderByDescending(g => g.Count()))
        {
            folders.Add(new LibraryGroupSummary
            {
                Name = group.Key,
                ItemCountText = $"{group.Count()} item{(group.Count() == 1 ? "" : "s")}",
                UpdatedText = string.Empty,
                IconKey = "IconFolder"
            });
        }
        Playlists.ReplaceAll(folders);
    }

    private static bool MatchesFilter(DownloadKind kind, LibraryMediaFilter filter) => filter switch
    {
        LibraryMediaFilter.All => true,
        LibraryMediaFilter.Video => kind == DownloadKind.Video,
        LibraryMediaFilter.Audio => kind == DownloadKind.Audio,
        LibraryMediaFilter.Subtitles => kind == DownloadKind.Subtitles,
        LibraryMediaFilter.Thumbnails => kind == DownloadKind.Thumbnail,
        _ => true
    };

    [RelayCommand]
    private void Play()
    {
        OpenSelectedFile();
    }

    [RelayCommand]
    private void OpenFile()
    {
        OpenSelectedFile();
    }

    private void OpenSelectedFile()
    {
        if (SelectedItem is null) return;
        if (!File.Exists(SelectedItem.FilePath))
        {
            SelectedItem.IsMissing = true;
            StatusMessage = "File is missing. Reveal its folder or remove this record from the library.";
            return;
        }
        _system.PlayFile(SelectedItem.FilePath);
    }

    [RelayCommand]
    private void RevealInFolder()
    {
        if (SelectedItem is not null)
        {
            _system.RevealInExplorer(SelectedItem.FilePath);
            if (!File.Exists(SelectedItem.FilePath))
                StatusMessage = "File is missing. Opened its original folder if it still exists.";
        }
    }

    [RelayCommand]
    private void CopySourceUrl()
    {
        if (!string.IsNullOrWhiteSpace(SelectedItem?.SourceUrl))
        {
            _system.SetClipboardText(SelectedItem.SourceUrl);
        }
    }

    [RelayCommand]
    private async Task ConvertVideo()
    {
        if (SelectedItem is null || !File.Exists(SelectedItem.FilePath))
        {
            StatusMessage = "Select an existing file before converting.";
            return;
        }

        var current = Path.GetExtension(SelectedItem.FilePath).TrimStart('.').ToLowerInvariant();
        var target = current == "mp4" ? "mkv" : "mp4";
        StatusMessage = $"Converting to {target.ToUpperInvariant()}…";

        var result = await _ffmpeg.ConvertAsync(SelectedItem.FilePath, target);
        if (result.IsSuccess && result.Value is not null)
        {
            var probe = await _ffmpeg.ProbeAsync(result.Value);
            await _repository.UpsertAsync(new LibraryEntry
            {
                FilePath = result.Value,
                Title = SelectedItem.Title,
                Channel = SelectedItem.Channel,
                SourceUrl = SelectedItem.SourceUrl,
                Kind = SelectedItem.Kind,
                Format = target.ToUpperInvariant(),
                Quality = SelectedItem.Quality,
                ResolutionText = SelectedItem.ResolutionText,
                DurationSeconds = probe?.DurationSeconds,
                FileSizeBytes = probe?.SizeBytes ?? 0,
                DownloadedAt = DateTimeOffset.Now
            });
            StatusMessage = "Conversion complete.";
            await LoadAsync();
        }
        else
        {
            StatusMessage = result.Error ?? "Conversion failed.";
        }
    }

    [RelayCommand]
    private async Task RemoveFromLibrary()
    {
        if (SelectedItem is null)
        {
            return;
        }

        if (SelectedItem.EntryId > 0)
        {
            await _repository.DeleteAsync(SelectedItem.EntryId);
        }

        _all.Remove(SelectedItem);
        ApplyView();
        await BuildGroupsAsync();
        StatusMessage = "Removed the record from your library. The file was not deleted.";
    }

    [RelayCommand]
    private async Task RemoveSelectedRecords()
    {
        var selected = RecentDownloads.Where(i => i.IsSelected).ToArray();
        if (selected.Length == 0) { StatusMessage = "Select items to remove first."; return; }
        foreach (var item in selected)
        {
            if (item.EntryId > 0) await _repository.DeleteAsync(item.EntryId);
            _all.Remove(item);
        }
        ApplyView();
        await BuildGroupsAsync();
        StatusMessage = $"Removed {selected.Length} library record{(selected.Length == 1 ? "" : "s")}. Files were not deleted.";
    }

    [RelayCommand]
    private async Task SaveTags()
    {
        if (SelectedItem is not { } item) return;
        var tags = SelectedTagsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
        if (tags.Any(tag => tag.Length > 40))
        {
            StatusMessage = "Keep each tag under 40 characters.";
            return;
        }
        var entry = await _repository.FindByPathAsync(item.FilePath);
        if (entry is null) { StatusMessage = "This library record is no longer available. Rescan and try again."; return; }
        entry.TagsCsv = string.Join(',', tags);
        await _repository.UpsertAsync(entry);
        item.Tags.Clear();
        foreach (var tag in tags) item.Tags.Add(tag);
        SelectedTagsText = entry.TagsCsv;
        StatusMessage = "Tags saved.";
        ApplyView();
    }

    [RelayCommand]
    private async Task LocateFile()
    {
        if (SelectedItem is not { } item) return;
        var path = _system.PickFile(initialPath: Path.GetDirectoryName(item.FilePath));
        if (path is null) return;
        if (string.Equals(path, item.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            StatusMessage = "This record already points to that file.";
            return;
        }
        if (!File.Exists(path)) { StatusMessage = "Choose an existing file."; return; }
        var duplicate = await _repository.FindByPathAsync(path);
        if (duplicate is not null && duplicate.Id != item.EntryId)
        {
            StatusMessage = "That file is already in the library.";
            return;
        }
        var entry = await _repository.FindByPathAsync(item.FilePath);
        if (entry is null) { StatusMessage = "This library record is no longer available. Rescan and try again."; return; }
        var oldId = entry.Id;
        entry.Id = 0;
        entry.FilePath = path;
        entry.FileSizeBytes = new FileInfo(path).Length;
        await _repository.UpsertAsync(entry);
        if (oldId > 0) await _repository.DeleteAsync(oldId);
        await LoadAsync();
        SelectedItem = RecentDownloads.FirstOrDefault(i => i.FilePath == path);
        StatusMessage = "File location updated.";
    }

    private static LibraryItem Map(LibraryEntry e)
    {
        var thumb = TryExtractThumbnailUrl(e.SourceUrl, e.ThumbnailUrl);
        var item = new LibraryItem
        {
            EntryId = e.Id,
            Kind = e.Kind,
            Title = e.Title,
            Channel = e.Channel,
            ThumbnailUrl = thumb,
            ThumbnailHex = ColorFromKey(e.Title),
            DurationText = Formatting.Duration(e.DurationSeconds),
            Format = string.IsNullOrWhiteSpace(e.Format) ? "—" : e.Format,
            Quality = string.IsNullOrWhiteSpace(e.Quality) ? "—" : e.Quality,
            AudioCodec = string.IsNullOrWhiteSpace(e.AudioCodec) ? "—" : e.AudioCodec,
            VideoCodec = string.IsNullOrWhiteSpace(e.VideoCodec) ? "—" : e.VideoCodec,
            DownloadDateText = Formatting.ShortDate(e.DownloadedAt),
            DownloadedAt = e.DownloadedAt,
            FileSizeText = Formatting.Bytes(e.FileSizeBytes),
            FileSizeBytes = e.FileSizeBytes,
            FilePath = e.FilePath,
            ResolutionText = string.IsNullOrWhiteSpace(e.ResolutionText) ? "—" : e.ResolutionText,
            FrameRateText = e.Fps is { } f ? $"{f:0} FPS" : "—",
            SourceUrl = e.SourceUrl,
            IsMissing = false
        };

        foreach (var tag in (e.TagsCsv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            item.Tags.Add(tag);
        }

        return item;
    }

    private static string TryExtractThumbnailUrl(string? sourceUrl, string? explicitThumb)
    {
        if (!string.IsNullOrWhiteSpace(explicitThumb))
        {
            return explicitThumb;
        }

        if (string.IsNullOrWhiteSpace(sourceUrl))
        {
            return string.Empty;
        }

        var match = System.Text.RegularExpressions.Regex.Match(
            sourceUrl,
            @"(?:v=|\/v\/|\/embed\/|\/shorts\/|youtu\.be\/|\/watch\?v=)([a-zA-Z0-9_-]{11})");

        if (match.Success)
        {
            return $"https://i.ytimg.com/vi/{match.Groups[1].Value}/hqdefault.jpg";
        }

        return string.Empty;
    }

    private static string ColorFromKey(string key)
    {
        string[] palette = { "#2B3A4A", "#1E3A34", "#3D2C4A", "#4A2B2B", "#2D3748", "#1F2937" };
        if (string.IsNullOrEmpty(key)) return palette[0];
        var hash = Math.Abs(key.GetHashCode());
        return palette[hash % palette.Length];
    }
}
