using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GUIClient.Models;
using GUIClient.Tests.Resources;
using GUIClient.Tools.Entities;
using JetBrains.Annotations;
using Material.Icons;
using Xunit;

namespace GUIClient.Tests.Tools.Entities;

/// <summary>
/// S64 §6: every entity type the server defines has a colour family, a type this build does not know draws in grey
/// rather than breaking the tree, and every family's class has a style and a defined token behind it. The classes
/// are bound per item, so StyleClassReferenceTest (which reads literal <c>Classes="…"</c>) cannot see them.
/// </summary>
[TestSubject(typeof(EntityTypeColors))]
public class EntityTypeColorsTest
{
    private static string Src([CallerFilePath] string thisFile = "") =>
        new FileInfo(thisFile).Directory!.Parent!.Parent!.Parent!.FullName;

    private static string Styles(string file) => File.ReadAllText(Path.Combine(Src(), "GUIClient", "Styles", file));

    /// <summary>The schema helper finds the YAML relative to its caller's file, which it expects one level higher.</summary>
    private static Model.Entities.EntitiesConfiguration Schema() =>
        EntityConfigurationSchema.Load(Path.Combine(Src(), "GUIClient.Tests", "Resources", "EntityConfigurationSchema.cs"));

    [Fact]
    public void TestEveryDefinitionInTheSchemaHasAFamily()
    {
        var definitions = Schema().Definitions.Keys.ToList();

        Assert.NotEmpty(definitions);
        Assert.All(definitions, type => Assert.NotEqual(EntityColorFamily.Neutral, EntityTypeColors.FamilyOf(type)));
    }

    [Fact]
    public void TestTheMappingNamesNoTypeTheSchemaDoesNotDefine()
    {
        var definitions = Schema().Definitions.Keys.ToHashSet();

        Assert.All(EntityTypeColors.KnownTypes.Keys, type => Assert.Contains(type, definitions));
    }

    [Theory]
    [InlineData("aBrandNewType")]
    [InlineData("Organization")]
    [InlineData("")]
    [InlineData(null)]
    public void TestAnUnknownTypeFallsBackToNeutral(string? type)
    {
        Assert.Equal(EntityColorFamily.Neutral, EntityTypeColors.FamilyOf(type));
        Assert.Equal("entityFamilyNeutral", EntityTypeColors.ColorKeyOf(type));
    }

    [Fact]
    public void TestTypesAreGroupedByMeaningIntoAFewFamilies()
    {
        Assert.Equal(EntityTypeColors.FamilyOf("organization"), EntityTypeColors.FamilyOf("subOrganizationUnit"));
        Assert.Equal(EntityTypeColors.FamilyOf("person"), EntityTypeColors.FamilyOf("team"));
        Assert.Equal(EntityColorFamily.Process, EntityTypeColors.FamilyOf("subProcess"));        // T517
        Assert.Equal(EntityTypeColors.FamilyOf("businessProcess"), EntityTypeColors.FamilyOf("activity"));
        Assert.Equal(EntityTypeColors.FamilyOf("organizationData"),
            EntityTypeColors.FamilyOf("securityClassificationLevel"));
        Assert.NotEqual(EntityTypeColors.FamilyOf("application"), EntityTypeColors.FamilyOf("itService"));

        var used = EntityTypeColors.KnownTypes.Values.Distinct().ToList();
        Assert.InRange(used.Count, 6, 8);
        Assert.Equal(EntityTypeColors.AllFamilies.Count - 1, used.Count);
    }

    [Fact]
    public void TestEveryFamilyHasAnIconStyleAndALabelStyleOverDefinedTokens()
    {
        var window = Styles("WindowStyles.axaml");
        var tokens = Regex.Matches(Styles("Tokens.axaml"), @"x:Key=""(?<key>Nr\w+)""")
            .Select(m => m.Groups["key"].Value).ToHashSet();

        foreach (var family in EntityTypeColors.AllFamilies)
        {
            var css = EntityTypeColors.StyleClass(family);
            foreach (var (selector, token) in new[]
                     {
                         ($"avalonia|MaterialIcon.{css}", $"NrEntity{family}"),
                         ($"TextBlock.listSubtitle.{css}", $"NrEntity{family}Text")
                     })
            {
                var style = Regex.Match(window,
                    $@"<Style Selector=""{Regex.Escape(selector)}"">\s*<Setter Property=""Foreground"" Value=""\{{DynamicResource (?<token>\w+)\}}""/>");
                Assert.True(style.Success, $"No Foreground style for {selector} in WindowStyles.axaml");
                Assert.Equal(token, style.Groups["token"].Value);
                Assert.Contains(token, tokens);
            }
        }
    }

    [Fact]
    public void TestTheLabelStylesComeAfterTheSubtitleTheyOverride()
    {
        var window = Styles("WindowStyles.axaml");
        var subtitle = window.IndexOf(@"<Style Selector=""TextBlock.listSubtitle"">", System.StringComparison.Ordinal);

        Assert.True(subtitle >= 0);
        Assert.All(EntityTypeColors.AllFamilies, family => Assert.True(
            window.IndexOf($"TextBlock.listSubtitle.{EntityTypeColors.StyleClass(family)}",
                System.StringComparison.Ordinal) > subtitle));
    }

    [Fact]
    public void TestATreeNodeCarriesItsTypesClass()
    {
        var node = new TreeNode(1, "Payroll", "businessProcess", "Business process", MaterialIconKind.Folder);
        var future = new TreeNode(2, "Thing", "notYetDefined", "notYetDefined", MaterialIconKind.Forbid);

        Assert.Equal("entityFamilyProcess", node.ColorKey);
        Assert.Equal("entityFamilyNeutral", future.ColorKey);
    }
}
