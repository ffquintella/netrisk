using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DAL.Enums;
using GUIClient.Tools.Track9;
using Xunit;

namespace GUIClient.Tests.Track9;

/// <summary>
/// S65 (T491) — the committee secretary area's copy resolves in all three resource files. The enum labels are built at
/// run time (<c>Track9CommitteeSecretary.*Key</c>), which <c>LocalizationCoverageTest</c>'s literal scan cannot see, and
/// that test checks only the neutral and Portuguese files; this one checks en-US too, and the format placeholders.
/// </summary>
public class CommitteeSecretaryLocalizationTest
{
    private static readonly string[] ResourceFiles = ["Localization.resx", "Localization.en-US.resx", "Localization.pt-BR.resx"];

    private static readonly string[] SourceFiles =
    [
        Path.Combine("ViewModels", "Track9", "CommitteeSecretaryViewModel.cs"),
        Path.Combine("ViewModels", "Track9", "RequestCommitteeMeetingDialogViewModel.cs"),
        Path.Combine("ViewModels", "Track9", "RiskCommitteesViewModel.cs")
    ];

    [Fact]
    public void TestEveryEnumLabelOfTheSecretaryAreaExistsInEveryResource()
    {
        var keys = Enum.GetValues<MeetingStatus>().Select(Track9CommitteeSecretary.MeetingStatusKey)
            .Concat(Enum.GetValues<ActingCapacity>().Select(Track9CommitteeSecretary.ActingCapacityKey))
            .Concat(Enum.GetValues<ResolutionKind>().Select(Track9CommitteeSecretary.ResolutionKindKey))
            .ToList();

        Assert.Equal(11, keys.Count);
        AssertDeclaredEverywhere(keys);
    }

    [Fact]
    public void TestEveryLiteralKeyTheSecretaryAreaUsesExistsInEveryResource()
    {
        var pattern = new Regex(@"Localizer\[""(\w+)""\]");
        var keys = SourceFiles
            .SelectMany(file => pattern.Matches(File.ReadAllText(Path.Combine(GuiClientRoot(), file))))
            .Select(match => match.Groups[1].Value)
            .Where(key => key.StartsWith("Track9Secretary", StringComparison.Ordinal)
                          || key == "Track9CommitteeSecretary")
            .Distinct()
            .ToList();

        // A canary for the scan: the area uses dozens of its own keys; finding none means the paths drifted.
        Assert.True(keys.Count > 40, $"found only {keys.Count} secretary keys");
        AssertDeclaredEverywhere(keys);
    }

    /// <summary>A culture whose sentence drops or adds a <c>{n}</c> throws or loses the value at <c>string.Format</c>.</summary>
    [Fact]
    public void TestTheSecretaryFormatStringsHaveTheSamePlaceholdersInEveryCulture()
    {
        var placeholder = new Regex(@"\{\d+\}");
        var byFile = ResourceFiles.ToDictionary(file => file, Values);
        var neutral = byFile["Localization.resx"];
        var offenders = new List<string>();

        foreach (var (key, value) in neutral.Where(pair => pair.Key.StartsWith("Track9Secretary", StringComparison.Ordinal)))
        {
            var expected = Placeholders(placeholder, value);
            foreach (var file in ResourceFiles.Skip(1))
                if (!byFile[file].TryGetValue(key, out var other) || Placeholders(placeholder, other) != expected)
                    offenders.Add($"{file}: {key}");
        }

        Assert.True(offenders.Count == 0, string.Join("\n", offenders));
        Assert.Equal("{0}{1}", Placeholders(placeholder, neutral["Track9SecretaryServingSince"]));
    }

    private static string Placeholders(Regex pattern, string value) =>
        string.Concat(pattern.Matches(value).Select(m => m.Value).Order(StringComparer.Ordinal));

    private static void AssertDeclaredEverywhere(IReadOnlyCollection<string> keys)
    {
        foreach (var file in ResourceFiles)
        {
            var present = Values(file);
            var missing = keys.Where(key => !present.ContainsKey(key)).Order(StringComparer.Ordinal).ToList();
            Assert.True(missing.Count == 0, $"{file} is missing committee secretary keys: {string.Join(", ", missing)}");

            var blank = keys.Where(key => string.IsNullOrWhiteSpace(present[key])).ToList();
            Assert.True(blank.Count == 0, $"{file} has empty committee secretary values: {string.Join(", ", blank)}");
        }
    }

    private static Dictionary<string, string> Values(string file) =>
        XDocument.Load(Path.Combine(GuiClientRoot(), "Resources", file)).Descendants("data")
            .Where(element => element.Attribute("name") is not null)
            .GroupBy(element => (string)element.Attribute("name")!)
            .ToDictionary(group => group.Key, group => (string?)group.First().Element("value") ?? string.Empty,
                StringComparer.Ordinal);

    private static string GuiClientRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "GUIClient");
            if (File.Exists(Path.Combine(path, "GUIClient.csproj"))) return path;
        }

        throw new DirectoryNotFoundException("GUIClient project was not found.");
    }
}
