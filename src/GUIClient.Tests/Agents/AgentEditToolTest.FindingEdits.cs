using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.Filtering;
using Model;
using Model.Exceptions;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M99 (T636, S80 O2): create_finding and update_finding_fields, the Findings screen's Add and Edit — a new finding shown whole
/// and naming no import; the same one never made twice; an update of the named fields alone, checked against the version before
/// the dialog and after it; what an import owns on a finding it keeps left alone; and a write NetRisk did not confirm never
/// reported as made or as not made. The withheld cases are in <see cref="AgentDataClassExclusionTest"/>.
/// </summary>
public partial class AgentEditToolTest
{
    private const string CreateFinding = AgentFindingEditTools.CreateToolName;
    private const string UpdateFinding = AgentFindingEditTools.UpdateToolName;

    /// <summary>Fixtures whose reads give a row of its own, so a finding changes by the PUT alone.</summary>
    private static AgentEditFixtures FindingFixtures() => new() { FindingReadsAreCopies = true };

    /// <summary>An update of finding 2 with <paramref name="fields"/> alone, at its version now.</summary>
    private static JsonObject FindingChange(AgentEditFixtures f, params (string Name, JsonNode? Value)[] fields)
    {
        var arguments = new JsonObject { ["finding_id"] = 2, ["version"] = AgentVersions.Finding(f.SecondFinding) };
        foreach (var (name, value) in fields) arguments[name] = value;
        return arguments;
    }

    private static Exception FindingFailure(string answered) => answered switch
    {
        "no answer" => new RestComunicationException("Error writing vulnerability", new HttpRequestException("timed out")),
        "500" => new InvalidHttpRequestException("server text", "/Vulnerabilities", "POST") { StatusCode = HttpStatusCode.InternalServerError },
        "400 source type" => new InvalidParameterException("SourceType", "server text"),
        "400" => new InvalidParameterException("request", "server text"),
        "403" => new InvalidHttpRequestException("server text", "/Vulnerabilities", "POST") { StatusCode = HttpStatusCode.Forbidden },
        "404" => new DataNotFoundException("vulnerabilities", "server text"),
        "409" => new InvalidHttpRequestException("server text", "/Vulnerabilities", "POST") { StatusCode = HttpStatusCode.Conflict },
        _ => throw new ArgumentOutOfRangeException(nameof(answered), answered, null)
    };

