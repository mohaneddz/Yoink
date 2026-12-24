using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yoink.Application.Abstractions;
using Yoink.Application.Downloads;
using Yoink.Domain.Entities;
using Yoink.Presentation.Extensions;
using Yoink.Presentation.Navigation;
using Yoink.Presentation.Services;
using Yoink.Presentation.ViewModels.Models;
using Yoink.Shared;

namespace Yoink.Presentation.ViewModels;

/// <summary>Backs the History page: a persisted ledger of download attempts with retry/export.</summary>
public partial class HistoryViewModel : ObservableObject, IRefreshablePage
{
    private readonly InspectorViewModel _inspector;
    private readonly IHistoryRepository _repository;
    private readonly ISystemAccess _system;
    private readonly DownloadCoordinator _coordinator;
    private readonly INavigationService _navigation;
    private readonly ISettingsService _settings;
    private readonly List<HistoryRecord> _all = new();
    private int _loadVersion;
    private int _loadedData = -1;
    private bool _updatingFormats;
    private bool _updatingSources;

    public HistoryViewModel(
        InspectorViewModel inspector,
        IHistoryRepository repository,
        ISystemAccess system,
        DownloadCoordinator coordinator,
        INavigationService navigation,
        ISettingsService settings)
    {
        _inspector = inspector;
        _repository = repository;
        _system = system;
        _coordinator = coordinator;
        _navigation = navigation;
        _settings = settings;
        settings.Changed += (_, _) => UiDispatcher.Run(ApplyFilters);
        _ = LoadAsync();
    }

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _dateRangeText = "All time";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _emptyMessage = "Completed and failed downloads will be recorded here.";
    [ObservableProperty] private string _emptyTitle = "No download history yet";
    public ObservableCollection<string> DateRangeOptions { get; } = new() { "All time", "Today", "Past 7 days", "Past 30 days", "This year" };
    [ObservableProperty] private string _resultFilter = "All Results";
    [ObservableProperty] private string _sourceTypeFilter = "All Sources";
    [ObservableProperty] private string _formatFilter = "All Formats";

    public BulkObservableCollection<HistoryRecord> Records { get; } = new();
    public ObservableCollection<string> ResultFilterOptions { get; } =
        new() { "All Results", "Success", "Failed", "Cancelled", "Partial" };
    public ObservableCollection<string> SourceTypeOptions { get; } =
        new() { "All Sources" };
    public ObservableCollection<string> FormatOptions { get; } = new() { "All Formats" };

    [ObservableProperty] private HistoryRecord? _selectedRecord;

    partial void OnSearchTextChanged(string value) => ApplyFilters();
    partial void OnDateRangeTextChanged(string value) => ApplyFilters();
    partial void OnResultFilterChanged(string value) => ApplyFilters();
    partial void OnSourceTypeFilterChanged(string value) { if (!_updatingSources) ApplyFilters(); }
    partial void OnFormatFilterChanged(string value) { if (!_updatingFormats) ApplyFilters(); }

    partial void OnSelectedRecordChanged(HistoryRecord? value)
    {
        if (value is not null)
        {
            _inspector.Show(value);
        }
    }

    public Task RefreshIfChangedAsync() =>
        _loadedData == _repository.Version ? Task.CompletedTask : LoadAsync();

    public async Task LoadAsync()
    {
        var version = ++_loadVersion;
        _loadedData = _repository.Version;
        IsLoading = _all.Count == 0;
        try
        {
            var entries = await _repository.GetAllAsync();
            if (version != _loadVersion) return;
            var records = await Task.Run(() => entries.Select((entry, index) => Map(entry, index + 1)).ToList());
            if (version != _loadVersion) return;
            foreach (var record in records)
            {
                record.RetryAction = () => { SelectedRecord = record; RetrySelected(); };
                record.CopyUrlAction = () => { SelectedRecord = record; CopySourceUrl(); };
                record.OpenFolderAction = () => { SelectedRecord = record; OpenFolder(); };
            }
            var selectedId = SelectedRecord?.EntryId;
            _all.Clear();
            _all.AddRange(records);
            if (selectedId is not null) SelectedRecord = _all.FirstOrDefault(record => record.EntryId == selectedId);
            ApplyFilters();
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            if (version != _loadVersion) return;
            _loadedData = -1;
            StatusMessage = $"Could not load history: {ex.Message}";
        }
        finally { if (version == _loadVersion) IsLoading = false; }
    }

