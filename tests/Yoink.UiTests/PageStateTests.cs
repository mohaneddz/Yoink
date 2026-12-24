using Yoink.Presentation.Navigation;
using Yoink.Presentation.Services;
using Yoink.Presentation.ViewModels;

namespace Yoink.UiTests;

[Collection(OffscreenUiCollection.Name)]
public class PageStateTests(OffscreenUiThread ui)
{
    [Fact]
    public Task Download_page_renders_every_mode() => ui.RunAsync(async () =>
    {
        using var app = new OffscreenApp(SampleStore.WithItems(0), new SampleInspector());
        app.Navigate(AppPage.Download);
        var download = app.Page<DownloadViewModel>(AppPage.Download);
        Assert.NotEmpty(download.EmptyStreamsText);
        download.SourceUrl = "https://example.com/video";
        await download.InspectCommand.ExecuteAsync(null);
        Assert.Empty(download.EmptyStreamsText);
        foreach (var mode in Enum.GetValues<DownloadMode>())
        {
            download.SelectModeCommand.Execute(mode);
            await app.SettleAsync();
            app.Capture($"Download{mode}");
        }

        download.SelectModeCommand.Execute(DownloadMode.Video);
        app.Capture("DownloadSmall", 1080, 640);

        Assert.Equal("en", download.EmbeddedSubtitle);
    });

    [Fact]
    public Task Playlist_opens_filters_and_switches_to_audio() => ui.RunAsync(async () =>
    {
        using var app = new OffscreenApp(SampleStore.WithItems(0), new SampleInspector());
        app.Navigate(AppPage.Playlists);
        var playlists = app.Page<PlaylistsViewModel>(AppPage.Playlists);
        Assert.True(playlists.ShowEmptyState);
        playlists.PlaylistUrl = "https://example.com/playlist?list=1";
        await playlists.InspectCommand.ExecuteAsync(null);
        await app.SettleAsync();
        app.Capture("PlaylistsLoaded");
        app.Capture("PlaylistsSmall", 1080, 640);
        Assert.Equal((200, true), (playlists.SelectedCount, playlists.HasSelection));

        playlists.Entries[3].IsSelected = false;
        await playlists.InspectCommand.ExecuteAsync(null);
        Assert.Equal(199, playlists.SelectedCount);

        playlists.CommonFormat = "MP3";
        await app.SettleAsync();
        app.Capture("PlaylistsAudio");
        Assert.Equal(("Best", false), (playlists.VideoQuality, playlists.ShowSubtitles));
        Assert.Contains("320 kbps", playlists.VideoQualityOptions);

        playlists.ClearSelectionCommand.Execute(null);
        Assert.False(playlists.HasSelection);
    });

    [Fact]
    public Task Failed_lookups_explain_themselves_and_leave_the_pages_usable() => ui.RunAsync(async () =>
    {
        var inspector = new SampleInspector { Error = "Video unavailable" };
        using var app = new OffscreenApp(SampleStore.WithItems(0), inspector);
        app.Navigate(AppPage.Download);
        var download = app.Page<DownloadViewModel>(AppPage.Download);
        download.SourceUrl = "https://example.com/video";
        await download.StartDownloadCommand.ExecuteAsync(null);
        await app.SettleAsync();
        app.Capture("DownloadError");
        Assert.Equal("Video unavailable", download.StatusMessage);
        Assert.False(download.IsInspecting);

        app.Navigate(AppPage.Playlists);
        var playlists = app.Page<PlaylistsViewModel>(AppPage.Playlists);
        playlists.PlaylistUrl = "https://example.com/playlist?list=1";
        await playlists.InspectCommand.ExecuteAsync(null);
        await app.SettleAsync();
        app.Capture("PlaylistsError");
        Assert.Equal((true, "Video unavailable"), (playlists.ShowEmptyState, playlists.StatusMessage));

        inspector.Error = null;
        await playlists.InspectCommand.ExecuteAsync(null);
        Assert.True(playlists.HasPlaylist);
    });

    [Fact]
    public Task Pages_render_in_the_dark_theme() => ui.RunAsync(async () =>
    {
        ThemeManager.ApplyTheme("Dark");
        try
        {
            using var app = new OffscreenApp(SampleStore.WithItems(20), new SampleInspector());
            foreach (var page in Enum.GetValues<AppPage>())
            {
                app.Navigate(page);
                if (page == AppPage.Download)
                {
                    var download = app.Page<DownloadViewModel>(page);
                    download.SourceUrl = "https://example.com/video";
                    await download.InspectCommand.ExecuteAsync(null);
                }

                await app.SettleAsync();
                app.Capture($"{page}Dark");
            }
        }
        finally { ThemeManager.ApplyTheme("Light"); }
    });

    [Fact]
    public Task Empty_pages_render() => ui.RunAsync(async () =>
    {
        using var app = new OffscreenApp(SampleStore.WithItems(0), new SampleInspector());
        foreach (var page in new[] { AppPage.Queue, AppPage.Channels, AppPage.Library, AppPage.History })
        {
            app.Navigate(page);
            await app.SettleAsync();
            app.Capture($"{page}Empty");
        }
    });
}
