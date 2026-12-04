using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using GUIClient.Tests.Resources;
using GUIClient.Tools;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.ExploitationSignals;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// S62 §10 / T467 — the pure half of the ATT&amp;CK catalogue on the desktop: what is searched and how often, what a
/// catalogue entry or its absence says about a linked technique, what the user reads when the server refuses a
/// technique, what is sent, and the link to MITRE. Free text is never sent while a catalogue is loaded.
/// </summary>
[TestSubject(typeof(AttackCatalogueChoices))]
public class AttackCatalogueChoicesTest
{
    private static AttackCatalogueTechniqueDto Entry(string id = "T1059.001", string name = "PowerShell",
        bool revoked = false, bool deprecated = false, string? revokedBy = null) => new()
    {
        TechniqueId = id, Name = name, Revoked = revoked, Deprecated = deprecated, RevokedByTechniqueId = revokedBy
    };

    private static string Echo(string key) => key + ":{0}";

    // --- the search -----------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("p")]
    [InlineData(" t ")]
    public void TestTooLittleTextSearchesNothing(string? typed) =>
        Assert.Null(AttackCatalogueChoices.SearchQuery(typed));

    [Theory]
    [InlineData("  power ", "power")]
    [InlineData("T1059", "T1059")]
    [InlineData("po\u0007wer\nshell", "powershell")]
    public void TestTheQueryIsTrimmedAndFreeOfControlCharacters(string typed, string expected) =>
        Assert.Equal(expected, AttackCatalogueChoices.SearchQuery(typed));

    [Fact]
    public void TestTheQueryNeverExceedsWhatTheServerAccepts()
    {
        var query = AttackCatalogueChoices.SearchQuery(new string('a', 200));

        Assert.Equal(64, query!.Length);
        Assert.Equal(64, AttackCatalogueChoices.QueryMaxLength);
    }

    [Fact]
    public void TestTheSuggestionsAreDebouncedAndOnePageWithinTheServersBound()
    {
        Assert.InRange(AttackCatalogueChoices.SearchDelay.TotalMilliseconds, 200, 1000);
        Assert.InRange(AttackCatalogueChoices.SuggestionPageSize, 1, 50);
    }

    [Fact]
    public void TestASuggestionReadsIdentifierAndName() =>
        Assert.Equal("T1059.001 — PowerShell", AttackCatalogueChoices.EntryText(Entry()));

    // --- the seals ------------------------------------------------------------------------------

    [Fact]
    public void TestARevokedEntryIsSealedRevokedEvenWhenDeprecatedToo() =>
        Assert.Equal(AttackTechniqueSeal.Revoked,
            AttackCatalogueChoices.SealFor(true, Entry(revoked: true, deprecated: true), lookupFailed: false));

    [Fact]
    public void TestADeprecatedEntryIsSealedDeprecated() =>
        Assert.Equal(AttackTechniqueSeal.Deprecated,
            AttackCatalogueChoices.SealFor(true, Entry(deprecated: true), lookupFailed: false));

    [Fact]
    public void TestAnActiveEntryHasNoSeal() =>
        Assert.Equal(AttackTechniqueSeal.None, AttackCatalogueChoices.SealFor(true, Entry(), lookupFailed: false));

    [Fact]
    public void TestAnIdTheLoadedCatalogueDoesNotHaveIsOutsideIt() =>
        Assert.Equal(AttackTechniqueSeal.OutsideCatalogue,
            AttackCatalogueChoices.SealFor(true, null, lookupFailed: false));

    [Fact]
    public void TestWithoutACatalogueNothingIsOutsideIt() =>
        Assert.Equal(AttackTechniqueSeal.None, AttackCatalogueChoices.SealFor(false, null, lookupFailed: false));

    [Fact]
    public void TestAFailedLookupIsNeverReadAsOutsideTheCatalogue() =>
        Assert.Equal(AttackTechniqueSeal.None, AttackCatalogueChoices.SealFor(true, null, lookupFailed: true));

    [Fact]
    public void TestARevokedSealNamesTheReplacementWhenThereIsOne()
    {
        Assert.Equal("AttackTechniqueRevokedMSG:T1059.001",
            AttackCatalogueChoices.SealText(AttackTechniqueSeal.Revoked, "T1059.001", Echo));
        Assert.Equal("AttackTechniqueRevokedNoReplacementMSG:",
            AttackCatalogueChoices.SealText(AttackTechniqueSeal.Revoked, null, Echo));
        Assert.Equal("AttackTechniqueRevokedNoReplacementMSG:",
            AttackCatalogueChoices.SealText(AttackTechniqueSeal.Revoked, "  ", Echo));
    }

    [Theory]
    [InlineData(AttackTechniqueSeal.Deprecated, "AttackTechniqueDeprecatedMSG:")]
    [InlineData(AttackTechniqueSeal.OutsideCatalogue, "AttackTechniqueNotInCatalogueMSG:")]
    public void TestEachOtherSealHasItsOwnWords(AttackTechniqueSeal seal, string expected) =>
        Assert.Equal(expected, AttackCatalogueChoices.SealText(seal, null, Echo));

