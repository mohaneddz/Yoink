using Yoink.Domain.Entities;

namespace Yoink.Application.Abstractions;

public interface IHistoryRepository
{
    /// <summary>Goes up whenever the stored data changes, so callers can skip reloading unchanged data.</summary>
    int Version => 0;

    Task<IReadOnlyList<DownloadHistoryEntry>> GetAllAsync(CancellationToken ct = default);
    Task AddAsync(DownloadHistoryEntry entry, CancellationToken ct = default);
    Task ClearAsync(CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
}

public interface ILibraryRepository
{
    /// <summary>Goes up whenever the stored data changes, so callers can skip reloading unchanged data.</summary>
    int Version => 0;

    Task<IReadOnlyList<LibraryEntry>> GetAllAsync(CancellationToken ct = default);
    Task<LibraryEntry?> FindByPathAsync(string path, CancellationToken ct = default);
    Task UpsertAsync(LibraryEntry entry, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
}

public interface ISavedChannelRepository
{
    /// <summary>Goes up whenever the stored data changes, so callers can skip reloading unchanged data.</summary>
    int Version => 0;

    Task<IReadOnlyList<SavedChannelEntry>> GetAllAsync(CancellationToken ct = default);
    Task AddAsync(SavedChannelEntry entry, CancellationToken ct = default);
    /// <summary>Saves every field except the seen marks, so a background check holding an older row cannot erase them.</summary>
    Task UpdateAsync(SavedChannelEntry entry, CancellationToken ct = default);
    Task SaveSeenUploadsAsync(int id, string seenUploadUrlsJson, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
}

/// <summary>Persists the download queue so it survives an app restart (spec §7.2, §20).</summary>
public interface IQueueRepository
{
    Task<IReadOnlyList<QueueJobEntity>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Inserts a new row (when <see cref="QueueJobEntity.Id"/> is 0) or updates the existing one, returning its id.</summary>
    Task<int> UpsertAsync(QueueJobEntity entry, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
}
