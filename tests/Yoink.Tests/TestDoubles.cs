using Yoink.Application.Abstractions;
using Yoink.Domain.Settings;
using Yoink.Shared;

namespace Yoink.Tests;

internal sealed class TestSettings : ISettingsService
{
    public AppSettings Current { get; private set; } = new();
    public int Saves { get; private set; }
    public event EventHandler? Changed;
    public Task LoadAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        Current = settings;
        Saves++;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}

internal class TestTools : IToolProvisioner
{
    public ToolPaths Paths { get; init; } = new("yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe");
    public bool IsReady => true;
    public ToolUpdateInfo LastUpdateInfo { get; set; } = new(false, "test", "test", false, "test", false, DateTimeOffset.UtcNow);
    public Task<Result<ToolPaths>> EnsureAsync(IProgress<string>? log = null, CancellationToken ct = default) => Task.FromResult(Result<ToolPaths>.Success(Paths));
    public virtual Task<IReadOnlyList<ToolStatus>> GetStatusAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ToolStatus>>(Array.Empty<ToolStatus>());
    public virtual Task<ToolUpdateInfo> CheckForUpdatesAsync(CancellationToken ct = default) => Task.FromResult(LastUpdateInfo);
    public virtual Task<Result> UpdateAllToolsAsync(IProgress<string>? log = null, CancellationToken ct = default) => Task.FromResult(Result.Success());
    public Task<Result> UpdateYtDlpAsync(IProgress<string>? log = null, CancellationToken ct = default) => Task.FromResult(Result.Success());
    public Task<Result> UpdateFfmpegAsync(IProgress<string>? log = null, CancellationToken ct = default) => Task.FromResult(Result.Success());
}