    private void ApplyFilters()
    {
        var visible = _all.Where(r => !_settings.Current.HidePrivateVideos
            || !Yoink.Domain.Media.SourcePrivacy.IsPrivateSource(r.SourceUrl)).ToList();
        var sources = new[] { "All Sources" }.Concat(visible.Select(r => SourceHost(r.SourceUrl))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(host => host, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (!SourceTypeOptions.SequenceEqual(sources))
        {
            var previous = SourceTypeFilter;
            _updatingSources = true;
            try
            {
                SourceTypeOptions.Clear();
                foreach (var source in sources) SourceTypeOptions.Add(source);
                SourceTypeFilter = sources.Contains(previous) ? previous : "All Sources";
            }
            finally { _updatingSources = false; }
        }
        var formats = new[] { "All Formats" }.Concat(visible.Select(r => r.Format)
            .Where(f => !string.IsNullOrWhiteSpace(f)).Distinct()).ToArray();
        if (!FormatOptions.SequenceEqual(formats))
        {
            var previous = FormatFilter;
            _updatingFormats = true;
            try
            {
                FormatOptions.Clear();
                foreach (var format in formats) FormatOptions.Add(format);
                FormatFilter = formats.Contains(previous) ? previous : "All Formats";
            }
            finally { _updatingFormats = false; }
        }
        var selected = SelectedRecord;
        IEnumerable<HistoryRecord> query = visible;
        var today = DateTimeOffset.Now.Date;
        query = DateRangeText switch
        {
            "Today" => query.Where(r => r.Timestamp.LocalDateTime.Date >= today),
            "Past 7 days" => query.Where(r => r.Timestamp >= DateTimeOffset.Now.AddDays(-7)),
            "Past 30 days" => query.Where(r => r.Timestamp >= DateTimeOffset.Now.AddDays(-30)),
            "This year" => query.Where(r => r.Timestamp.LocalDateTime.Year == DateTime.Now.Year),
            _ => query
        };

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var q = SearchText.Trim();
            query = query.Where(r =>
                r.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.Channel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.SourceUrl.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        if (ResultFilter != "All Results" && Enum.TryParse<HistoryResult>(ResultFilter, out var res))
        {
            query = query.Where(r => r.Result == res);
        }

        if (SourceTypeFilter != "All Sources")
        {
            query = query.Where(r => string.Equals(SourceHost(r.SourceUrl), SourceTypeFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (FormatFilter != "All Formats")
        {
            query = query.Where(r => r.Format == FormatFilter);
        }

        Records.ReplaceAll(query.ToList());
        SelectedRecord = selected is not null && Records.Contains(selected) ? selected : null;
        EmptyMessage = _all.Count == 0
            ? "Completed and failed downloads will be recorded here."
            : "No records match these filters. Choose another date or clear the filters.";
        EmptyTitle = _all.Count == 0 ? "No download history yet" : "No matching records";
    }

    private static string SourceHost(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        ? uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host
        : "Unknown source";

    [RelayCommand]
    private void RetrySelected()
    {
        if (SelectedRecord is null || string.IsNullOrWhiteSpace(SelectedRecord.SourceUrl))
        {
            return;
        }

        Reenqueue(SelectedRecord, start: true);
        SelectedRecord.Redownloaded = true;
        _navigation.Navigate(AppPage.Queue);
    }

    [RelayCommand]
    private void ReuseSettings()
    {
        if (SelectedRecord is null || string.IsNullOrWhiteSpace(SelectedRecord.SourceUrl))
        {
            return;
        }

        Reenqueue(SelectedRecord, start: false);
        _navigation.Navigate(AppPage.Queue);
    }

    private void Reenqueue(HistoryRecord record, bool start)
    {
        var settings = _settings.Current;
        var preferences = DownloadPreferences.From(settings);
        var folder = string.IsNullOrWhiteSpace(record.FilePath)
            ? settings.DefaultDownloadFolder
            : Path.GetDirectoryName(record.FilePath) ?? settings.DefaultDownloadFolder;
        var request = record.Kind switch
        {
            DownloadKind.Audio => DownloadOptions.CreateRequest(settings, record.SourceUrl, record.Title, new BatchChoice(
                DownloadOptions.IsAudio(record.Format) ? record.Format : preferences.AudioContainer,
                record.ResolutionText, DownloadOptions.NoSubtitles, folder)),
            DownloadKind.Video => DownloadOptions.CreateRequest(settings, record.SourceUrl, record.Title, new BatchChoice(
                DownloadOptions.VideoContainers.Contains(record.Format, StringComparer.OrdinalIgnoreCase) ? record.Format : preferences.VideoContainer,
                record.ResolutionText, preferences.Subtitles, folder)),
            _ => new DownloadRequest
            {
                Url = record.SourceUrl,
                Kind = record.Kind,
                KnownTitle = record.Title,
                SubtitleFormat = record.Format,
                ThumbnailFormat = record.Format,
                SubtitleLanguages = DownloadOptions.SubtitleSelector(preferences.Subtitles),
                OutputFolder = folder,
                FilenameTemplate = settings.FilenameTemplate,
                CookiesFile = settings.CookiesFile,
                Proxy = settings.Proxy,
                SpeedLimitKbps = settings.DownloadSpeedLimitKbps
            }
        };

        _coordinator.Enqueue(request, new EnqueueInfo(record.Title, record.Channel, record.ResolutionText, record.Format), start);
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var path = SelectedRecord?.FilePath;
        if (!string.IsNullOrWhiteSpace(path))
        {
            _system.RevealInExplorer(path);
        }
    }

    [RelayCommand]
    private void CopySourceUrl()
    {
        if (!string.IsNullOrWhiteSpace(SelectedRecord?.SourceUrl))
        {
            _system.SetClipboardText(SelectedRecord.SourceUrl);
        }
    }

    [RelayCommand]
    private void ExportLogs()
    {
        if (SelectedRecord is null)
        {
            return;
        }

        var file = _system.PickSaveFile("Log files (*.log)|*.log|Text files (*.txt)|*.txt", "yoink-download.log");
        if (file is not null)
        {
            try { File.WriteAllText(file, string.Join(Environment.NewLine, SelectedRecord.LogLines)); StatusMessage = $"Log saved to {file}"; }
            catch (Exception ex) { StatusMessage = $"Could not save log: {ex.Message}"; }
        }
    }

    [RelayCommand]
    private void ExportHistory()
    {
        var file = _system.PickSaveFile("CSV files (*.csv)|*.csv", "yoink-history.csv");
        if (file is null)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine("Title,Channel,Timestamp,Result,Size,Format,Output");
        foreach (var r in Records)
        {
            sb.AppendLine($"{Csv(r.Title)},{Csv(r.Channel)},{Csv(r.TimestampText)},{r.Result},{Csv(r.FileSizeText)},{Csv(r.Format)},{Csv(r.FilePath)}");
        }

        try { File.WriteAllText(file, sb.ToString(), Encoding.UTF8); StatusMessage = $"Exported {Records.Count} records to {file}"; }
        catch (Exception ex) { StatusMessage = $"Could not export history: {ex.Message}"; }
    }

    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

    [RelayCommand]
    private void ClearFilters()
    {
        DateRangeText = "All time";
        ResultFilter = "All Results";
        SourceTypeFilter = "All Sources";
        FormatFilter = "All Formats";
        SearchText = string.Empty;
    }

    [RelayCommand]
    private async Task RemoveSelected()
    {
        if (SelectedRecord is not { } record) return;
        await _repository.DeleteAsync(record.EntryId);
        _all.Remove(record);
        SelectedRecord = null;
        _inspector.IsOpen = false;
        _inspector.Content = null;
        ApplyFilters();
    }

    [RelayCommand]
    private async Task ClearHistory()
    {
        await _repository.ClearAsync();
        _all.Clear();
        Records.Clear();
        SelectedRecord = null;
        _inspector.IsOpen = false;
        _inspector.Content = null;
    }

    private static HistoryRecord Map(DownloadHistoryEntry e, int index)
    {
        var record = new HistoryRecord
        {
            EntryId = e.Id,
            Index = index,
            Title = e.Title,
            Channel = e.Channel,
            TimestampText = Formatting.ShortDate(e.Timestamp),
            Timestamp = e.Timestamp,
            Result = MapResult(e.Outcome),
            Output = string.IsNullOrWhiteSpace(e.OutputPath) ? "—" : Path.GetDirectoryName(e.OutputPath) ?? e.OutputPath,
            FilePath = e.OutputPath,
            FileSizeText = e.FileSizeBytes > 0 ? Formatting.Bytes(e.FileSizeBytes) : "—",
            Format = string.IsNullOrWhiteSpace(e.Format) ? "—" : e.Format,
            DurationText = Formatting.Duration(e.DurationSeconds),
            Redownloaded = e.Redownloaded,
            SourceUrl = e.SourceUrl,
            ResolutionText = string.IsNullOrWhiteSpace(e.ResolutionText) ? "—" : e.ResolutionText,
            VideoCodecText = string.IsNullOrWhiteSpace(e.VideoCodec) ? "—" : e.VideoCodec,
            AudioCodecText = string.IsNullOrWhiteSpace(e.AudioCodec) ? "—" : e.AudioCodec,
            Fps = (int)Math.Round(e.Fps ?? 0),
            CompletedText = Formatting.ShortDate(e.Timestamp),
            ExitCodeText = e.Outcome == DownloadOutcome.Success ? "0 (OK)" : $"{e.ExitCode} (Error)",
            Kind = e.Kind
        };

        foreach (var line in (e.LogText ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            record.LogLines.Add(line.TrimEnd());
        }

        return record;
    }

    private static HistoryResult MapResult(DownloadOutcome outcome) => outcome switch
    {
        DownloadOutcome.Success => HistoryResult.Success,
        DownloadOutcome.Failed => HistoryResult.Failed,
        DownloadOutcome.Cancelled => HistoryResult.Cancelled,
        DownloadOutcome.Skipped => HistoryResult.Skipped,
        DownloadOutcome.Partial => HistoryResult.Partial,
        _ => HistoryResult.Failed
    };
}
