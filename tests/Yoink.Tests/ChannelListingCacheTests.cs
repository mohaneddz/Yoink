using Yoink.Application.Abstractions;
using Yoink.Domain.Entities;
using Yoink.Domain.Media;
using Yoink.Presentation.ViewModels;
using Yoink.Presentation.ViewModels.Models;
using Yoink.Shared;

namespace Yoink.Tests;

public class ChannelListingCacheTests
{
    [Fact]
    public async Task Revisiting_a_channel_reuses_listings_but_refresh_and_context_changes_fetch_again()
    {
        var settings = new TestSettings();
        var inspector = new Inspector(settings);
        var store = new Store();
        var vm = new ChannelsViewModel(store, inspector, null!, settings, null!, null!, store);
        var first = new SavedChannel { ChannelUrl = "https://example.com/first" };
        var second = new SavedChannel { ChannelUrl = "https://example.com/second" };
        await vm.SelectChannelCommand.ExecuteAsync(first);
        await vm.SelectChannelCommand.ExecuteAsync(second);
        Assert.Equal(8, inspector.Calls);
        await vm.SelectChannelCommand.ExecuteAsync(first);
        Assert.Equal(8, inspector.Calls);
        Assert.All(vm.Uploads, upload => Assert.StartsWith(first.ChannelUrl, upload.Url));
        await vm.RefreshUploadsCommand.ExecuteAsync(null);
        Assert.Equal(12, inspector.Calls);
        settings.Current.CookiesFile = "different-cookies.txt";
        await vm.SelectChannelCommand.ExecuteAsync(first);
        Assert.Equal(16, inspector.Calls);
        await vm.LoadMoreCommand.ExecuteAsync(null);
        Assert.Equal(20, inspector.Calls);
    }

    [Fact]
    public async Task A_failed_listing_is_not_reused_on_the_next_selection()
    {
        var inspector = new Inspector(new TestSettings()) { Fail = true };
        var store = new Store();
        var vm = new ChannelsViewModel(store, inspector, null!, new TestSettings(), null!, null!, store);
        var channel = new SavedChannel { ChannelUrl = "https://example.com/channel" };
        await vm.SelectChannelCommand.ExecuteAsync(channel);
        Assert.Empty(vm.Uploads);
        inspector.Fail = false;
        await vm.SelectChannelCommand.ExecuteAsync(channel);
        Assert.Equal(8, inspector.Calls);
        Assert.NotEmpty(vm.Uploads);
        await vm.SelectChannelCommand.ExecuteAsync(channel);
        Assert.Equal(8, inspector.Calls);
    }

    [Fact]
    public async Task Old_listings_stay_visible_when_the_refresh_fails_and_keep_their_selection()
    {
        var inspector = new Inspector(new TestSettings());
        var store = new Store();
        var vm = new ChannelsViewModel(store, inspector, null!, new TestSettings(), null!, null!, store);
        var channel = new SavedChannel { ChannelUrl = "https://example.com/channel" };
        await vm.SelectChannelCommand.ExecuteAsync(channel);
        vm.Uploads[0].IsSelected = true;
        inspector.AgeSavedListings();
        inspector.Fail = true;
        await vm.SelectChannelCommand.ExecuteAsync(channel);
        Assert.Equal(8, inspector.Calls);
        Assert.Equal(4, vm.Uploads.Count);
        Assert.Equal(1, vm.SelectedUploadCount);
        Assert.NotEmpty(vm.StatusMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task One_failing_tab_does_not_hide_the_others()
    {
        var inspector = new Inspector(new TestSettings()) { FailingTab = "/streams" };
        var store = new Store();
        var vm = new ChannelsViewModel(store, inspector, null!, new TestSettings(), null!, null!, store);
        await vm.SelectChannelCommand.ExecuteAsync(new SavedChannel { ChannelUrl = "https://example.com/channel" });
        Assert.Equal(3, vm.Uploads.Count);
        vm.SelectTabCommand.Execute("Livestreams");
        Assert.Equal(0, vm.VisibleUploadCount);
        Assert.True(vm.ShowNoUploads);
        await vm.SelectChannelCommand.ExecuteAsync(vm.SelectedChannel!);
        Assert.Equal(5, inspector.Calls);
    }

    private sealed class Inspector(TestSettings settings) : IMediaInspector
    {
        private readonly Dictionary<(string, int?, string), CachedPlaylist> _saved = new();
        public int Calls;
        public bool Fail;
        public string? FailingTab;
        public MediaSourceKind DetectKind(string url) => MediaSourceKind.Channel;
        public Task<Result<MediaMetadata>> InspectAsync(string url, CancellationToken ct = default, bool forceRefresh = false) => throw new NotSupportedException();
        public Task<Result<PlaylistMetadata>> InspectPlaylistAsync(string url, int? limit = null, CancellationToken ct = default)
        {
            Calls++;
            if (Fail || url.EndsWith(FailingTab ?? "\n")) return Task.FromResult(Result<PlaylistMetadata>.Failure("Synthetic unavailable source"));
            var listing = new PlaylistMetadata
            {
                Id = url, WebpageUrl = url, Title = "Synthetic channel",
                Entries = new[] { new Yoink.Domain.Media.PlaylistEntry { Id = url, Url = url + "/item", Title = "Synthetic upload" } }
            };
            _saved[(url, limit, settings.Current.CookiesFile)] = new CachedPlaylist(listing, DateTimeOffset.UtcNow);
            return Task.FromResult(Result<PlaylistMetadata>.Success(listing));
        }

        public Task<CachedPlaylist?> GetCachedPlaylistAsync(string url, int? limit = null, CancellationToken ct = default) =>
            Task.FromResult(_saved.GetValueOrDefault((url, limit, settings.Current.CookiesFile)));

        public void AgeSavedListings()
        {
            foreach (var key in _saved.Keys.ToList()) _saved[key] = _saved[key] with { FetchedAt = DateTimeOffset.UtcNow.AddHours(-1) };
        }
    }

    private sealed class Store : ILibraryRepository, ISavedChannelRepository
    {
        Task<IReadOnlyList<LibraryEntry>> ILibraryRepository.GetAllAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<LibraryEntry>>(Array.Empty<LibraryEntry>());
        Task<IReadOnlyList<SavedChannelEntry>> ISavedChannelRepository.GetAllAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<SavedChannelEntry>>(Array.Empty<SavedChannelEntry>());
        public Task<LibraryEntry?> FindByPathAsync(string path, CancellationToken ct) => Task.FromResult<LibraryEntry?>(null);
        public Task UpsertAsync(LibraryEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task AddAsync(SavedChannelEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateAsync(SavedChannelEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task SaveSeenUploadsAsync(int id, string seenUploadUrlsJson, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(int id, CancellationToken ct) => Task.CompletedTask;
    }
}
