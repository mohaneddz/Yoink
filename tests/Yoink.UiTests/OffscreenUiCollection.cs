namespace Yoink.UiTests;

/// <summary>WPF allows one Application per process, so every page test shares the same UI thread.</summary>
[CollectionDefinition(Name)]
public sealed class OffscreenUiCollection : ICollectionFixture<OffscreenUiThread>
{
    public const string Name = "Offscreen UI";
}
