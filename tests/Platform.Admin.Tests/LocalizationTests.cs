using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;

namespace Platform.Admin.Tests;

public partial class LocalizationTests
{
    private static readonly string Root = FindRepositoryRoot();

    private static string AdminDirectory => Path.Combine(Root, "src", "Platform.Admin");

    private static Dictionary<string, string> Load(string culture) =>
        XDocument.Load(Path.Combine(AdminDirectory, "Resources", $"SharedResource.{culture}.resx"))
            .Root!.Elements("data")
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value, StringComparer.Ordinal);

    [Fact]
    public void Thai_and_english_have_the_same_keys_and_no_blank_values()
    {
        var th = Load("th");
        var en = Load("en");

        th.Keys.Should().BeEquivalentTo(en.Keys);
        th.Values.Concat(en.Values).Should().OnlyContain(v => !string.IsNullOrWhiteSpace(v));
    }

    [Fact]
    public void Every_key_used_by_a_component_exists()
    {
        var used = Directory.EnumerateFiles(Path.Combine(AdminDirectory, "Components"), "*.razor", SearchOption.AllDirectories)
            .SelectMany(f => KeyUsage().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);

        used.Should().NotBeEmpty();
        used.Except(Load("th").Keys).Should().BeEmpty("missing in th");
        used.Except(Load("en").Keys).Should().BeEmpty("missing in en");
    }

    [Fact]
    public void Keys_are_prefixed_by_feature()
    {
        Load("en").Keys.Should().OnlyContain(k => FeaturePrefix().IsMatch(k));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PayBridge.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [GeneratedRegex(@"L\[""([A-Za-z\.]+)""")]
    private static partial Regex KeyUsage();

    [GeneratedRegex(@"^[A-Z][A-Za-z]+\.[A-Za-z\.]+$")]
    private static partial Regex FeaturePrefix();
}
