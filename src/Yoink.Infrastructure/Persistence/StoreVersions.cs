namespace Yoink.Infrastructure.Persistence;

/// <summary>
/// Change counters shared by the repositories, so a page can tell whether its data moved on since it loaded.
/// They are shared because removing history also removes the matching library rows.
/// </summary>
public sealed class StoreVersions
{
    private int _history;
    private int _library;
    private int _channels;

    public int History => Volatile.Read(ref _history);
    public int Library => Volatile.Read(ref _library);
    public int Channels => Volatile.Read(ref _channels);

    internal void HistoryChanged() => Interlocked.Increment(ref _history);
    internal void LibraryChanged() => Interlocked.Increment(ref _library);
    internal void ChannelsChanged() => Interlocked.Increment(ref _channels);
}
