using Yoink.Domain.Settings;
using Yoink.Presentation.Services;

namespace Yoink.Tests;

[CollectionDefinition(nameof(DataLocationTests), DisableParallelization = true)]
public sealed class DataLocationCollection;

/// <summary>The variable is process wide, so these run on their own.</summary>
[Collection(nameof(DataLocationTests))]
public sealed class DataLocationTests : IDisposable
{
    private readonly string? _previous = Environment.GetEnvironmentVariable(DataLocation.Variable);

    public void Dispose() => Environment.SetEnvironmentVariable(DataLocation.Variable, _previous);

    [Fact]
    public void Default_data_folder_is_in_local_app_data()
    {
        Environment.SetEnvironmentVariable(DataLocation.Variable, null);

        Assert.False(DataLocation.IsCustom);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yoink"), DataLocation.Root);
        Assert.Equal(@"Local\Yoink.Desktop", SingleInstanceService.DefaultName);
    }

    [Fact]
    public void Separate_data_folder_moves_data_and_downloads_and_gets_its_own_instance()
    {
        var folder = Path.Combine(Path.GetTempPath(), "yoinkSeparate");
        Environment.SetEnvironmentVariable(DataLocation.Variable, folder);

        Assert.Equal(folder, DataLocation.Root);
        Assert.Equal(Path.Combine(folder, "downloads"), new AppSettings().DefaultDownloadFolder);
        Assert.StartsWith(@"Local\Yoink.Desktop.", SingleInstanceService.DefaultName);
    }
}
