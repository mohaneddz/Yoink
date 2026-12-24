using System.IO.Compression;
using System.Text;
using Yoink.Domain.Media;

namespace Yoink.Infrastructure.Ytdlp;

/// <summary>
/// Retains inspected download links in memory so Start need not extract them again. A link that expires
/// sooner than this costs one quick retry with fresh links.
/// </summary>
public sealed class PreparedDownloadCache
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private readonly object _sync = new();
    private readonly TimeProvider _clock;
    private readonly Dictionary<(string Url, string Proxy, string Cookies), Entry> _entries = new();
    private sealed record Entry(byte[] Json, DateTimeOffset Expires);

    public PreparedDownloadCache() : this(TimeProvider.System) { }
    internal PreparedDownloadCache(TimeProvider clock) => _clock = clock;

    internal void Store(string url, string? proxy, string? cookies, string json, MediaMetadata media)
    {
        if (media.IsLive || !media.Formats.Any(f => f.HasVideo || f.HasAudio)) return;
        var packed = Pack(json);
        lock (_sync)
        {
            foreach (var key in _entries.Where(e => e.Value.Expires <= _clock.GetUtcNow()).Select(e => e.Key).ToList())
                _entries.Remove(key);
            if (_entries.Count >= 32) _entries.Remove(_entries.MinBy(e => e.Value.Expires).Key);
            _entries[(url.Trim(), proxy ?? "", cookies ?? "")] = new(packed, _clock.GetUtcNow() + Lifetime);
        }
    }

    internal string? Get(string url, string? proxy, string? cookies)
    {
        lock (_sync)
        {
            var key = (url.Trim(), proxy ?? "", cookies ?? "");
            if (_entries.TryGetValue(key, out var entry) && entry.Expires > _clock.GetUtcNow()) return Unpack(entry.Json);
            _entries.Remove(key);
            return null;
        }
    }

    // One listing can be several megabytes of repetitive text.
    private static byte[] Pack(string json)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest)) gzip.Write(Encoding.UTF8.GetBytes(json));
        return buffer.ToArray();
    }

    private static string Unpack(byte[] packed)
    {
        using var reader = new StreamReader(new GZipStream(new MemoryStream(packed), CompressionMode.Decompress), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    internal void Remove(string url, string? proxy, string? cookies)
    {
        lock (_sync) _entries.Remove((url.Trim(), proxy ?? "", cookies ?? ""));
    }
}
