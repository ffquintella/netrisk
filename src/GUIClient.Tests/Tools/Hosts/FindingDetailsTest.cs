using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Tools.Hosts;
using JetBrains.Annotations;
using Model.ExploitationSignals;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Tools.Hosts;

/// <summary>
/// The Hosts view's finding details dialog (T669): which CVEs a finding is about, which fields it shows, and how each
/// CVE is explained from the CISA KEV catalogue — found, not found, or a lookup that failed. All examples are invented.
/// </summary>
[TestSubject(typeof(FindingDetailsPresentation))]
public class FindingDetailsTest
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // ---- which CVEs ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("CVE-2099-0001")]
    [InlineData("cve-2099-0001")]
    [InlineData("  Cve-2099-0001 ")]
    public void ATitleThatIsACveIsExtractedInCanonicalForm(string title)
    {
        Assert.Equal(["CVE-2099-0001"], FindingCveIds.Extract(title, null));
    }

    [Fact]
    public void ATitleThatNamesACveInItsTextCountsToo()
    {
        Assert.Equal(["CVE-2099-12345"], FindingCveIds.Extract("CVE-2099-12345: a component overflows its buffer", null));
    }

    [Fact]
    public void TheCvesFieldIsParsedWithoutDuplicatesOrBlanks()
    {
        var ids = FindingCveIds.Extract("A scanner plugin title",
            "CVE-2099-0002, cve-2099-0001 ,, CVE-2099-0002;  \n not-a-cve");

        Assert.Equal(["CVE-2099-0001", "CVE-2099-0002"], ids);
    }

    [Fact]
    public void TheTitleComesFirstAndIsNotRepeatedFromTheField()
    {
        Assert.Equal(["CVE-2099-0003", "CVE-2099-0001"],
            FindingCveIds.Extract("CVE-2099-0003", "CVE-2099-0001,CVE-2099-0003"));
    }

    [Theory]
    [InlineData("SSL certificate has expired", null)]
    [InlineData("XCVE-2099-0001 is not a CVE id", "")]
    [InlineData("CVE-209-0001", "   ")]
    [InlineData(null, "not, a, cve")]
    [InlineData(null, null)]
    public void AFindingThatIsNotACveHasNoCves(string? title, string? cves)
    {
        Assert.Empty(FindingCveIds.Extract(title, cves));
    }

    // ---- fields and sections ------------------------------------------------------------------------------------

    [Fact]
    public void EmptyFieldsAreLeftOut()
    {
        var row = new HostVulnerabilityRow(new Vulnerability { Id = 1, Title = "A finding" }, "None",
            fixTeam: string.Empty, analyst: "  ");

        Assert.Empty(FindingDetailsPresentation.Fields(row, hostName: null, Localize, Invariant));
        Assert.Empty(FindingDetailsPresentation.Sections(row.Source, Localize));
    }

    [Fact]
    public void AFilledFindingShowsEveryFieldInOrderWithItsValueFormatted()
    {
        var vulnerability = new Vulnerability
        {
            Id = 7, Title = "CVE-2099-0001", Score = 7.5, Cvss3BaseScore = 9.8f, Cvss3Vector = "CVSS:3.1/AV:N",
            CvssBaseScore = 10f, CvssVector = "AV:N/AC:L", VprScore = 6.7f, ExploitAvaliable = true,
            ExploitCodeMaturity = "Functional", ExploitedByScanner = false,
            FirstDetection = new DateTime(2099, 1, 2, 3, 4, 0), LastDetection = new DateTime(2099, 2, 3, 4, 5, 0),
            DetectionCount = 3, Technology = "Web server", Cves = "CVE-2099-0001", Xref = "REF-0001",
            VulnerabilityPublicationDate = new DateTime(2098, 12, 1), PatchPublicationDate = new DateTime(2098, 12, 15)
        };
        var row = new HostVulnerabilityRow(vulnerability, "Critical", "Team A", "Analyst A");

        var fields = FindingDetailsPresentation.Fields(row, "app.example.com", Localize, Invariant);

        Assert.Equal(
        [
            ("Host", "app.example.com"), ("Score", "7.5"), ("CVSS-3", "9.8"), ("CVSS-3 vector", "CVSS:3.1/AV:N"),
            ("CVSS", "10.0"), ("CVSS vector", "AV:N/AC:L"), ("VPR score", "6.7"), ("Exploit Available", "Yes"),
            ("Exploit code maturity", "Functional"), ("Exploited by the scanner", "No"),
            ("First Detection", "01/02/2099 03:04"), ("Last Detection", "02/03/2099 04:05"),
            ("Detections", "3"), ("Fix Team", "Team A"), ("Analyst", "Analyst A"), ("Technology", "Web server"),
            ("CVEs", "CVE-2099-0001"), ("Cross-references", "REF-0001"),
            ("Vulnerability Publication Date", "12/01/2098"), ("Patch Publication Date", "12/15/2098")
        ], fields.Select(f => (f.Label, f.Value)).ToArray());
    }

    [Fact]
    public void TheHostFallsBackToTheFindingsOwnHostWhenTheViewPassesNone()
    {
        var row = new HostVulnerabilityRow(
            new Vulnerability { Title = "A finding", Host = new Host { HostName = "host-a.example.com" } },
            "None", string.Empty, string.Empty);

        var field = Assert.Single(FindingDetailsPresentation.Fields(row, " ", Localize, Invariant));
        Assert.Equal(("Host", "host-a.example.com"), (field.Label, field.Value));
    }

    [Fact]
    public void TheTextSectionsAreTheNonBlankOnesTrimmed()
    {
        var sections = FindingDetailsPresentation.Sections(
            new Vulnerability { Title = "A finding", Description = "  It overflows. ", Solution = " ", Details = "Seen on port 0." },
            Localize);

        Assert.Equal([("Description", "It overflows."), ("Details", "Seen on port 0.")],
            sections.Select(s => (s.Title, s.Text)).ToArray());
    }

    // ---- CVE explanations ---------------------------------------------------------------------------------------

    [Fact]
    public void PendingExplanationsCarryTheNvdLinkAndClaimNothing()
    {
        var item = Assert.Single(CveExplanations.Pending(["CVE-2099-0001"]));

        Assert.Equal(CveKevStatus.Loading, item.Status);
        Assert.Equal("https://nvd.nist.gov/vuln/detail/CVE-2099-0001", item.NvdUrl);
        Assert.False(item.HasName || item.HasSummary || item.HasRequiredAction || item.HasFacts || item.HasNote);
    }

    [Fact]
    public async Task AKevEntryExplainsItsCveAndACveWithoutOneSaysSo()
    {
        var service = Substitute.For<IExploitationSignalsService>();
        service.GetKevEntriesAsync("CVE-2099-0001", Arg.Any<bool>()).Returns(Task.FromResult(new List<KevEntryDto>
        {
            new()
            {
                CveId = "cve-2099-0001", VendorProject = "Supplier A", Product = "Web Server",
                VulnerabilityName = " Supplier A Web Server overflow ", ShortDescription = "A crafted request overflows a buffer.",
                RequiredAction = "Apply the supplier's update.", Cwes = ["CWE-787", " ", "cwe-787"],
                DateAdded = new DateTime(2099, 3, 1), DueDate = new DateTime(2099, 3, 22), KnownRansomwareUse = true,
                IsListed = true
            }
        }));
        service.GetKevEntriesAsync("CVE-2099-0002", Arg.Any<bool>()).Returns(Task.FromResult(new List<KevEntryDto>()));

        var result = await CveExplanations.LoadAsync(service, ["CVE-2099-0001", "CVE-2099-0002"], Localize, Invariant);

        Assert.False(result.Failed);
        Assert.Equal(2, result.Items.Count);

        var found = result.Items[0];
        Assert.Equal(CveKevStatus.Found, found.Status);
        Assert.Equal("Supplier A Web Server overflow", found.Name);
        Assert.Equal("A crafted request overflows a buffer.", found.Summary);
        Assert.Equal("Required action: Apply the supplier's update.", found.RequiredAction);
        Assert.Equal(
        [
            "Affected product: Supplier A Web Server", "Weaknesses (CWE): CWE-787",
            "Added to the KEV catalogue on 03/01/2099; CISA due date 03/22/2099",
            "Known to be used in ransomware campaigns"
        ], found.Facts);
        Assert.False(found.HasNote);

        var missing = result.Items[1];
        Assert.Equal(CveKevStatus.NotFound, missing.Status);
        Assert.Equal("https://nvd.nist.gov/vuln/detail/CVE-2099-0002", missing.NvdUrl);
        Assert.Contains("No CISA KEV entry", missing.Note);
        Assert.False(missing.HasName || missing.HasSummary || missing.HasFacts);
    }

    [Fact]
    public async Task ADelistedEntrySaysItIsNoLongerKev()
    {
        var service = Substitute.For<IExploitationSignalsService>();
        service.GetKevEntriesAsync("CVE-2099-0001", Arg.Any<bool>()).Returns(Task.FromResult(new List<KevEntryDto>
        {
            new() { CveId = "CVE-2099-0001", DateAdded = new DateTime(2099, 3, 1), IsListed = false,
                DelistedAt = new DateTime(2099, 5, 1) }
        }));

        var result = await CveExplanations.LoadAsync(service, ["CVE-2099-0001"], Localize, Invariant);

        var item = Assert.Single(result.Items);
        Assert.Equal(CveKevStatus.Found, item.Status);
        Assert.Contains("Added to the KEV catalogue on 03/01/2099; CISA due date n/a", item.Facts);
        Assert.Contains("Catalogue status: delisted on 05/01/2099 — no longer KEV", item.Facts);
        Assert.False(item.HasRequiredAction);
    }

    [Fact]
    public async Task AFailedLookupClaimsNothingAndReportsTheError()
    {
        var service = Substitute.For<IExploitationSignalsService>();
        service.GetKevEntriesAsync(Arg.Any<string?>(), Arg.Any<bool>())
            .Returns(Task.FromException<List<KevEntryDto>>(new InvalidOperationException("server unreachable")));
        Exception? reported = null;

        var result = await CveExplanations.LoadAsync(service, ["CVE-2099-0001", "CVE-2099-0002"], Localize, Invariant,
            ex => reported = ex);

        Assert.True(result.Failed);
        Assert.Equal("server unreachable", reported?.Message);
        Assert.All(result.Items, item =>
        {
            Assert.Equal(CveKevStatus.Failed, item.Status);
            Assert.StartsWith("https://nvd.nist.gov/vuln/detail/CVE-2099-000", item.NvdUrl);
            Assert.False(item.HasName || item.HasSummary || item.HasRequiredAction || item.HasFacts || item.HasNote);
        });
    }

    [Fact]
    public async Task ManyCvesReadTheCatalogueOnceInsteadOfOneRequestEach()
    {
        var cves = Enumerable.Range(1, CveExplanations.MaxSingleLookups + 1)
            .Select(i => $"CVE-2099-{i:0000}").ToList();
        var service = Substitute.For<IExploitationSignalsService>();
        service.GetKevEntriesAsync(null, Arg.Any<bool>()).Returns(Task.FromResult(new List<KevEntryDto>
        {
            new() { CveId = "CVE-2099-0002", IsListed = true },
            new() { CveId = "CVE-2098-0001", IsListed = true }
        }));

        var kev = await CveExplanations.LookUpAsync(service, cves);

        Assert.Equal(["CVE-2099-0002"], kev.Keys.ToArray());
        await service.Received(1).GetKevEntriesAsync(null, Arg.Any<bool>());
        await service.DidNotReceive().GetKevEntriesAsync(Arg.Is<string?>(c => c != null), Arg.Any<bool>());
    }

    [Fact]
    public async Task ASlowServerDoesNotBlockTheCallingThread()
    {
        using var release = new ManualResetEventSlim(false);
        var service = Substitute.For<IExploitationSignalsService>();
        service.GetKevEntriesAsync(Arg.Any<string?>(), Arg.Any<bool>()).Returns(_ =>
        {
            // A client that blocks before its first await: the lookup must not run it on the caller's thread.
            release.Wait(TimeSpan.FromSeconds(30));
            return Task.FromResult(new List<KevEntryDto>());
        });

        var pending = CveExplanations.LoadAsync(service, ["CVE-2099-0001"], Localize, Invariant);

        Assert.False(pending.IsCompleted);
        release.Set();
        var result = await pending;
        Assert.Equal(CveKevStatus.NotFound, Assert.Single(result.Items).Status);
    }

    [Fact]
    public async Task NoCvesMeansNoLookup()
    {
        var service = Substitute.For<IExploitationSignalsService>();

        var result = await CveExplanations.LoadAsync(service, [], Localize, Invariant);

        Assert.Empty(result.Items);
        Assert.False(result.Failed);
        await service.DidNotReceiveWithAnyArgs().GetKevEntriesAsync(default, default);
    }

    // ---- resources ----------------------------------------------------------------------------------------------

    [Fact]
    public void EveryComputedKeyIsDeclaredInAllThreeResourceFiles()
    {
        Assert.Empty(HostsTestFiles.MissingFromAnyResource(FindingDetailsPresentation.Keys));
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void EveryFormatKeyTakesTheArgumentsTheBuilderPasses(string file)
    {
        var values = Values(file);
        (string Key, int Arguments)[] formats =
        [
            (CveExplanations.ProductKey, 1), (CveExplanations.CwesKey, 1), (CveExplanations.DatesKey, 2),
            (CveExplanations.StateKey, 1), (CveExplanations.RequiredActionKey, 1), ("KevStateDelisted", 1),
            ("KevStateDelistingHeld", 1)
        ];

        foreach (var (key, arguments) in formats)
        {
            var args = Enumerable.Range(0, arguments).Select(i => (object)$"<{i}>").ToArray();
            var text = string.Format(Invariant, values[key], args);
            Assert.All(args, a => Assert.Contains((string)a, text));
        }
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private static readonly Lazy<Dictionary<string, string>> Neutral = new(() => Values("Localization.resx"));

    /// <summary>The neutral resource's own text, so the assertions read what an English user sees.</summary>
    private static string Localize(string key) => Neutral.Value.TryGetValue(key, out var value) ? value : key;

    private static Dictionary<string, string> Values(string file) =>
        XDocument.Load(Path.Combine(HostsTestFiles.GuiClientRoot(), "Resources", file)).Root!
            .Elements("data")
            .Where(d => d.Attribute("name") != null)
            .GroupBy(d => d.Attribute("name")!.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Element("value")?.Value ?? string.Empty, StringComparer.Ordinal);
}
