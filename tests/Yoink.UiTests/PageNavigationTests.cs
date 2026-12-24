using Yoink.Presentation.Navigation;
using Yoink.Presentation.ViewModels;

namespace Yoink.UiTests;

[Collection(OffscreenUiCollection.Name)]
public class PageNavigationTests(OffscreenUiThread ui, ITestOutputHelper output)
{
    [Fact]
    public Task Every_page_renders_and_returning_to_it_reuses_its_controls() => ui.RunAsync(async () =>
    {
        using var app = new OffscreenApp(SampleStore.WithItems(300), new SampleInspector());
        foreach (var page in Enum.GetValues<AppPage>())
        {
            var first = app.Navigate(page);
            await app.SettleAsync();
            app.Capture(page.ToString());
            var built = app.Window.Pages.Children.Count;
            app.Navigate(page == AppPage.Download ? AppPage.Queue : AppPage.Download);
            var again = app.Navigate(page);
            output.WriteLine($"{page,-10} first {first.TotalMilliseconds,6:0} ms, again {again.TotalMilliseconds,5:0.0} ms");
            Assert.InRange(app.Window.Pages.Children.Count, built, built + 1);
        }

        Assert.Equal(Enum.GetValues<AppPage>().Length, app.Window.Pages.Children.Count);
    });

    [Fact]
    public Task Library_and_history_reload_only_after_their_data_changes() => ui.RunAsync(async () =>
    {
        var store = SampleStore.WithItems(5);
        using var app = new OffscreenApp(store, new SampleInspector());
        app.Navigate(AppPage.Library);
        app.Navigate(AppPage.History);
        await app.SettleAsync();
        var library = app.Page<LibraryViewModel>(AppPage.Library);
        library.SelectedItem = library.RecentDownloads[2];

        app.Navigate(AppPage.Library);
        app.Navigate(AppPage.History);
        await app.SettleAsync();
        Assert.Equal((1, 1), (store.LibraryReads, store.HistoryReads));

        store.Library.RemoveAt(0);
        store.LibraryVersion++;
        app.Navigate(AppPage.Library);
        await app.SettleAsync();
        Assert.Equal((2, 1), (store.LibraryReads, store.HistoryReads));
        Assert.Equal(4, library.RecentDownloads.Count);
        Assert.Equal(3, library.SelectedItem?.EntryId);
        Assert.Equal(string.Empty, library.StatusMessage);
    });

    [Fact]
    public Task Library_cards_are_added_in_pages() => ui.RunAsync(async () =>
    {
        using var app = new OffscreenApp(SampleStore.WithItems(150), new SampleInspector());
        app.Navigate(AppPage.Library);
        await app.SettleAsync();
        var library = app.Page<LibraryViewModel>(AppPage.Library);
        Assert.Equal((60, 90), (library.GridItems.Count, library.HiddenGridItemCount));
        library.ShowMoreCommand.Execute(null);
        library.ShowMoreCommand.Execute(null);
        Assert.Equal((150, false), (library.GridItems.Count, library.HasMoreGridItems));
        library.SearchText = "number 1";
        Assert.Equal(60, library.GridItems.Count);
    });
}
