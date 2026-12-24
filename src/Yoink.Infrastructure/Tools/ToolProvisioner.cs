using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yoink.Application.Abstractions;
using Yoink.Infrastructure.Processes;
using Yoink.Shared;

namespace Yoink.Infrastructure.Tools;

/// <summary>
/// Locates yt-dlp and ffmpeg, downloading the official standalone builds into a local tools
/// directory when they are missing, so the app is self-contained on any machine.
/// Resolution order: explicit settings path → app "tools" dir → local app-data tools dir → system PATH.
/// </summary>
public sealed class ToolProvisioner : IToolProvisioner
{
    // The folder build starts in under a second. The single-file exe unpacks itself on every run,
    // which adds several seconds to each lookup and download.
    private const string YtDlpZipName = "yt-dlp_win.zip";
    private const string YtDlpReleaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";
    private const string FfmpegZipUrl = "https://github.com/yt-dlp/FFmpeg-Builds/releases/latest/download/ffmpeg-master-latest-win64-gpl.zip";

    private readonly ISettingsService _settings;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProcessRunner _runner;
    private readonly ILogger<ToolProvisioner> _logger;
    private readonly string _toolsDir;
    private readonly string _appToolsDir;
    private readonly YtDlpInstallation _ytDlpInstall;

    private readonly SemaphoreSlim _ensureGate = new(1, 1);
    private readonly SemaphoreSlim _ytDlpInstallGate = new(1, 1);
    private string _ytDlp = string.Empty;
    private string _ffmpeg = string.Empty;
    private string _ffprobe = string.Empty;

    public ToolUpdateInfo LastUpdateInfo { get; private set; } = new(false, null, null, false, null, false, DateTimeOffset.MinValue);

    public ToolProvisioner(
        ISettingsService settings,
        IHttpClientFactory httpFactory,
        ProcessRunner runner,
        ILogger<ToolProvisioner> logger)
        : this(settings, httpFactory, runner, logger, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yoink", "tools"))
    {
    }

    internal ToolProvisioner(
        ISettingsService settings,
        IHttpClientFactory httpFactory,
        ProcessRunner runner,
        ILogger<ToolProvisioner> logger,
        string toolsDir)
    {
        _settings = settings;
        _httpFactory = httpFactory;
        _runner = runner;
        _logger = logger;

        _toolsDir = toolsDir;
        _ytDlpInstall = new YtDlpInstallation(Path.Combine(toolsDir, "yt-dlp"));
        _appToolsDir = Path.Combine(AppContext.BaseDirectory, "tools");
        Directory.CreateDirectory(_toolsDir);

        ResolveAll();
    }

    public ToolPaths Paths => new(_ytDlp, _ffmpeg, _ffprobe);

    public bool IsReady => File.Exists(_ytDlp) && File.Exists(_ffmpeg);

    public async Task<Result<ToolPaths>> EnsureAsync(IProgress<string>? log = null, CancellationToken ct = default)
    {
        // Serialize provisioning so concurrent callers (startup + first inspect) don't race on downloads.
        await _ensureGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ResolveAll();
            if (IsReady)
            {
                return Result<ToolPaths>.Success(Paths);
            }

            if (!File.Exists(_ytDlp))
            {
                log?.Report("Downloading yt-dlp…");
                await ProvisionYtDlpAsync(log, ct).ConfigureAwait(false);
                log?.Report("yt-dlp ready.");
            }

            if (!File.Exists(_ffmpeg))
            {
                log?.Report("Downloading ffmpeg (this can take a minute)…");
                await ProvisionFfmpegAsync(log, ct).ConfigureAwait(false);
                log?.Report("ffmpeg ready.");
            }

            if (!IsReady)
            {
                return Result<ToolPaths>.Failure("Tools could not be provisioned.");
            }

            return Result<ToolPaths>.Success(Paths);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tool provisioning failed");
            return Result<ToolPaths>.Failure($"Tool provisioning failed: {ex.Message}");
        }
        finally
        {
            _ensureGate.Release();
        }
    }

