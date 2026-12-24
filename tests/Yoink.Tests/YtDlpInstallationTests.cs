using System.IO.Compression;
using System.Security.Cryptography;
using Yoink.Infrastructure.Tools;

namespace Yoink.Tests;

public sealed class YtDlpInstallationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("yoink-install-").FullName;
    private string Root => Path.Combine(_dir, "yt-dlp");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Installing_replaces_the_previous_copy()
    {
        var install = new YtDlpInstallation(Root);
        var (zip, hash) = CreateZip("one");
        Assert.Null(install.FindCurrent());

        var first = await install.InstallAsync(zip, hash, _ => Task.FromResult(true), default);
        Assert.Equal(first, install.FindCurrent());

        (zip, hash) = CreateZip("two");
        var second = await install.InstallAsync(zip, hash, _ => Task.FromResult(true), default);
        Assert.Equal(second, install.FindCurrent());
        Assert.Equal("two", File.ReadAllText(second));
        Assert.False(File.Exists(first));
    }

    [Fact]
    public async Task A_running_copy_survives_an_update()
    {
        var install = new YtDlpInstallation(Root);
        var (zip, hash) = CreateZip("one");
        var first = await install.InstallAsync(zip, hash, _ => Task.FromResult(true), default);
        using var running = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.Read);

        (zip, hash) = CreateZip("two");
        var second = await install.InstallAsync(zip, hash, _ => Task.FromResult(true), default);

        Assert.True(File.Exists(first));
        Assert.Equal(second, install.FindCurrent());
    }

    [Fact]
    public async Task A_bad_checksum_or_broken_build_keeps_the_working_copy()
    {
        var install = new YtDlpInstallation(Root);
        var (zip, hash) = CreateZip("one");
        var first = await install.InstallAsync(zip, hash, _ => Task.FromResult(true), default);

        await Assert.ThrowsAsync<InvalidDataException>(() => install.InstallAsync(zip, "00", _ => Task.FromResult(true), default));
        await Assert.ThrowsAsync<InvalidDataException>(() => install.InstallAsync(zip, null, _ => Task.FromResult(true), default));
        await Assert.ThrowsAsync<InvalidDataException>(() => install.InstallAsync(zip, hash, _ => Task.FromResult(false), default));

        Assert.Equal(first, install.FindCurrent());
        Assert.Single(Directory.GetDirectories(Root));
    }

    [Fact]
    public void Checksums_match_the_exact_file_name() =>
        Assert.Equal("bbb", YtDlpInstallation.FindChecksum("aaa  yt-dlp_win_x86.zip\nbbb  yt-dlp_win.zip\n", "yt-dlp_win.zip"));

    private (string Path, string Hash) CreateZip(string content)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("yt-dlp.exe").Open()))
            writer.Write(content);
        return (path, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
    }
}
