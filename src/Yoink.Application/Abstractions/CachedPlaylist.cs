using Yoink.Domain.Media;

namespace Yoink.Application.Abstractions;

/// <summary>A playlist or channel listing kept from an earlier lookup, with the time it was fetched.</summary>
public sealed record CachedPlaylist(PlaylistMetadata Playlist, DateTimeOffset FetchedAt)
{
    public bool IsFresh(TimeSpan maxAge) => DateTimeOffset.UtcNow - FetchedAt < maxAge;
}
