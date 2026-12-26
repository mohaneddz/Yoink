using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Yoink.Application.Abstractions;
using Yoink.Application.Downloads;
using Yoink.Domain.Entities;
using Yoink.Domain.Media;
using Yoink.Presentation;
using Yoink.Presentation.Navigation;
using Yoink.Presentation.Services;
using Yoink.Presentation.ViewModels;
using Yoink.Shared;

namespace Yoink.UiTests;

/// <summary>Runs the real main window with fake services on its own UI thread, without ever showing it.</summary>
public sealed class OffscreenUiThread : IDisposable
{
    private readonly Dispatcher _dispatcher;

    public OffscreenUiThread()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            try
            {
                // The real App class would run its startup code and open the window, so only borrow its resources.
                var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                foreach (Match match in Regex.Matches(File.ReadAllText(Path.Combine(PresentationRoot(), "App.xaml")), "Source=\"([^\"]+)\""))
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/Yoink;component/{match.Groups[1].Value}")
                    });
                app.Resources["BooleanToVisibilityConverter"] = new BooleanToVisibilityConverter();
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    public Task RunAsync(Func<Task> action) => _dispatcher.InvokeAsync(action).Task.Unwrap();

    public void Dispose() => _dispatcher.InvokeShutdown();

    private static string PresentationRoot([CallerFilePath] string testFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, "..", "..", "src", "Yoink.Presentation"));
}

internal sealed class OffscreenApp : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly FrameworkElement _content;

    public OffscreenApp(SampleStore store, IMediaInspector inspector)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        App.ConfigureServices(services);
        services.AddSingleton<ISettingsService>(Settings);
        services.AddSingleton<IToolProvisioner>(new TestTools());
        services.AddSingleton(inspector);
        services.AddSingleton<ILibraryRepository>(store);
        services.AddSingleton<IHistoryRepository>(store);
        services.AddSingleton<ISavedChannelRepository>(store);
        services.AddSingleton<IQueueRepository>(store);
        services.AddSingleton<ISystemAccess, NoSystemAccess>();
        services.AddSingleton<IWindowsStartupService, NoStartup>();
        services.AddSingleton<IDownloadEngine, NoDownloads>();
        _services = services.BuildServiceProvider();

        Shell = _services.GetRequiredService<ShellViewModel>();
        Shell.Initialize();
        Shell.IsInitializing = false;
        Window = _services.GetRequiredService<MainWindow>();
        _content = (FrameworkElement)Window.Content;
    }

    public TestSettings Settings { get; } = new();
    public ShellViewModel Shell { get; }
    public MainWindow Window { get; }
    public DownloadCoordinator Coordinator => _services.GetRequiredService<DownloadCoordinator>();

    public T Page<T>(AppPage page) => (T)Shell.GetPage(page);

    public TimeSpan Navigate(AppPage page)
    {
        var timer = Stopwatch.StartNew();
        Shell.NavigateToCommand.Execute(page);
        Layout();
        return timer.Elapsed;
    }

    public void Layout(double width = 1440, double height = 960)
    {
        var size = new Size(width, height);
        _content.Measure(size);
        _content.Arrange(new Rect(size));
        _content.UpdateLayout();
    }

    /// <summary>Lets pending bindings, loads and image requests run.</summary>
    public async Task SettleAsync(int milliseconds = 150)
    {
        await Task.Delay(milliseconds);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Layout();
    }

    /// <summary>Saves the window as an image when YOINK_RENDER_DIR is set, for reviewing the UI by eye.</summary>
    public void Capture(string name, double width = 1440, double height = 960)
    {
        if (Environment.GetEnvironmentVariable("YOINK_RENDER_DIR") is not { Length: > 0 } directory) return;
        Layout(width, height);
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(_content);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        Directory.CreateDirectory(directory);
        using var output = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(output);
        Layout();
    }

    public void Dispose() => _services.Dispose();

    private sealed class NoDownloads : IDownloadEngine
    {
        public Task<DownloadResult> DownloadAsync(DownloadRequest request, IProgress<DownloadProgress> progress, CancellationToken ct) =>
            Task.FromResult(new DownloadResult { Outcome = DownloadOutcome.Failed, ErrorMessage = "Synthetic failure", ExitCode = 1 });
    }

    private sealed class NoStartup : IWindowsStartupService
    {
        public void Apply(bool enabled, bool minimized) { }
    }

    private sealed class NoSystemAccess : ISystemAccess
    {
        public void OpenUrl(string url) { }
        public void OpenFolder(string folderPath) { }
        public void RevealInExplorer(string filePath) { }
        public void PlayFile(string filePath) { }
        public string? ReadClipboardText() => null;
        public void SetClipboardText(string text) { }
        public string? PickFolder(string? initialPath = null) => null;
        public string? PickFile(string? filter = null, string? initialPath = null) => null;
        public string? PickSaveFile(string filter, string defaultFileName) => null;
    }
}

