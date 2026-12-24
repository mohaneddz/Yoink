using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Yoink.Tests;

public class XamlResourceTests
{
    private static readonly Regex KeyPattern = new("x:Key=\"([^\"]+)\"");
    private static readonly Regex ReferencePattern = new(@"\{(?:Static|Dynamic)Resource\s+([\w.]+)\s*\}");

    // A missing key compiles fine and only throws once the template is measured, so check the markup itself.
    [Fact]
    public void EveryReferencedResourceIsReachable()
    {
        var root = PresentationRoot();
        var files = Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !Regex.IsMatch(Path.GetRelativePath(root, path), @"^(bin|obj)[\\/]"))
            .ToDictionary(path => Path.GetRelativePath(root, path), File.ReadAllText);

        var shared = files
            .Where(file => file.Key == "App.xaml" || file.Key.StartsWith("Themes", StringComparison.Ordinal))
            .SelectMany(file => Keys(file.Value))
            .ToHashSet();

        var missing = files.SelectMany(file =>
        {
            var local = Keys(file.Value).ToHashSet();
            return ReferencePattern.Matches(file.Value)
                .Select(match => match.Groups[1].Value)
                .Where(key => !shared.Contains(key) && !local.Contains(key))
                .Distinct()
                .Select(key => $"{file.Key}: {key}");
        }).ToList();

        Assert.NotEmpty(shared);
        Assert.Empty(missing);
    }

    private static IEnumerable<string> Keys(string markup) =>
        KeyPattern.Matches(markup).Select(match => match.Groups[1].Value);

    private static string PresentationRoot([CallerFilePath] string testFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, "..", "..", "src", "Yoink.Presentation"));
}