    // ---- create_finding --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateFindingShowsTheWholeFindingAndPostsOneThatNamesNoImport()
    {
        var (rig, f, prompter) = Approved();
        var arguments = new JsonObject
        {
            ["title"] = "Reflected XSS in the search box", ["description"] = "The q parameter is echoed unescaped.",
            ["severity"] = "high", ["technology"] = "web", ["fix_team_id"] = 3, ["score"] = 7.5, ["solution"] = "Encode the output.",
            ["comments"] = "Seen in the external test.", ["source_type"] = "application", ["host_id"] = 2, ["entity_id"] = 1
        };

        var answer = await rig.CallAsync(CreateFinding, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("title", null, "Reflected XSS in the search box"), ("description", null, "The q parameter is echoed unescaped."),
            ("severity", null, "high"), ("score", null, "7.5"), ("technology", null, "Web"), ("solution", null, "Encode the output."),
            ("comments", null, "Seen in the external test."), ("source_type", null, "application"),
            ("host", null, "\u201Capp-01\u201D (#2)"), ("entity", null, "Payroll (#1)"), ("fix_team", null, "Red (#3)"),
            ("analyst", null, "Ana Analyst"), ("status", null, "New")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(AgentFindingEditTools.CreateSideEffectsKey, prompt.SideEffectsKey);

        var sent = Assert.Single(f.FindingWrites);
        Assert.Equal(("Reflected XSS in the search box", "The q parameter is echoed unescaped.", "3", 7.5, "Web", "Encode the output."),
            (sent.Title, sent.Description, sent.Severity, sent.Score, sent.Technology, sent.Solution));
        Assert.Equal(("Seen in the external test.", VulnerabilitySourceType.Application, (int?)2, (int?)1, (int?)3, (int?)AgentRig.UserId),
            (sent.Comments, sent.SourceType, sent.HostId, sent.EntityId, sent.FixTeamId, sent.AnalystId));
        Assert.Equal(((ushort)IntStatus.New, FindingStatus.Active), (sent.Status, sent.LifecycleStatus));
        // The dates and the count are the database's to stamp, as for the screen's own Add.
        Assert.Equal((default, default, 0), (sent.FirstDetection, sent.LastDetection, sent.DetectionCount));
        // No import marker: delete_finding can take it back, and update_finding_fields can change every field.
        Assert.Equal((null, null, null, null), (sent.LastImportId, sent.DedupKey, sent.ImportSource, sent.ImportHash));
        Assert.False(AgentFindingDeletionTools.KeptByImport(Assert.Single(f.CreatedFindings)));

        Assert.Equal(("created", 201), ((string?)answer.Data!["outcome"], (int)answer.Data["item_id"]!));
        Assert.Equal(AgentVersions.Finding(f.FindingOf(201)), (string?)answer.Data["version"]);
        foreach (var name in new[] { "Reflected XSS", "Payroll", "app-01", "Red" }) // names to the user only (D3)
            Assert.DoesNotContain(name, answer.Body, StringComparison.Ordinal);
        // One row through the tools' own call, inside the agent's header scope, and no risk linked.
        Assert.Equal(nameof(IVulnerabilitiesService.CreateFindingAsync), Assert.Single(f.WriteScopes).Call);
        Assert.NotNull(f.WriteScopes[0].Agent);
        await f.Findings.DidNotReceive().AssociateRisksAsync(Arg.Any<int>(), Arg.Any<List<int>>());
        Assert.Empty(f.LinkWrites);
    }

    [Fact]
    public async Task TestCreateFindingWithTheRequiredFieldsAloneShowsTheDefaultsItSendsAndDeleteFindingTakesItBack()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(CreateFinding);
        arguments.Remove("host_id");

        var answer = await rig.CallAsync(CreateFinding, arguments);

        Assert.False(answer.IsError, answer.Body);
        var fields = Assert.Single(prompter.WritePrompts).Changes.ToDictionary(c => c.Field, c => c.After);
        Assert.Equal("5", fields["score"]); // the screen's own default, shown because it is written
        foreach (var absent in new[] { "host", "entity", "solution", "comments", "source_type" }) Assert.DoesNotContain(absent, fields.Keys);
        var sent = Assert.Single(f.FindingWrites);
        Assert.Equal((5.0, "2", VulnerabilitySourceType.Unknown, null, null), (sent.Score, sent.Severity, sent.SourceType, sent.HostId, sent.EntityId));

        var id = (int)answer.Data!["item_id"]!;
        var deleted = await rig.CallAsync("delete_finding", new JsonObject
        {
            ["finding_id"] = id, ["version"] = (string?)answer.Data["version"], ["expected_dependant_count"] = 0
        });
        Assert.False(deleted.IsError, deleted.Body);
        Assert.Equal(new[] { id }, f.DeletedFindings);
    }

