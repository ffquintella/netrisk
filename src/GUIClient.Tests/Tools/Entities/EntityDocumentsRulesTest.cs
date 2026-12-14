using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GUIClient.Tools.Entities;
using JetBrains.Annotations;
using Model.Authentication;
using Model.Entities;
using Xunit;

namespace GUIClient.Tests.Tools.Entities;

/// <summary>
/// T504 — the pure half of the Entities screen's document panel and the view's contract with it: shown for business
/// processes only, writes enabled by <c>entities_manage</c>, a picked file refused locally by the server's own limits,
/// a refusal read as its message, and every computed key resolving in all three resource files.
/// </summary>
[TestSubject(typeof(EntityDocumentsRules))]
public class EntityDocumentsRulesTest
{
    private static AuthenticatedUserInfo User(params string[] permissions) =>
        new() { UserName = "u", UserRole = "user", UserPermissions = new List<string>(permissions) };

    [Theory]
    [InlineData("businessProcess", true)]
    [InlineData("application", false)]
    [InlineData("person", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TestThePanelIsShownForBusinessProcessesOnly(string? definition, bool expected)
    {
        Assert.Equal(expected, EntityDocumentsRules.IsShownFor(definition));
    }

    [Fact]
    public void TestAttachingAndRemovingFollowEntitiesManage()
    {
        Assert.False(EntityDocumentsRules.CanManage(null));
        Assert.False(EntityDocumentsRules.CanManage(User("riskmanagement")));
        Assert.True(EntityDocumentsRules.CanManage(User(EntityPermissions.Manage)));
    }

    [Theory]
    [InlineData(1, 0, null)]
    [InlineData(EntityDocumentPolicy.MaxDocumentBytes, EntityDocumentPolicy.MaxDocumentsPerEntity - 1, null)]
    [InlineData(0, 0, EntityDocumentsRules.EmptyKey)]
    [InlineData(EntityDocumentPolicy.MaxDocumentBytes + 1, 0, EntityDocumentsRules.TooLargeKey)]
    [InlineData(1, EntityDocumentPolicy.MaxDocumentsPerEntity, EntityDocumentsRules.LimitReachedKey)]
    public void TestAPickedFileIsRefusedLocallyByTheServersLimits(long bytes, int attached, string? expected)
    {
        Assert.Equal(expected, EntityDocumentsRules.UploadRejectionKey(bytes, attached));
    }

    [Theory]
    [InlineData("{\"error\":\"document_limit_reached\"}", EntityDocumentsRules.LimitReachedKey)]
    [InlineData("{\"error\":\"invalid_parameter\"}", EntityDocumentsRules.UploadFailedKey)]
    [InlineData(null, EntityDocumentsRules.UploadFailedKey)]
    public void TestAnUploadRefusalReadsAsItsMessage(string? server, string expected)
    {
        Assert.Equal(expected, EntityDocumentsRules.FailureKey(server));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5 * 1024 * 1024, "5 MB")]
    public void TestASizeIsWrittenAsPeopleReadIt(long bytes, string expected)
    {
        Assert.Equal(expected, EntityDocumentsRules.SizeText(bytes, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryComputedKeyResolvesIn(string file)
    {
        // ResourcePath resolves from its caller's own path, which assumes a test one folder below the project.
        var declared = XDocument.Parse(Source(Path.Combine("Resources", file))).Root!
            .Elements("data")
            .Select(d => d.Attribute("name")?.Value)
            .ToHashSet(StringComparer.Ordinal);

        var missing = EntityDocumentsRules.MessageKeys.Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
    }

    private static string Source(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "GUIClient", relative);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }

        throw new InvalidOperationException($"Could not find GUIClient/{relative} walking up from {AppContext.BaseDirectory}.");
    }

    /// <summary>
    /// The panel's write buttons are bound to the switches above, the Entities screen shows the panel only when the
    /// view-model says so, and every string the panel binds is a property its view-model declares.
    /// </summary>
    [Fact]
    public void TestThePanelBindsItsButtonsToTheirSwitches()
    {
        var view = Source(Path.Combine("Views", "EntityDocumentsPanel.axaml"));
        var viewModel = Source(Path.Combine("ViewModels", "EntityDocumentsPanelViewModel.cs"));
        var screen = Source(Path.Combine("Views", "EntitiesView.axaml"));

        Assert.Contains("IsEnabled=\"{Binding CanManage}\"", view);
        Assert.Contains("IsEnabled=\"{Binding IsDeleteEnabled}\"", view);
        Assert.Contains("IsVisible=\"{Binding EntityDocumentsPanelViewModel.IsVisible}\"", screen);

        var strings = Regex.Matches(view, @"Binding (?<name>Str\w+)")
            .Select(m => m.Groups["name"].Value).Distinct().ToList();
        Assert.Contains("StrDocuments", strings);
        Assert.All(strings, name => Assert.Matches(new Regex($@"public\s+string\s+{name}\s*\{{\s*get;"), viewModel));
    }
}
