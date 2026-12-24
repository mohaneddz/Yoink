using Yoink.Domain.Media;
using Yoink.Infrastructure.Ytdlp;

namespace Yoink.Tests;

public sealed class PlaylistListingCacheTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "yoink-listing-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Listings_survive_a_restart_and_depend_on_link_limit_and_connection()
    {
        const string url = "https://example.com/channel/videos";
        var key = PlaylistListingCache.KeyFor(url, 50, "", "");
        await new PlaylistListingCache(_directory).StoreAsync(key, url, Listing(url));
        var restored = await new PlaylistListingCache(_directory).GetAsync(key, TestContext.Current.CancellationToken);
        Assert.Equal("Entry", Assert.Single(restored!.Playlist.Entries).Title);
        Assert.Equal(new DateOnly(2026, 5, 1), restored.Playlist.Entries[0].UploadDate);
        Assert.True(restored.IsFresh(TimeSpan.FromMinutes(1)));
        Assert.Equal(4, new[]
        {
            key, PlaylistListingCache.KeyFor(url, 100, "", ""), PlaylistListingCache.KeyFor(url, 50, "socks5://localhost", ""),
            PlaylistListingCache.KeyFor(url, 50, "", "cookies.txt")
        }.Distinct().Count());
    }

    [Theory]
    [InlineData("https://pornhub.com/channels/sample", null)]
    [InlineData("https://example.com/playlist?list=1", "private")]
    public async Task Private_listings_are_never_written_to_disk(string url, string? availability)
    {
        var cache = new PlaylistListingCache(_directory);
        var key = PlaylistListingCache.KeyFor(url, null, "", "");
        await cache.StoreAsync(key, url, Listing(url, availability));
        Assert.NotNull(await cache.GetAsync(key, TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task A_damaged_file_counts_as_missing()
    {
        var key = PlaylistListingCache.KeyFor("https://example.com", null, "", "");
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, key + ".json"), "{ broken", TestContext.Current.CancellationToken);
        Assert.Null(await new PlaylistListingCache(_directory).GetAsync(key, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_channel_without_a_tab_is_not_an_error()
    {
        Assert.True(YtDlpInspector.IsMissingChannelTab("ERROR: [youtube:tab] @jawed: This channel does not have a shorts tab"));
        Assert.False(YtDlpInspector.IsMissingChannelTab("ERROR: [youtube:tab] @jawed: Unable to download API page"));
    }

    private static PlaylistMetadata Listing(string url, string? availability = null) => new()
    {
        Id = "listing", WebpageUrl = url, Title = "Listing", Availability = availability,
        Entries = new[] { new PlaylistEntry { Id = "1", Url = url + "/1", Title = "Entry", UploadDate = new DateOnly(2026, 5, 1) } }
    };

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