    [Fact]
    public void TestNoSealIsNoText() =>
        Assert.Null(AttackCatalogueChoices.SealText(AttackTechniqueSeal.None, null, Echo));

    [Fact]
    public void TestEverySealWithTextHasATooltipSoColourIsNeverTheOnlySignal()
    {
        foreach (var seal in new[] { AttackTechniqueSeal.Revoked, AttackTechniqueSeal.Deprecated, AttackTechniqueSeal.OutsideCatalogue })
        {
            Assert.False(string.IsNullOrWhiteSpace(AttackCatalogueChoices.SealText(seal, null, Echo)));
            Assert.False(string.IsNullOrWhiteSpace(AttackCatalogueChoices.SealTooltip(seal, null, Echo)));
        }

        Assert.Equal("AttackTechniqueRevokedTipMSG:T1059.001",
            AttackCatalogueChoices.SealTooltip(AttackTechniqueSeal.Revoked, "T1059.001", Echo));
        Assert.Null(AttackCatalogueChoices.SealTooltip(AttackTechniqueSeal.None, null, Echo));
    }

    // --- the refusals ---------------------------------------------------------------------------

    [Theory]
    [InlineData(AttackTechniqueRejectedException.UnknownTechnique, null, "AttackTechniqueUnknownMSG")]
    [InlineData(AttackTechniqueRejectedException.RevokedTechnique, "T1059.001", "AttackTechniqueRevokedRefusedMSG")]
    [InlineData(AttackTechniqueRejectedException.RevokedTechnique, null, "AttackTechniqueRevokedRefusedNoReplacementMSG")]
    [InlineData(AttackTechniqueRejectedException.TooManyTechniques, null, "AttackTechniqueTooManyMSG")]
    public void TestEachRefusalCodeMapsToItsOwnMessageKey(string code, string? replacement, string expected) =>
        Assert.Equal(expected, AttackCatalogueChoices.RefusalKey(code, replacement));

    [Fact]
    public void TestAnUnknownCodeHasNoKeyOfItsOwn() =>
        Assert.Null(AttackCatalogueChoices.RefusalKey("invalid_parameter", null));

    [Fact]
    public void TestARefusalReadsWithTheIdTheReplacementAndTheCap()
    {
        string Localize(string key) => key switch
        {
            "AttackTechniqueUnknownMSG" => "{0} is unknown",
            "AttackTechniqueRevokedRefusedMSG" => "{0} revoked, use {1}",
            "AttackTechniqueRevokedRefusedNoReplacementMSG" => "{0} revoked",
            "AttackTechniqueTooManyMSG" => "at most {0}",
            _ => key
        };

        Assert.Equal("T9999 is unknown", AttackCatalogueChoices.RefusalText(
            new AttackTechniqueRejectedException("unknown_technique", "T9999", "server"), Localize));
        Assert.Equal("T1086 revoked, use T1059.001", AttackCatalogueChoices.RefusalText(
            new AttackTechniqueRejectedException("revoked_technique", "T1086", "server", "T1059.001"), Localize));
        Assert.Equal("T1086 revoked", AttackCatalogueChoices.RefusalText(
            new AttackTechniqueRejectedException("revoked_technique", "T1086", "server"), Localize));
        Assert.Equal("at most 100", AttackCatalogueChoices.RefusalText(
            new AttackTechniqueRejectedException("too_many_techniques", "T1190", "server"), Localize));
    }

    [Fact]
    public void TestARefusalWithACodeWeDoNotKnowKeepsTheServersSentence() =>
        Assert.Equal("the server's words", AttackCatalogueChoices.RefusalText(
            new AttackTechniqueRejectedException("a_future_code", "T1", "the server's words"), Echo));

    // --- what is sent ---------------------------------------------------------------------------

    [Fact]
    public void TestWithACatalogueTheRequestIsTheChosenEntryNotTheTypedText()
    {
        var request = AttackCatalogueChoices.RequestFor(true, Entry("T1059.001", " PowerShell "), "T9999", "invented");

        Assert.Equal(("T1059.001", "PowerShell"), (request!.TechniqueId, request.TechniqueName));
    }

    [Fact]
    public void TestWithACatalogueTypedTextWithoutAChoiceSendsNothing()
    {
        Assert.Null(AttackCatalogueChoices.RequestFor(true, null, "T1059.001", "PowerShell"));
        Assert.False(AttackCatalogueChoices.CanSubmit(true, null, "T1059.001", "PowerShell", []));
    }

    [Fact]
    public void TestAChosenRevokedEntryIsNotSent()
    {
        var revoked = Entry("T1086", revoked: true, revokedBy: "T1059.001");

        Assert.Null(AttackCatalogueChoices.RequestFor(true, revoked, null, null));
        Assert.False(AttackCatalogueChoices.CanSubmit(true, revoked, null, null, []));
    }

