using CommunityToolkit.Mvvm.ComponentModel;
using Yoink.Presentation.Services;

namespace Yoink.Presentation.ViewModels;

/// <summary>Backs the "Download selected" dialog: video/audio mode, format, quality, subtitles, and save folder.</summary>
public partial class BatchDownloadDialogViewModel : ObservableObject
{
    private readonly DownloadPreferences _preferences;

    public BatchDownloadDialogViewModel(int count, DownloadPreferences preferences)
    {
        _preferences = preferences;
        HeadlineText = count == 1 ? "DOWNLOAD 1 VIDEO" : $"DOWNLOAD {count} VIDEOS";
        _container = preferences.VideoContainer;
        _quality = preferences.VideoQuality;
        _subtitleLanguage = preferences.Subtitles;
        _outputFolder = preferences.OutputFolder;
    }

    public string HeadlineText { get; }

    public IReadOnlyList<string> FormatOptions => IsAudio ? DownloadOptions.AudioContainers : DownloadOptions.VideoContainers;
    public IReadOnlyList<string> QualityOptions => IsAudio ? DownloadOptions.AudioQualities : DownloadOptions.VideoQualities;
    public IReadOnlyList<string> SubtitleOptions => DownloadOptions.SubtitleLanguages;
    public bool ShowSubtitles => !IsAudio;

    [ObservableProperty] private bool _isAudio;
    [ObservableProperty] private string _container;
    [ObservableProperty] private string _quality;
    [ObservableProperty] private string _subtitleLanguage;
    [ObservableProperty] private string _outputFolder;

    /// <summary>Mirror of <see cref="IsAudio"/> for the "Video" radio button.</summary>
    public bool IsVideo
    {
        get => !IsAudio;
        set { if (value) IsAudio = false; }
    }

    partial void OnIsAudioChanged(bool value)
    {
        OnPropertyChanged(nameof(IsVideo));
        OnPropertyChanged(nameof(FormatOptions));
        OnPropertyChanged(nameof(QualityOptions));
        OnPropertyChanged(nameof(ShowSubtitles));
        Container = value ? _preferences.AudioContainer : _preferences.VideoContainer;
        Quality = value ? _preferences.AudioQuality : _preferences.VideoQuality;
    }

    public BatchChoice ToChoice() => new(Container, Quality, SubtitleLanguage, OutputFolder);
}