internal sealed class SampleStore : ILibraryRepository, IHistoryRepository, ISavedChannelRepository, IQueueRepository
{
    public List<LibraryEntry> Library { get; } = new();
    public List<DownloadHistoryEntry> History { get; } = new();
    public List<SavedChannelEntry> Channels { get; } = new();
    public int LibraryReads { get; private set; }
    public int HistoryReads { get; private set; }
    public int LibraryVersion { get; set; }
    public int HistoryVersion { get; set; }

    int ILibraryRepository.Version => LibraryVersion;
    int IHistoryRepository.Version => HistoryVersion;

    public static SampleStore WithItems(int count)
    {
        var store = new SampleStore();
        for (var i = 1; i <= count; i++)
        {
            store.Library.Add(new LibraryEntry
            {
                Id = i, Title = $"Sample recording number {i}", Channel = $"Creator {i % 7}", FilePath = $@"C:\media\folder{i % 5}\{i}.mp4",
                SourceUrl = $"https://example.com/{i}", Format = "MP4", Quality = "1080p", DurationSeconds = 60 + i, FileSizeBytes = i * 1_000_000,
                Kind = i % 4 == 0 ? DownloadKind.Audio : DownloadKind.Video, DownloadedAt = DateTimeOffset.Now.AddHours(-i)
            });
            store.History.Add(new DownloadHistoryEntry
            {
                Id = i, Title = $"Sample recording number {i}", Channel = $"Creator {i % 7}", SourceUrl = $"https://example.com/{i}",
                Format = "MP4", OutputPath = $@"C:\media\{i}.mp4", Timestamp = DateTimeOffset.Now.AddHours(-i),
                Outcome = i % 6 == 0 ? DownloadOutcome.Failed : DownloadOutcome.Success, FileSizeBytes = i * 1_000_000
            });
        }

        // Two channels sharing a name used to break the library's channel grouping.
        for (var i = 1; i <= 3; i++)
            store.Channels.Add(new SavedChannelEntry
            {
                Id = i, Name = i < 3 ? "Creator 1" : "Creator 2", ChannelUrl = $"https://example.com/channel{i}", Handle = $"@creator{i}",
                SubscriberCount = i * 12_500, Description = "A synthetic channel used by the page tests.", LastCheckedAt = DateTimeOffset.Now.AddHours(-1)
            });
        return store;
    }

    Task<IReadOnlyList<LibraryEntry>> ILibraryRepository.GetAllAsync(CancellationToken ct) { LibraryReads++; return Read(Library); }
    Task<IReadOnlyList<DownloadHistoryEntry>> IHistoryRepository.GetAllAsync(CancellationToken ct) { HistoryReads++; return Read(History); }
    Task<IReadOnlyList<SavedChannelEntry>> ISavedChannelRepository.GetAllAsync(CancellationToken ct) => Read(Channels);
    Task<IReadOnlyList<QueueJobEntity>> IQueueRepository.GetAllAsync(CancellationToken ct) => Read(new List<QueueJobEntity>());
    private static Task<IReadOnlyList<T>> Read<T>(List<T> items) => Task.FromResult<IReadOnlyList<T>>(items.ToArray());