    public async Task UpgradeSlowYtDlpAsync(CancellationToken ct = default)
    {
        ResolveAll();
        if (!string.Equals(_ytDlp, Path.Combine(_toolsDir, "yt-dlp.exe"), StringComparison.OrdinalIgnoreCase)
            || !File.Exists(_ytDlp))
        {
            return;
        }

        try
        {
            await ProvisionYtDlpAsync(null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not install the faster yt-dlp build; keeping the current one");
        }
    }

    public async Task<IReadOnlyList<ToolStatus>> GetStatusAsync(CancellationToken ct = default)
    {
        ResolveAll();
        var list = new List<ToolStatus>
        {
            await ProbeVersionAsync("yt-dlp", _ytDlp, new[] { "--version" }, ct).ConfigureAwait(false),
            await ProbeVersionAsync("ffmpeg", _ffmpeg, new[] { "-version" }, ct).ConfigureAwait(false)
        };
        return list;
    }

    public async Task<ToolUpdateInfo> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        ResolveAll();
        var ytStatus = await ProbeVersionAsync("yt-dlp", _ytDlp, new[] { "--version" }, ct).ConfigureAwait(false);
        var ffStatus = await ProbeVersionAsync("ffmpeg", _ffmpeg, new[] { "-version" }, ct).ConfigureAwait(false);

        string? latestYtDlp = null;
        var ytUpdateAvailable = false;

        try
        {
            var client = _httpFactory.CreateClient("tools");
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest");
            request.Headers.UserAgent.ParseAdd("Yoink/1.0 (Windows)");
            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("tag_name", out var tagEl))
                {
                    latestYtDlp = tagEl.GetString()?.Trim().TrimStart('v');
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to query GitHub for latest yt-dlp release");
        }

        if (!string.IsNullOrWhiteSpace(latestYtDlp))
        {
            if (string.IsNullOrWhiteSpace(ytStatus.Version))
            {
                ytUpdateAvailable = true;
            }
            else
            {
                var cur = NormalizeVersionDate(ytStatus.Version);
                var lat = NormalizeVersionDate(latestYtDlp);
                ytUpdateAvailable = string.Compare(cur, lat, StringComparison.OrdinalIgnoreCase) < 0;
            }
        }

        var ffUpdateAvailable = !ffStatus.Available;

        var info = new ToolUpdateInfo(
            UpdateAvailable: ytUpdateAvailable || ffUpdateAvailable,
            CurrentYtDlpVersion: ytStatus.Version,
            LatestYtDlpVersion: latestYtDlp ?? ytStatus.Version,
            YtDlpUpdateAvailable: ytUpdateAvailable,
            CurrentFfmpegVersion: ffStatus.Version,
            FfmpegUpdateAvailable: ffUpdateAvailable,
            LastChecked: DateTimeOffset.Now
        );

        LastUpdateInfo = info;
        return info;
    }

    public async Task<Result> UpdateAllToolsAsync(IProgress<string>? log = null, CancellationToken ct = default)
    {
        log?.Report("Updating yt-dlp…");
        var resultYt = await UpdateYtDlpAsync(log, ct).ConfigureAwait(false);
        if (resultYt.IsFailure)
        {
            return resultYt;
        }

        // If ffmpeg is managed or missing, update/provision it
        if (!_ffmpeg.StartsWith(_toolsDir, StringComparison.OrdinalIgnoreCase) || !File.Exists(_ffmpeg))
        {
            log?.Report("Updating ffmpeg…");
            var resultFf = await UpdateFfmpegAsync(log, ct).ConfigureAwait(false);
            if (resultFf.IsFailure)
            {
                return resultFf;
            }
        }

        await CheckForUpdatesAsync(ct).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result> UpdateYtDlpAsync(IProgress<string>? log = null, CancellationToken ct = default)
    {
        ResolveAll();
        try
        {
            // If we manage the copy, re-download the latest release; otherwise ask yt-dlp to self-update.
            if (_ytDlp.StartsWith(_toolsDir, StringComparison.OrdinalIgnoreCase) || !File.Exists(_ytDlp))
            {
                log?.Report("Updating yt-dlp…");
                await ProvisionYtDlpAsync(log, ct).ConfigureAwait(false);
            }
            else
            {
                var result = await _runner.RunCaptureAsync(_ytDlp, new[] { "-U" }, ct).ConfigureAwait(false);
                var combinedOutput = $"{result.StandardOutput} {result.StandardError}";
                if (!result.Success || combinedOutput.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
                {
                    log?.Report("External yt-dlp self-update unsupported; downloading standalone binary…");
                    await ProvisionYtDlpAsync(log, ct).ConfigureAwait(false);
                }
                else
                {
                    log?.Report(result.StandardOutput.Trim());
                }
            }

            log?.Report("yt-dlp updated.");
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure(ex.Message);
        }
    }

    public async Task<Result> UpdateFfmpegAsync(IProgress<string>? log = null, CancellationToken ct = default)
    {
        try
        {
            log?.Report("Downloading ffmpeg…");
            await ProvisionFfmpegAsync(log, ct).ConfigureAwait(false);
            log?.Report("ffmpeg updated.");
            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update ffmpeg");
            return Result.Failure(ex.Message);
        }
    }

    private static string NormalizeVersionDate(string v)
    {
        var parts = v.Split(new[] { '.', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 && int.TryParse(parts[0], out var y) && int.TryParse(parts[1], out var m) && int.TryParse(parts[2], out var d))
        {
            return $"{y:D4}{m:D2}{d:D2}";
        }
        return v.Trim();
    }

    private async Task<ToolStatus> ProbeVersionAsync(string name, string path, string[] args, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return new ToolStatus(name, false, null, path);
        }

        try
        {
            var result = await _runner.RunCaptureAsync(path, args, ct).ConfigureAwait(false);
            var version = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            return new ToolStatus(name, result.Success, version, path);
        }
        catch
        {
            return new ToolStatus(name, false, null, path);
        }
    }

    private void ResolveAll()
    {
        var s = _settings.Current;
        _ytDlp = Resolve(s.YtDlpPath, "yt-dlp.exe", _ytDlpInstall.FindCurrent());
        _ffmpeg = Resolve(s.FfmpegPath, "ffmpeg.exe");
        _ffprobe = ResolveSibling(_ffmpeg, "ffprobe.exe");
    }

    private string Resolve(string settingPath, string exeName, string? managed = null)
    {
        if (!string.IsNullOrWhiteSpace(settingPath) && File.Exists(settingPath))
        {
            return settingPath;
        }

        var appLocal = Path.Combine(_appToolsDir, exeName);
        if (File.Exists(appLocal))
        {
            return appLocal;
        }

        if (managed is not null)
        {
            return managed;
        }

        var local = Path.Combine(_toolsDir, exeName);
        if (File.Exists(local))
        {
            return local;
        }

        var onPath = FindOnPath(exeName);
        return onPath ?? local; // default to the managed location (to be provisioned)
    }

    private string ResolveSibling(string primaryExe, string siblingName)
    {
        var dir = Path.GetDirectoryName(primaryExe);
        if (dir is not null)
        {
            var candidate = Path.Combine(dir, siblingName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return FindOnPath(siblingName) ?? Path.Combine(_toolsDir, siblingName);
    }

    private static string? FindOnPath(string exeName)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVar))
        {
            return null;
        }

        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Malformed PATH segment; skip.
            }
        }