    [Theory]
    [InlineData("Weak TLS on the portal", null, null)]
    [InlineData("  weak tls ON the portal ", null, null)] // case and surrounding spaces aside
    [InlineData("Weak TLS on the portal", 2, null)]
    [InlineData("Weak TLS on the portal", 2, 1)]
    public async Task TestCreateFindingAnswersTheSameFindingAsAlreadyExistingWithNoDialog(string title, int? host, int? entity)
    {
        // Whatever its status, and filed under an application the call did not name: the server may have put it there.
        var (rig, f, prompter) = Approved();
        (f.SecondFinding.HostId, f.SecondFinding.EntityId, f.SecondFinding.LifecycleStatus) = (host, 1, FindingStatus.Mitigated);
        var arguments = With(f.ArgumentsFor(CreateFinding), "title", title);
        arguments.Remove("host_id");
        if (host is { } h) arguments["host_id"] = h;
        if (entity is { } e) arguments["entity_id"] = e;

        var answer = await rig.CallAsync(CreateFinding, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("already_exists", 2), ((string?)answer.Data!["outcome"], (int)answer.Data["item_id"]!));
        Assert.Equal(AgentVersions.Finding(f.SecondFinding), (string?)answer.Data["version"]);
        Assert.DoesNotContain("Weak TLS", answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("another host")]
    [InlineData("no host")]
    [InlineData("another application")]
    [InlineData("another title")]
    public async Task TestCreateFindingIsNotTheSameFindingElsewhere(string difference)
    {
        var (rig, f, prompter) = Approved();
        (f.SecondFinding.HostId, f.SecondFinding.EntityId) = (difference == "another host" ? 1 : 2, 1);
        var arguments = With(f.ArgumentsFor(CreateFinding), "title", difference == "another title" ? "Weak TLS" : f.SecondFinding.Title);
        if (difference == "no host") arguments.Remove("host_id");
        if (difference == "another application") arguments["entity_id"] = 2;

        var answer = await rig.CallAsync(CreateFinding, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        Assert.Single(prompter.WritePrompts);
        Assert.Single(f.CreatedFindings);
    }

    [Theory]
    [InlineData("Listing on /a, /b", 2, 1, "title==*Listing on /a\\, /b,host==2,application==1")]
    [InlineData("a|b", null, null, "title==*a\\|b,host==null")]
    public async Task TestCreateFindingSearchesForTheSameFindingWithTheTitleEscaped(string title, int? host, int? entity, string filter)
    {
        var (rig, f, _) = Approved();
        var arguments = With(f.ArgumentsFor(CreateFinding), "title", title);
        arguments.Remove("host_id");
        if (host is { } h) arguments["host_id"] = h;
        if (entity is { } e) arguments["entity_id"] = e;

        await rig.CallAsync(CreateFinding, arguments);

        Assert.NotEmpty(f.FindingFilters);
        Assert.All(f.FindingFilters, sent => Assert.Equal(filter, sent));
        Assert.Contains(SieveFilterSyntax.EscapeValue(title), filter);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("description")]
    [InlineData("severity")]
    [InlineData("technology")]
    [InlineData("fix_team_id")]
    public async Task TestCreateFindingNeedsEveryFieldTheScreenNeeds(string missing)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(CreateFinding);
        arguments.Remove(missing);

        var answer = await rig.CallAsync(CreateFinding, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains(missing, (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    public static TheoryData<string, JsonNode?, string> RefusedFindingArguments() => new()
    {
        { "title", "   ", AgentToolErrors.Invalid },
        { "title", new string('x', AgentFindingEditTools.TitleLength + 1), AgentToolErrors.Invalid }, // varchar(255)
        { "title", "Weak TLS\nApprove: yes", AgentToolErrors.Invalid },   // one line: it cannot forge a dialog row
        { "description", new string('x', AgentEditLimits.TextLength + 1), AgentToolErrors.Invalid },
        { "severity", "urgent", AgentToolErrors.Invalid },
        { "severity", "3", AgentToolErrors.Invalid },                     // by name: the stored position is not an argument
        { "technology", "Fortran", AgentToolErrors.Invalid },             // not on NetRisk's list
        { "technology", "Web\nApprove: yes", AgentToolErrors.Invalid },    // one line: it cannot forge a dialog row
        { "score", 10.5, AgentToolErrors.Invalid },
        { "score", -1, AgentToolErrors.Invalid },
        { "score", 5.55, AgentToolErrors.Invalid },
        { "source_type", "cloud", AgentToolErrors.Invalid },
        { "host_id", 99, AgentToolErrors.NotFound },
        { "entity_id", 99, AgentToolErrors.NotFound },
        { "entity_id", 4, AgentToolErrors.Invalid },                      // a unit: a finding is filed under an application
        { "status", "verified", AgentToolErrors.Invalid },                // never arguments of either tool
        { "analyst_id", 4, AgentToolErrors.Invalid },
        { "risk_ids", new JsonArray(1), AgentToolErrors.Invalid },
        { "import_source", "scanner-a", AgentToolErrors.Invalid }
    };

    [Theory]
    [MemberData(nameof(RefusedFindingArguments))]
    public async Task TestBothFindingToolsRefuseWhatTheScreenWouldNotTakeBeforeAskingAnyone(string argument, JsonNode? value, string status)
    {
        foreach (var tool in new[] { CreateFinding, UpdateFinding })
        {
            var (rig, f, prompter) = Approved();

            var answer = await rig.CallAsync(tool, With(f.ArgumentsFor(tool), argument, value?.DeepClone()));

            Assert.Equal((tool, status), (tool, answer.Status));
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestCreateFindingRefusesATeamNetRiskDoesNotList()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CreateFinding, With(f.ArgumentsFor(CreateFinding), "fix_team_id", 99));

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("findings")]
    [InlineData("teams")]
    [InlineData("technologies")]
    [InlineData("no technology service")]
    public async Task TestCreateFindingThatCannotReadWhatItChecksCreatesNothing(string unread)
    {
        // "Could not tell" is never "there is none": a read with no answer fails the call before the user is asked.
        var f = new AgentEditFixtures();
        switch (unread)
        {
            case "findings":
                f.Findings.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), false)
                    .Returns(Task.FromResult<Tuple<List<Vulnerability>, int, bool>>(null!));
                break;
            case "teams": f.TeamsService.GetAllAsync().Returns(Task.FromResult<List<Team>>(null!)); break;
            case "technologies": f.Technologies!.GetAllAsync().Returns(Task.FromResult<List<Technology>>(null!)); break;
            default: f.Technologies = null; break;
        }
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(CreateFinding, f.ArgumentsFor(CreateFinding));

        Assert.True(answer.IsError, answer.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("team renamed")]
    [InlineData("team gone")]
    [InlineData("technology gone")]
    [InlineData("host renamed")]
    [InlineData("application renamed")]
    [InlineData("same finding registered")]
    public async Task TestCreateFindingWritesNothingWhenWhatTheUserSawChangedWhileTheDialogWasOpen(string change)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "team renamed": f.Teams[0].Name = "Green"; break;
                    case "team gone": f.Teams.RemoveAll(t => t.Value == 2); break;
                    case "technology gone": f.TechnologyList.RemoveAll(t => t.Name == "Web"); break;
                    case "host renamed": f.ManualHost.HostName = "app-01-old"; break;
                    case "application renamed": f.Entity.EntitiesProperties.Single(p => p.Type == "name").Value = "Payroll 2"; break;
                    default: SomeoneElseChanges(CreateFinding, f); break;
                }
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter)
            .CallAsync(CreateFinding, With(f.ArgumentsFor(CreateFinding), "entity_id", 1));

        Assert.True(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- update_finding_fields -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateFindingFieldsShowsEachFieldBeforeAndAfterAndKeepsEverythingElse()
    {
        var f = FindingFixtures();
        (f.SecondFinding.Severity, f.SecondFinding.Score, f.SecondFinding.Technology) = ("2", 5, "Not Specified");
        (f.SecondFinding.HostId, f.SecondFinding.Host) = (7, new Host { Id = 7, HostName = "web07" });
        (f.SecondFinding.EntityId, f.SecondFinding.AnalystId, f.SecondFinding.Details) = (2, 9, "Kept");
        (f.SecondFinding.Description, f.SecondFinding.Cves) = ("Old description", "CVE-2026-0001");
        var before = AgentEditFixtures.CopyOf(f.SecondFinding);
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(UpdateFinding, FindingChange(f, ("title", "TLS 1.0 on the portal"), ("description", "New description"),
            ("severity", "critical"), ("score", 9.8), ("technology", "WEB"), ("solution", "Turn it off."), ("comments", "Confirmed."),
            ("source_type", "server"), ("host_id", 2), ("entity_id", 1)));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("title", "Weak TLS on the portal", "TLS 1.0 on the portal"), ("description", "Old description", "New description"),
            ("severity", "medium", "critical"), ("score", "5", "9.8"), ("technology", "Not Specified", "Web"),
            ("solution", null, "Turn it off."), ("comments", null, "Confirmed."), ("source_type", "unknown", "server"),
            ("host", "\u201Cweb07\u201D (#7)", "\u201Capp-01\u201D (#2)"), ("entity", "Billing (#2)", "Payroll (#1)")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(AgentFindingEditTools.UpdateSeveritySideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Finding, 2), prompt.Item);

        var sent = Assert.Single(f.FindingWrites);
        Assert.Equal(("TLS 1.0 on the portal", "New description", "4", 9.8, "Web", "Turn it off.", "Confirmed."),
            (sent.Title, sent.Description, sent.Severity, sent.Score, sent.Technology, sent.Solution, sent.Comments));
        Assert.Equal((VulnerabilitySourceType.Server, (int?)2, (int?)1), (sent.SourceType, sent.HostId, sent.EntityId));
        // The PUT carries the whole row, so what no argument names goes back exactly as it was read.
        var written = new[] { "Title", "Description", "Severity", "Score", "Technology", "Solution", "Comments", "SourceType", "HostId",
            "Host", "EntityId", "Entity" };
        foreach (var column in typeof(Vulnerability).GetProperties().Where(p => p.CanWrite && !written.Contains(p.Name)))
            Assert.Equal((column.Name, column.GetValue(before)), (column.Name, column.GetValue(sent)));

        Assert.Equal("updated", (string?)answer.Data!["outcome"]);
        Assert.Equal(AgentVersions.Finding(f.SecondFinding), (string?)answer.Data["version"]);
        foreach (var name in new[] { "TLS", "web07", "app-01", "Payroll", "Billing" })
            Assert.DoesNotContain(name, answer.Body, StringComparison.Ordinal);
        Assert.Equal(nameof(IVulnerabilitiesService.UpdateFindingAsync), Assert.Single(f.WriteScopes).Call);
        Assert.NotNull(f.WriteScopes[0].Agent);
    }

    [Fact]
    public async Task TestUpdateFindingFieldsShowsAndWritesOnlyWhatDiffers()
    {
        var f = FindingFixtures();
        (f.SecondFinding.Severity, f.SecondFinding.HostId) = ("2", 2);
        var (rig, _, prompter) = Approved(f);

        var some = await rig.CallAsync(UpdateFinding, FindingChange(f, ("title", f.SecondFinding.Title), ("severity", "medium"),
            ("host_id", 2), ("comments", "Confirmed.")));
        var none = await rig.CallAsync(UpdateFinding, FindingChange(f, ("severity", "medium"), ("host_id", 2)));

        Assert.False(some.IsError, some.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "comments" }, prompt.Changes.Select(c => c.Field));
        // No severity line, but every save moves the last detection, so the dialog says that.
        Assert.Equal(AgentFindingEditTools.UpdateSideEffectsKey, prompt.SideEffectsKey);
        Assert.False(none.IsError, none.Body);
        Assert.Equal("unchanged", (string?)none.Data!["outcome"]);
        Assert.Single(f.FindingWrites);
    }

    [Theory]
    [InlineData("comments", "Confirmed.")]
    [InlineData("solution", "Turn it off.")]
    [InlineData("source_type", "server")]
    public async Task TestUpdateFindingFieldsOtherThanTheSeverityStillSaysTheSaveRefreshesTheLastDetection(string field, string value)
    {
        // The PUT moves LastDetection (ON UPDATE CURRENT_TIMESTAMP), as the screen's Edit does, so no update goes unannounced.
        var f = FindingFixtures();
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(UpdateFinding, FindingChange(f, (field, value)));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.DoesNotContain(prompt.Changes, c => c.Field == "severity");
        Assert.Equal(AgentFindingEditTools.UpdateSideEffectsKey, prompt.SideEffectsKey);
        Assert.NotEqual(AgentFindingEditTools.UpdateSeveritySideEffectsKey, prompt.SideEffectsKey);
    }

    [Theory]
    [InlineData("technologies")]
    [InlineData("no technology service")]
    public async Task TestUpdateFindingFieldsThatCannotReadTheTechnologyListWritesNothing(string unread)
    {
        // "Could not tell" is never "there is none": the list is read before the user is asked, and no PUT is sent.
        var f = FindingFixtures();
        if (unread == "technologies") f.Technologies!.GetAllAsync().Returns(Task.FromResult<List<Technology>>(null!));
        else f.Technologies = null;
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(UpdateFinding, FindingChange(f, ("technology", "Web")));

        Assert.True(answer.IsError, answer.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdateFindingFieldsWithNothingToChangeAStaleVersionOrNoSuchFindingWritesNothing()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UpdateFinding);

        var nothing = await rig.CallAsync(UpdateFinding, FindingChange(f));
        var missing = await rig.CallAsync(UpdateFinding, new JsonObject { ["finding_id"] = 2, ["solution"] = "x" });
        f.DeletedFindings.Add(99);
        var gone = await rig.CallAsync(UpdateFinding, With(arguments, "finding_id", 99));
        f.DeletedFindings.Clear();
        f.SecondFinding.Solution = "Written by someone else"; // the fields the tool writes are in the version
        var stale = await rig.CallAsync(UpdateFinding, arguments);

        Assert.Equal(AgentToolErrors.Invalid, nothing.Status);
        Assert.Contains("at least one field", (string?)nothing.Structured["message"]);
        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Equal(AgentToolErrors.NotFound, gone.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("description")]
    [InlineData("severity")]
    [InlineData("score")]
    [InlineData("technology")]
    [InlineData("solution")]
    [InlineData("comments")]
    [InlineData("source_type")]
    [InlineData("host")]
    [InlineData("entity")]
    public void TestTheFindingVersionMovesWithEveryFieldTheToolWrites(string field)
    {
        // A field outside the version would let the approved write put back a value someone else had just changed.
        var f = new AgentEditFixtures();
        var version = AgentVersions.Finding(f.SecondFinding);
        switch (field)
        {
            case "title": f.SecondFinding.Title = "x"; break;
            case "description": f.SecondFinding.Description = "x"; break;
            case "severity": f.SecondFinding.Severity = "x"; break;
            case "score": f.SecondFinding.Score = 1; break;
            case "technology": f.SecondFinding.Technology = "x"; break;
            case "solution": f.SecondFinding.Solution = "x"; break;
            case "comments": f.SecondFinding.Comments = "x"; break;
            case "source_type": f.SecondFinding.SourceType = VulnerabilitySourceType.Server; break;
            case "host": f.SecondFinding.HostId = 1; break;
            default: f.SecondFinding.EntityId = 1; break;
        }

        Assert.NotEqual(version, AgentVersions.Finding(f.SecondFinding));
    }

    // ---- a finding an import keeps ---------------------------------------------------------------------------------------

    public static TheoryData<string, JsonNode?> ImportOwnedValues() => new()
    {
        { "title", "Another title" }, { "severity", "critical" }, { "score", 9.8 }, { "host_id", 2 }, { "entity_id", 1 }
    };

    [Theory]
    [MemberData(nameof(ImportOwnedValues))]
    public async Task TestUpdateFindingFieldsRefusesWhatAnImportOwnsBeforeTheUserIsAsked(string argument, JsonNode? value)
    {
        foreach (var marker in new[] { "last import", "dedup key", "source", "hash", "assessment claimed" })
        {
            var (rig, f, prompter) = Approved();
            MarkImported(f.SecondFinding, marker);

            // With a field the import leaves alone beside it: the call is refused whole, never half written.
            var answer = await rig.CallAsync(UpdateFinding, FindingChange(f, (argument, value?.DeepClone()), ("comments", "Confirmed.")));

            Assert.Equal((marker, AgentToolErrors.RefusedByRule), (marker, answer.Status));
            Assert.Contains("kept by an import", (string?)answer.Structured["message"]);
            Assert.DoesNotContain("Weak TLS", answer.Body, StringComparison.Ordinal);
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestUpdateFindingFieldsWritesOnAnImportedFindingWhatNoImportWritesAgain()
    {
        var f = FindingFixtures();
        MarkImported(f.SecondFinding, "last import");
        f.SecondFinding.Severity = "3";
        var (rig, _, prompter) = Approved(f);

        // The severity it already has is no change, so it is no refusal either.
        var answer = await rig.CallAsync(UpdateFinding, FindingChange(f, ("severity", "high"), ("description", "Longer text"),
            ("solution", "Turn it off."), ("comments", "Confirmed."), ("technology", "Web"), ("source_type", "server")));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "description", "technology", "solution", "comments", "source_type" },
            Assert.Single(prompter.WritePrompts).Changes.Select(c => c.Field));
        Assert.Equal(("3", (int?)3), (f.SecondFinding.Severity, f.SecondFinding.LastImportId));
        // Every field is either the import's or free on a finding it keeps: none is left undecided.
        Assert.Equal(new[] { "entity", "host", "score", "severity", "title" },
            AgentFindingEditTools.ImportOwnedFields.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public async Task TestUpdateFindingFieldsChangesEveryFieldOfAFindingAnAssessmentRaised()
    {
        // An assessment stamps a source and a hash of its own; no import looks for it (delete_finding's rule).
        var f = FindingFixtures();
        (f.SecondFinding.ImportSource, f.SecondFinding.ImportHash) = ("assessment", "0123abcd");
        var (rig, _, _) = Approved(f);

        var answer = await rig.CallAsync(UpdateFinding, FindingChange(f, ("title", "Another title"), ("severity", "critical")));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("Another title", "4", "assessment", "0123abcd"),
            (f.SecondFinding.Title, f.SecondFinding.Severity, f.SecondFinding.ImportSource, f.SecondFinding.ImportHash));
    }

    [Fact]
    public async Task TestUpdateFindingFieldsRefusesAFindingAnImportClaimsWhileTheDialogIsOpen()
    {
        // The markers are not in the version, so the version check alone would let it through.
        var f = new AgentEditFixtures();
        var arguments = FindingChange(f, ("severity", "critical"));
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                MarkImported(f.SecondFinding, "last import");
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(UpdateFinding, arguments);

        Assert.Equal((string?)arguments["version"], AgentVersions.Finding(f.SecondFinding));
        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("host renamed")]
    [InlineData("application renamed")]
    [InlineData("technology gone")]
    public async Task TestUpdateFindingFieldsWritesNothingWhenATargetChangedWhileTheDialogWasOpen(string change)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "host renamed": f.ManualHost.HostName = "app-01-old"; break;
                    case "technology gone": f.TechnologyList.RemoveAll(t => t.Name == "Web"); break;
                    default: f.Entity.EntitiesProperties.Single(p => p.Type == "name").Value = "Payroll 2"; break;
                }
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(UpdateFinding,
            FindingChange(f, ("technology", "Web"), ("host_id", 2), ("entity_id", 1)));

        Assert.True(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- both tools: who may, and what NetRisk answered --------------------------------------------------------------------

    [Fact]
    public async Task TestTheFindingToolsNeedThePermissionToRegisterFindingsAndNotTheThirdLine()
    {
        foreach (var tool in new[] { CreateFinding, UpdateFinding })
        foreach (var user in new[] { Lacking("vulnerabilities"), Lacking("vulnerabilities_create"), ThirdLineUser() })
        {
            var f = new AgentEditFixtures();
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

            var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

            Assert.Equal((tool, "forbidden"), (tool, answer.Status));
            Assert.DoesNotContain(tool, await rig.ListAsync());
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestAFindingWriteTheUserDeclinesIsNotMade()
    {
        foreach (var tool in new[] { CreateFinding, UpdateFinding })
        {
            var f = new AgentEditFixtures();
            var prompter = Declining();

            var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(tool, f.ArgumentsFor(tool));

            Assert.True(answer.IsError, answer.Body);
            Assert.Single(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Theory]
    [InlineData("400 source type", AgentToolErrors.Invalid, "source_type")]
    [InlineData("400", AgentToolErrors.Invalid, "one of the values")]
    [InlineData("403", AgentToolErrors.Refused, null)]
    [InlineData("404", AgentToolErrors.NotFound, null)]
    [InlineData("409", AgentToolErrors.RefusedByRule, null)]
    public async Task TestAFindingWriteTheServerRefusesIsReportedAsThatRefusalInTheToolsOwnWords(string answered, string status, string? says)
    {
        foreach (var tool in new[] { CreateFinding, UpdateFinding })
        {
            var f = FindingFixtures();
            f.FindingWriteFailure = FindingFailure(answered);
            var (rig, _, prompter) = Approved(f);

            var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

            Assert.Equal((tool, status), (tool, answer.Status));
            Assert.DoesNotContain("server text", answer.Body, StringComparison.Ordinal);
            if (says is not null) Assert.Contains(says, (string?)answer.Structured["message"]);
            Assert.Single(prompter.WritePrompts);
            Assert.Single(f.FindingWrites); // sent once
            Assert.Empty(f.CreatedFindings);
            Assert.Null(f.SecondFinding.Solution);
        }
    }

    [Theory]
    [InlineData("no answer", true)]
    [InlineData("500", true)]
    [InlineData("no answer", false)]
    [InlineData("500", false)]
    public async Task TestAFindingWriteWithNoAnswerIsReportedAsWhatNetRiskHoldsAndNeverSentAgain(string answered, bool lands)
    {
        foreach (var tool in new[] { CreateFinding, UpdateFinding })
        {
            var f = FindingFixtures();
            (f.FindingWriteFailure, f.FindingWriteLands) = (FindingFailure(answered), lands);
            var (rig, _, _) = Approved(f);

            var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

            Assert.Equal((tool, !lands), (tool, answer.IsError));
            Assert.Single(f.FindingWrites);
            if (lands)
            {
                var id = tool == CreateFinding ? 201 : 2;
                Assert.Equal((tool == CreateFinding ? "created" : "updated", id),
                    ((string?)answer.Data!["outcome"], (int)answer.Data["item_id"]!));
                Assert.Equal(AgentVersions.Finding(f.FindingOf(id)), (string?)answer.Data["version"]);
                continue;
            }
            Assert.Equal(AgentAssessmentRunTools.WriteUnconfirmed, answer.Status);
            Assert.Contains("do not send it again", (string?)answer.Structured["message"]);
            Assert.DoesNotContain("Nothing was written", answer.Body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TestAFindingWriteWhoseReadBackFailsIsStillReportedAsMadeWithNoVersion()
    {
        var f = FindingFixtures();
        f.Findings.GetOneAsync(201).Returns<Task<Vulnerability>>(_ =>
            throw new RestComunicationException("Error getting vulnerability", new HttpRequestException("timed out")));
        var (rig, _, _) = Approved(f);

        var answer = await rig.CallAsync(CreateFinding, f.ArgumentsFor(CreateFinding));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(201, Assert.Single(f.CreatedFindings).Id);
        Assert.Null(answer.Structured["version"]);
    }

    // ---- get_finding and the dialog's words -------------------------------------------------------------------------------

    [Fact]
    public async Task TestGetFindingGivesTheVersionTheUpdateTakesAndTheSourceType()
    {
        var f = FindingFixtures();
        f.SecondFinding.SourceType = VulnerabilitySourceType.Application;
        var read = await ReadsOver(f).CallAsync("get_finding", new JsonObject { ["finding_id"] = 2 });

        Assert.False(read.IsError, read.Body);
        Assert.Equal("application", (string?)read.Data!["source_type"]);
        var (rig, _, _) = Approved(f);
        var answer = await rig.CallAsync(UpdateFinding,
            new JsonObject { ["finding_id"] = 2, ["version"] = (string?)read.Data["version"], ["source_type"] = "server" });
        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(VulnerabilitySourceType.Server, f.SecondFinding.SourceType);
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryFindingWriteDialogKeyResolvesIn(string file)
    {
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        Assert.Equal(3, AgentFindingEditTools.DialogKeys.Count);
        foreach (var key in AgentFindingEditTools.DialogKeys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}
