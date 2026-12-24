namespace Yoink.Presentation.ViewModels.Models;

/// <summary>A subtitle language code paired with a human-readable label for the UI.</summary>
public sealed record SubtitleLanguageOption(string Code, string DisplayName)
{
    public override string ToString() => DisplayName;
}
