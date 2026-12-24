using System.IO.Compression;
using System.Security.Cryptography;

namespace Yoink.Infrastructure.Tools;

/// <summary>
/// Manages side-by-side copies of the yt-dlp folder build. Every install gets its own directory, so an
/// update never touches files that a running download has open.
/// </summary>
internal sealed class YtDlpInstallation
{
    private const string ExeName = "yt-dlp.exe";
    private const string ReadyMarker = ".ready";

    private readonly string _root;

    public YtDlpInstallation(string root) => _root = root;

    /// <summary>Path to the newest completed install, or null when there is none.</summary>
    public string? FindCurrent()
    {
        if (!Directory.Exists(_root)) return null;
        return Directory.EnumerateDirectories(_root)
            .Where(dir => File.Exists(Path.Combine(dir, ReadyMarker)) && File.Exists(Path.Combine(dir, ExeName)))
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .Select(dir => Path.Combine(dir, ExeName))
            .FirstOrDefault();
    }

    public async Task<string> InstallAsync(string zipPath, string? expectedSha256, Func<string, Task<bool>> verify, CancellationToken ct)
    {
        await using (var zip = File.OpenRead(zipPath))
        {
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(zip, ct).ConfigureAwait(false));
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The yt-dlp download did not match its published checksum.");
        }

        var target = Path.Combine(_root, DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"));
        try
        {
            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, target), ct).ConfigureAwait(false);
            var exe = Path.Combine(target, ExeName);
            // The first run also absorbs the antivirus scan, so the user's first lookup stays fast.
            if (!File.Exists(exe) || !await verify(exe).ConfigureAwait(false))
                throw new InvalidDataException("The downloaded yt-dlp build could not be started.");
            await File.WriteAllTextAsync(Path.Combine(target, ReadyMarker), string.Empty, ct).ConfigureAwait(false);
            RemoveOthers(target);
            return exe;
        }
        catch
        {
            TryDelete(target);
            throw;
        }
    }

    public static string? FindChecksum(string sums, string fileName) => sums
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        .Where(parts => parts.Length == 2 && parts[1].TrimStart('*') == fileName)
        .Select(parts => parts[0])
        .FirstOrDefault();

    private void RemoveOthers(string keep)
    {
        foreach (var dir in Directory.EnumerateDirectories(_root).Where(dir => dir != keep))
        {
            // Removing the exe first fails while it is running, which leaves that install intact.
            try { File.Delete(Path.Combine(dir, ExeName)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            TryDelete(dir);
        }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* retried on the next install */ }
    }
}
