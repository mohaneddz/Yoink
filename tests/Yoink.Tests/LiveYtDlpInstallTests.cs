using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Yoink.Infrastructure.Processes;
using Yoink.Infrastructure.Tools;

namespace Yoink.Tests;

/// <summary>
/// Downloads the real yt-dlp release into a temp folder, so these only run when asked for:
/// <c>dotnet test --project tests/Yoink.Tests -- --explicit only</c>
/// </summary>
public sealed class LiveYtDlpInstallTests : IDisposable
{
    private readonly string _tools = Directory.CreateTempSubdirectory("yoinkLive").FullName;
    private readonly ServiceProvider _services = new ServiceCollection().AddHttpClient().BuildServiceProvider();
    private readonly TestSettings _settings = new();

    public void Dispose()
    {
        _services.Dispose();
        Directory.Delete(_tools, recursive: true);
    }

    [Fact(Explicit = true)]
    public async Task A_first_run_downloads_the_folder_build()
    {
        var path = Environment.GetEnvironmentVariable("PATH")!;
        var folders = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var ffmpeg = folders.Select(folder => Path.Combine(folder, "ffmpeg.exe")).FirstOrDefault(File.Exists);
        Assert.SkipWhen(ffmpeg is null, "Needs ffmpeg on PATH so that only yt-dlp is downloaded.");
        _settings.Current.FfmpegPath = ffmpeg!;
        try
        {
            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator,
                folders.Where(folder => !File.Exists(Path.Combine(folder, "yt-dlp.exe")))));
            var provisioner = CreateProvisioner();

            var result = await provisioner.EnsureAsync(ct: TestContext.Current.CancellationToken);

            Assert.True(result.IsSuccess, result.Error);
            await AssertFolderBuildAsync(result.Value!.YtDlpPath);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
        }
    }

    [Fact(Explicit = true)]
    public async Task An_old_single_file_copy_is_upgraded_to_the_folder_build()
    {
        await File.WriteAllTextAsync(Path.Combine(_tools, "yt-dlp.exe"), "single file build", TestContext.Current.CancellationToken);
        var provisioner = CreateProvisioner();

        await provisioner.UpgradeSlowYtDlpAsync(TestContext.Current.CancellationToken);

        await AssertFolderBuildAsync(provisioner.Paths.YtDlpPath);
    }

    private ToolProvisioner CreateProvisioner() => new(_settings, _services.GetRequiredService<IHttpClientFactory>(),
        new ProcessRunner(), NullLogger<ToolProvisioner>.Instance, _tools);

    private async Task AssertFolderBuildAsync(string exe)
    {
        Assert.StartsWith(Path.Combine(_tools, "yt-dlp") + Path.DirectorySeparatorChar, exe);
        var version = await new ProcessRunner().RunCaptureAsync(exe, new[] { "--version" }, TestContext.Current.CancellationToken);
        Assert.True(version.Success, version.StandardError);
        Assert.Empty(Directory.GetFiles(_tools, "*.zip"));
    }
}