        return null;
    }

    private async Task ProvisionYtDlpAsync(IProgress<string>? log, CancellationToken ct)
    {
        await _ytDlpInstallGate.WaitAsync(ct).ConfigureAwait(false);
        var zipPath = Path.Combine(_toolsDir, $"yt-dlp-{Guid.NewGuid():N}.zip");
        try
        {
            await DownloadFileAsync(YtDlpReleaseUrl + YtDlpZipName, zipPath, log, ct).ConfigureAwait(false);
            var sums = await _httpFactory.CreateClient("tools")
                .GetStringAsync(YtDlpReleaseUrl + "SHA2-256SUMS", ct).ConfigureAwait(false);

            _ytDlp = await _ytDlpInstall.InstallAsync(zipPath, YtDlpInstallation.FindChecksum(sums, YtDlpZipName),
                async exe => (await _runner.RunCaptureAsync(exe, new[] { "--version" }, ct).ConfigureAwait(false)).Success,
                ct).ConfigureAwait(false);
        }
        finally
        {
            try { File.Delete(zipPath); } catch { /* best effort */ }
            _ytDlpInstallGate.Release();
        }
    }

    private async Task ProvisionFfmpegAsync(IProgress<string>? log, CancellationToken ct)
    {
        var zipPath = Path.Combine(_toolsDir, "ffmpeg-download.zip");
        await DownloadFileAsync(FfmpegZipUrl, zipPath, log, ct).ConfigureAwait(false);

        log?.Report("Extracting ffmpeg…");
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            foreach (var wanted in new[] { "ffmpeg.exe", "ffprobe.exe" })
            {
                var entry = archive.Entries.FirstOrDefault(e =>
                    e.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
                if (entry is not null)
                {
                    var dest = Path.Combine(_toolsDir, wanted);
                    entry.ExtractToFile(dest, overwrite: true);
                }
            }
        }

        try { File.Delete(zipPath); } catch { /* best effort */ }

        _ffmpeg = Path.Combine(_toolsDir, "ffmpeg.exe");
        _ffprobe = Path.Combine(_toolsDir, "ffprobe.exe");
    }

    private async Task DownloadFileAsync(string url, string destination, IProgress<string>? log, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient("tools");
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? -1L;
        var tmp = destination + ".part";

        await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = File.Create(tmp))
        {
            var buffer = new byte[81920];
            long read = 0;
            int lastPercent = -1;
            int n;
            while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                read += n;
                if (total > 0)
                {
                    var percent = (int)(read * 100 / total);
                    if (percent != lastPercent && percent % 10 == 0)
                    {
                        lastPercent = percent;
                        log?.Report($"  {percent}% ({read / 1_048_576} / {total / 1_048_576} MB)");
                    }
                }
            }
        }

        if (File.Exists(destination))
        {
            File.Delete(destination);
        }

        File.Move(tmp, destination);
    }
}
