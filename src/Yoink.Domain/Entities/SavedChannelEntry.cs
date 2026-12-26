namespace Yoink.Domain.Entities;

/// <summary>A channel the user follows for review/queueing (backs the Channels page).</summary>
public sealed class SavedChannelEntry
{
    public int Id { get; set; }
    public string ChannelUrl { get; set; } = string.Empty;
    public string ChannelId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Handle { get; set; } = string.Empty;
    public bool Verified { get; set; }
    public long SubscriberCount { get; set; }
    public long VideoCount { get; set; }
    public string Description { get; set; } = string.Empty;
    public string AvatarUrl { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastCheckedAt { get; set; }
    /// <summary>Recent upload IDs from the last successful check, as a JSON array.</summary>
    public string RecentUploadIdsJson { get; set; } = "[]";
    /// <summary>Links of uploads the user has seen or queued, as a JSON array.</summary>
    public string SeenUploadUrlsJson { get; set; } = "[]";

    /// <summary>How often to re-check this channel for new uploads (spec §7.4 "Change check frequency").</summary>
    public int CheckFrequencyHours { get; set; } = 6;
}