    [Fact]
    public void TestADeprecatedChoiceIsStillLinkable() =>
        Assert.True(AttackCatalogueChoices.CanSubmit(true, Entry(deprecated: true), null, null, []));

    [Fact]
    public void TestAnAlreadyLinkedChoiceIsNotSentAgain()
    {
        Assert.False(AttackCatalogueChoices.CanSubmit(true, Entry(), null, null, ["T1059.001"]));
        Assert.Equal("AttackTechniqueAlreadyLinked", AttackCatalogueChoices.InputErrorKey(true, Entry(), null, null, ["T1059.001"]));
    }

    [Fact]
    public void TestWithoutACatalogueTheCurrentFreeInputRulesHold()
    {
        var request = AttackCatalogueChoices.RequestFor(false, null, " t1059.001 ", " PowerShell ");

        Assert.Equal(("T1059.001", "PowerShell"), (request!.TechniqueId, request.TechniqueName));
        Assert.True(AttackCatalogueChoices.CanSubmit(false, null, "T1059", null, []));
        Assert.False(AttackCatalogueChoices.CanSubmit(false, null, "T105", null, []));
        Assert.Equal("AttackTechniqueIdInvalid", AttackCatalogueChoices.InputErrorKey(false, null, "T105", null, []));
        Assert.Null(AttackCatalogueChoices.InputErrorKey(false, null, null, null, []));
    }

    [Fact]
    public void TestWithACatalogueTypingWithoutChoosingSaysToChoose()
    {
        Assert.Equal("AttackTechniqueChooseFromCatalogue",
            AttackCatalogueChoices.InputErrorKey(true, null, "powersh", null, []));
        Assert.Null(AttackCatalogueChoices.InputErrorKey(true, null, "", null, []));
        Assert.Null(AttackCatalogueChoices.InputErrorKey(true, Entry(), "T1059.001 — PowerShell", null, []));
    }

    // --- the link -------------------------------------------------------------------------------

    [Theory]
    [InlineData("T1059", "https://attack.mitre.org/techniques/T1059/")]
    [InlineData("t1059.001", "https://attack.mitre.org/techniques/T1059/001/")]
    public void TestTheLinkIsBuiltFromTheIdentifierAndAlwaysOpenable(string id, string expected)
    {
        var url = AttackCatalogueChoices.TechniqueUrl(id);

        Assert.Equal(expected, url);
        Assert.True(global::Tools.Security.ExternalUrlPolicy.IsOpenable(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("T105")]
    [InlineData("T1059/../../evil")]
    [InlineData("T1059 -a Calculator")]
    [InlineData("https://evil.example/T1059")]
    public void TestAnythingButATechniqueIdentifierHasNoLink(string? id) =>
        Assert.Null(AttackCatalogueChoices.TechniqueUrl(id));

    // --- the attribution and the version --------------------------------------------------------

    [Fact]
    public void TestTheVersionLineNamesTheVersionOrSaysTheCatalogueIsMissing()
    {
        Assert.Equal("v:18.1", AttackCatalogueChoices.VersionLine(new AttackCatalogueStatusDto { Loaded = true, Version = "18.1" },
            "v:{0}", "missing"));
        Assert.Equal("missing", AttackCatalogueChoices.VersionLine(new AttackCatalogueStatusDto { Loaded = false }, "v:{0}", "missing"));
        Assert.Equal("missing", AttackCatalogueChoices.VersionLine(null, "v:{0}", "missing"));
        Assert.Equal("missing", AttackCatalogueChoices.VersionLine(new AttackCatalogueStatusDto { Loaded = true, Version = " " },
            "v:{0}", "missing"));
    }

    [Fact]
    public void TestTheAppliedLineCarriesVersionCountsAndNeverReadsAbsenceAsZero()
    {
        var status = new AttackCatalogueStatusDto
        {
            Loaded = true, Version = "18.1", AppliedAt = new DateTime(2026, 10, 7, 12, 0, 0, DateTimeKind.Utc),
            Count = 691, RevokedCount = 4, DeprecatedCount = 2, MissingCount = 1
        };

        var line = AttackCatalogueChoices.AppliedLine(status, "v{0}|{1}|{2}|{3}|{4}|{5}", "never");

        Assert.StartsWith("v18.1|", line);
        Assert.EndsWith("|691|4|2|1", line);
        Assert.DoesNotContain("||", line);

        Assert.Equal("never", AttackCatalogueChoices.AppliedLine(null, "{0}", "never"));
        Assert.Equal("never", AttackCatalogueChoices.AppliedLine(new AttackCatalogueStatusDto { Loaded = false, Count = 9 }, "{0}", "never"));
    }

    // --- keys -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryComputedKeyResolvesIn(string file)
    {
        var declared = XDocument.Load(EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data")
            .Select(d => d.Attribute("name")?.Value)
            .ToHashSet(StringComparer.Ordinal);

        var missing = AttackCatalogueChoices.ComputedKeys.Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
        Assert.True(AttackCatalogueChoices.ComputedKeys.Count >= 12);
    }
}
