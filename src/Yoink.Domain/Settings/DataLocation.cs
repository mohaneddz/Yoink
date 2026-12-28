namespace Yoink.Domain.Settings;

/// <summary>
/// Where Yoink keeps settings, the database, tools, caches and logs. Setting <c>YOINK_DATA_DIR</c>
/// runs a fully separate copy, for example to try a build without touching the installed one.
/// </summary>
public static class DataLocation
{
    public const string Variable = "YOINK_DATA_DIR";

    /// <summary>True when the data folder was moved with <see cref="Variable"/>.</summary>
    public static bool IsCustom => Custom is not null;

    public static string Root => Custom ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yoink");

    /// <summary>A separate copy keeps its downloads inside its own folder too.</summary>
    public static string DefaultDownloads => Custom is { } root
        ? Path.Combine(root, "downloads")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos", "Yoink");

    private static string? Custom =>
        Environment.GetEnvironmentVariable(Variable) is { } value && !string.IsNullOrWhiteSpace(value)
            ? Path.GetFullPath(value.Trim())
            : null;
}
