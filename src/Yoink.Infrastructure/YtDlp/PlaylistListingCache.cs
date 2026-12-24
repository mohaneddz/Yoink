using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Yoink.Application.Abstractions;
using Yoink.Domain.Media;

namespace Yoink.Infrastructure.Ytdlp;

/// <summary>
/// Keeps playlist and channel listings in memory and on disk, so they show instantly even after a restart.
/// Private sources and private playlists stay in memory only.
/// </summary>
public sealed class PlaylistListingCache
{
    private const int MaxMemoryEntries = 48;
    private const int MaxFiles = 200;

    private readonly object _sync = new();
    private readonly Dictionary<string, CachedPlaylist> _memory = new();
    private readonly string _directory;
    private readonly TimeProvider _clock;

    public PlaylistListingCache() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yoink", "cache", "listings"))
    {
    }

    internal PlaylistListingCache(string directory, TimeProvider? clock = null)
    {
        _directory = directory;
        _clock = clock ?? TimeProvider.System;
    }

    internal static string KeyFor(string url, int? limit, string? proxy, string? cookies) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{url.Trim()}\n{limit}\n{proxy}\n{cookies}")));

    internal async Task<CachedPlaylist?> GetAsync(string key, CancellationToken ct = default)
    {
        lock (_sync)
            if (_memory.TryGetValue(key, out var cached)) return cached;

        var path = PathFor(key);
        if (!File.Exists(path)) return null;
        try
        {
            await using var input = File.OpenRead(path);
            var stored = await JsonSerializer.DeserializeAsync<CachedPlaylist>(input, cancellationToken: ct).ConfigureAwait(false);
            if (stored?.Playlist is not null) Remember(key, stored);
            return stored?.Playlist is null ? null : stored;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal async Task StoreAsync(string key, string url, PlaylistMetadata playlist)
    {
        var entry = new CachedPlaylist(playlist, _clock.GetUtcNow());
        Remember(key, entry);
        if (SourcePrivacy.IsPrivateSource(url) || SourcePrivacy.IsPrivateSource(playlist.WebpageUrl)
            || string.Equals(playlist.Availability, "private", StringComparison.OrdinalIgnoreCase)) return;

        var path = PathFor(key);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(_directory);
            await using (var output = File.Create(temporary))
                await JsonSerializer.SerializeAsync(output, entry).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
            foreach (var old in new DirectoryInfo(_directory).EnumerateFiles("*.json")
                         .OrderByDescending(file => file.LastWriteTimeUtc).Skip(MaxFiles).ToList())
                old.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The listing is still in memory; losing the saved copy only costs a lookup after a restart.
            try { File.Delete(temporary); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    private void Remember(string key, CachedPlaylist entry)
    {
        lock (_sync)
        {
            if (!_memory.ContainsKey(key) && _memory.Count >= MaxMemoryEntries)
                _memory.Remove(_memory.MinBy(pair => pair.Value.FetchedAt).Key);
            _memory[key] = entry;
        }
    }

    private string PathFor(string key) => Path.Combine(_directory, key + ".json");
}
