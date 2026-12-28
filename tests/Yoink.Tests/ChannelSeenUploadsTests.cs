using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yoink.Application.Abstractions;
using Yoink.Domain.Entities;
using Yoink.Domain.Media;
using Yoink.Infrastructure;
using Yoink.Infrastructure.Persistence;
using Yoink.Presentation.ViewModels;
using Yoink.Presentation.ViewModels.Models;
using Yoink.Shared;

namespace Yoink.Tests;

public sealed class ChannelSeenUploadsTests : IDisposable
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"yoinkSeen{Guid.NewGuid():N}.db");

    [Fact]
    public Task Seen_marks_survive_a_restart_and_a_stale_background_update() => DispatcherThread.RunAsync(async () =>
    {
        using (var first = await StartAsync())
        {
            var channels = first.GetRequiredService<ISavedChannelRepository>();
            await channels.AddAsync(new SavedChannelEntry { ChannelUrl = "https://example.com/channel", Name = "Synthetic" });
            var stale = Assert.Single(await channels.GetAllAsync());

            var page = await OpenPageAsync(channels);
            await page.ToggleSeenCommand.ExecuteAsync(page.Uploads[0]);
            await page.ToggleSeenCommand.ExecuteAsync(page.Uploads[1]);
            await page.ToggleSeenCommand.ExecuteAsync(page.Uploads[1]);

            stale.LastCheckedAt = DateTimeOffset.Now;
            await channels.UpdateAsync(stale);
        }

        using var second = await StartAsync();
        var reopened = await OpenPageAsync(second.GetRequiredService<ISavedChannelRepository>());
        Assert.Equal(new[] { true, false, false, false }, reopened.Uploads.Select(upload => upload.IsSeen));

        await reopened.MarkAllAsSeenCommand.ExecuteAsync(null);
        var again = await OpenPageAsync(second.GetRequiredService<ISavedChannelRepository>());
        Assert.All(again.Uploads, upload => Assert.False(upload.IsNew));
    });

    [Theory]
    [InlineData("UCsynthetic", "Synthetic Studio - Videos", "Synthetic Studio")]
    [InlineData("PLsynthetic", "Top Songs - Live", "Top Songs - Live")]
    public Task Followed_channel_is_named_without_the_tab_suffix(string listingId, string title, string expected) => DispatcherThread.RunAsync(async () =>
    {
        using var provider = await StartAsync();
        var channels = provider.GetRequiredService<ISavedChannelRepository>();
        var page = new ChannelsViewModel(channels, new Listing(listingId, "UCsynthetic", title), null!, new TestSettings(), null!, null!, new EmptyLibrary())
        {
            AddChannelUrl = "https://www.youtube.com/@synthetic"
        };

        await page.AddChannelCommand.ExecuteAsync(null);

        Assert.Equal(expected, Assert.Single(await channels.GetAllAsync()).Name);
    });

    [Fact]
    public async Task A_database_from_an_earlier_version_gains_the_seen_column()
    {
        using var provider = await StartAsync();
        await using (var db = await provider.GetRequiredService<IDbContextFactory<YoinkDbContext>>().CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE Channels DROP COLUMN SeenUploadUrlsJson");

        await provider.InitializeYoinkDatabaseAsync();

        var channels = provider.GetRequiredService<ISavedChannelRepository>();
        await channels.AddAsync(new SavedChannelEntry { ChannelUrl = "https://example.com/old" });
        Assert.Equal("[]", Assert.Single(await channels.GetAllAsync()).SeenUploadUrlsJson);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_database);
    }

    private async Task<ServiceProvider> StartAsync()
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<YoinkDbContext>(options => options.UseSqlite($"Data Source={_database}"));
        services.AddSingleton<StoreVersions>();
        services.AddSingleton<ISavedChannelRepository, SavedChannelRepository>();
        var provider = services.BuildServiceProvider();
        await provider.InitializeYoinkDatabaseAsync();
        return provider;
    }

    private static async Task<ChannelsViewModel> OpenPageAsync(ISavedChannelRepository channels)
    {
        var page = new ChannelsViewModel(channels, new Listing(), null!, new TestSettings(), null!, null!, new EmptyLibrary());
        await page.LoadAsync();
        return page;
    }

    private sealed class Listing(string? id = null, string? channelId = null, string title = "Synthetic channel") : IMediaInspector
    {
        public MediaSourceKind DetectKind(string url) => MediaSourceKind.Channel;
        public Task<Result<MediaMetadata>> InspectAsync(string url, CancellationToken ct = default, bool forceRefresh = false) => throw new NotSupportedException();
        public Task<CachedPlaylist?> GetCachedPlaylistAsync(string url, int? limit = null, CancellationToken ct = default) => Task.FromResult<CachedPlaylist?>(null);
        public Task<Result<PlaylistMetadata>> InspectPlaylistAsync(string url, int? limit = null, CancellationToken ct = default) =>
            Task.FromResult(Result<PlaylistMetadata>.Success(new PlaylistMetadata
            {
                Id = id ?? url, ChannelId = channelId, WebpageUrl = url, Title = title,
                Entries = new[] { new Yoink.Domain.Media.PlaylistEntry { Id = url, Url = url + "/item", Title = "Synthetic upload" } }
            }));
    }

    private sealed class EmptyLibrary : ILibraryRepository
    {
        public Task<IReadOnlyList<LibraryEntry>> GetAllAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<LibraryEntry>>(Array.Empty<LibraryEntry>());
        public Task<LibraryEntry?> FindByPathAsync(string path, CancellationToken ct) => Task.FromResult<LibraryEntry?>(null);
        public Task UpsertAsync(LibraryEntry entry, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(int id, CancellationToken ct) => Task.CompletedTask;
    }
}