    public Task<LibraryEntry?> FindByPathAsync(string path, CancellationToken ct = default) => Task.FromResult(Library.FirstOrDefault(e => e.FilePath == path));
    public Task UpsertAsync(LibraryEntry entry, CancellationToken ct = default) => Task.CompletedTask;
    public Task AddAsync(DownloadHistoryEntry entry, CancellationToken ct = default) => Task.CompletedTask;
    public Task AddAsync(SavedChannelEntry entry, CancellationToken ct = default) { Channels.Add(entry); return Task.CompletedTask; }
    public Task UpdateAsync(SavedChannelEntry entry, CancellationToken ct = default) => Task.CompletedTask;
    public Task SaveSeenUploadsAsync(int id, string seenUploadUrlsJson, CancellationToken ct = default) => Task.CompletedTask;
    public Task<int> UpsertAsync(QueueJobEntity entry, CancellationToken ct = default) => Task.FromResult(1);
    public Task ClearAsync(CancellationToken ct = default) { History.Clear(); return Task.CompletedTask; }
    Task ILibraryRepository.DeleteAsync(int id, CancellationToken ct) { Library.RemoveAll(e => e.Id == id); return Task.CompletedTask; }
    Task IHistoryRepository.DeleteAsync(int id, CancellationToken ct) { History.RemoveAll(e => e.Id == id); return Task.CompletedTask; }
    Task ISavedChannelRepository.DeleteAsync(int id, CancellationToken ct) { Channels.RemoveAll(e => e.Id == id); return Task.CompletedTask; }
    Task IQueueRepository.DeleteAsync(int id, CancellationToken ct) => Task.CompletedTask;
}

internal sealed class SampleInspector : IMediaInspector
{
    public int PlaylistCalls { get; private set; }
    public string? Error { get; set; }

    public MediaSourceKind DetectKind(string url) => url.Contains("list") ? MediaSourceKind.Playlist : MediaSourceKind.Video;

    public Task<Result<MediaMetadata>> InspectAsync(string url, CancellationToken ct = default, bool forceRefresh = false) =>
        Task.FromResult(Error is not null ? Result<MediaMetadata>.Failure(Error) : Result<MediaMetadata>.Success(new MediaMetadata
        {
            Id = "sample", WebpageUrl = url, Title = "Sample video with a fairly long title to check wrapping", Channel = "Sample channel",
            DurationSeconds = 754, ViewCount = 1_234_567, UploadDate = new DateOnly(2026, 3, 4), SubtitleLanguages = new[] { "en", "fr" }, AutomaticCaptionLanguages = new[] { "en", "ar-orig", "de", "es", "it", "ja", "ko" },
            Formats = new[]
            {
                Video("401", 2160, "av01.0.12M.08", "mp4", 18_000), Video("313", 2160, "vp9", "webm", 17_000),
                Video("400", 1440, "av01.0.12M.08", "mp4", 9_000), Video("137", 1080, "avc1.640028", "mp4", 4_400),
                Video("248", 1080, "vp9", "webm", 2_600), Video("136", 720, "avc1.4d401f", "mp4", 2_200),
                Video("135", 480, "avc1.4d401e", "mp4", 1_100),
                new MediaFormat { FormatId = "140", Extension = "m4a", VideoCodec = "none", AudioCodec = "mp4a.40.2", AudioBitrateKbps = 129, FilesizeBytes = 12_000_000 },
                new MediaFormat { FormatId = "251", Extension = "webm", VideoCodec = "none", AudioCodec = "opus", AudioBitrateKbps = 140, FilesizeBytes = 13_000_000 }
            }
        }));

    public Task<Result<PlaylistMetadata>> InspectPlaylistAsync(string url, int? limit = null, CancellationToken ct = default)
    {
        PlaylistCalls++;
        return Task.FromResult(Error is not null ? Result<PlaylistMetadata>.Failure(Error) : Result<PlaylistMetadata>.Success(new PlaylistMetadata
        {
            Id = url, WebpageUrl = url, Title = "Sample playlist", Uploader = "Sample channel",
            Entries = Enumerable.Range(1, Math.Min(limit ?? 200, 200)).Select(i => new PlaylistEntry
            {
                Id = $"{url}-{i}", Url = $"{url}/{i}", Title = $"Sample upload {i}", DurationSeconds = 60 * i, ViewCount = 1000 * i,
                UploadDate = new DateOnly(2026, 6, 1).AddDays(-i)
            }).ToArray()
        }));
    }

    private static MediaFormat Video(string id, int height, string codec, string extension, double bitrate) => new()
    {
        FormatId = id, Height = height, Width = height * 16 / 9, VideoCodec = codec, AudioCodec = "none", Extension = extension,
        Fps = 30, VideoBitrateKbps = bitrate, FilesizeBytes = (long)(bitrate * 1000 / 8 * 754)
    };
}
