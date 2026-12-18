using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DTO;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M91 (T597–T600, S78, docs/features/agent-host-lifecycle-tools.md): a host's whole life — create_host, update_host and
/// delete_host — with the Hosts screen's checks first, the same host answered or named instead of a duplicate, a host an
/// import keeps left with the user, what the dialog showed checked again after the approval, and every refusal writing
/// nothing. Ids go to the agent; names to the user only.
/// </summary>
public partial class AgentEditToolTest
{
    private const string CreateHost = AgentHostTools.CreateToolName;
    private const string UpdateHost = AgentHostTools.UpdateToolName;
    private const string DeleteHost = AgentHostTools.DeleteToolName;

    public static TheoryData<string> HostTools() => new() { CreateHost, UpdateHost, DeleteHost };

    private static ScriptedPrompter Declining() => new() { OnWrite = (_, _) => Task.FromResult(false) };

    // ---- create_host (T597) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateHostRegistersAManualHostAfterTheUserApprovesItAndAnswersItsIdOnly()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CreateHost, f.ArgumentsFor(CreateHost));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(AgentHostTools.CreateSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("host_name", null, "app-02"), ("ip", null, "203.0.113.20"), ("fqdn", null, "app-02.example.com"),
            ("status", null, "active"), ("team", null, "Blue (#2)"), ("entity", null, "Payroll (#1)")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        var sent = Assert.Single(f.HostCreations);
        Assert.Equal(("app-02", "203.0.113.20", "app-02.example.com", (short)42, (int?)2, (int?)1, "manual"),
            (sent.HostName, sent.Ip, sent.Fqdn, sent.Status, sent.TeamId, sent.EntityId, sent.Source));
        // Nothing the screen leaves to the user or the imports is set.
        Assert.Null(sent.Criticality);
        Assert.Null(sent.Environment);
        Assert.Null(sent.Owner);
        Assert.Null(sent.InternetFacing);
        Assert.Null(sent.MacAddress);
        Assert.Null(sent.Properties);
        Assert.Null(sent.ExternalId);
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        Assert.Equal(61, (int)answer.Data["item_id"]!);
        Assert.Equal(AgentVersions.Host(f.HostMap.Single(h => h.Id == 61)), (string?)answer.Data["version"]);
        Assert.DoesNotContain("app-02", answer.Body, StringComparison.Ordinal); // no value echoed
        Assert.DoesNotContain("Payroll", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestCreateHostAnswersTheSameHostAsAlreadyExistingWithNoDialog()
    {
        var (rig, f, prompter) = Approved();
        // The manual host's name (another case), address and FQDN: the same host.
        var arguments = new JsonObject { ["host_name"] = "APP-01", ["ip"] = "203.0.113.10", ["fqdn"] = "App-01.Example.com" };

        var answer = await rig.CallAsync(CreateHost, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("already_exists", (string?)answer.Data!["outcome"]);
        Assert.Equal(2, (int)answer.Data["item_id"]!);
        Assert.Equal(AgentVersions.Host(f.ManualHost), (string?)answer.Data["version"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("app-03", "203.0.113.10", null, "ip")]                           // another name, the manual host's address
    [InlineData("App-01", "203.0.113.99", null, "host_name")]                    // its name, another address
    [InlineData("app-03", "203.0.113.99", "APP-01.example.com", "fqdn")]        // its FQDN only
    [InlineData("app-01", "203.0.113.10", "app-01.example.org", "host_name, ip")] // same name and address, another FQDN
    public async Task TestCreateHostRefusesAHostSharingOnlyPartOfAnotherHostsIdentityAndNamesThatHost(string name, string ip,
        string? fqdn, string shared)
    {
        var (rig, f, prompter) = Approved();
        var arguments = new JsonObject { ["host_name"] = name, ["ip"] = ip };
        if (fqdn is not null) arguments["fqdn"] = fqdn;

        var answer = await rig.CallAsync(CreateHost, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        var message = (string?)answer.Structured["message"];
        Assert.Contains("Host #2 already has the same " + shared + ".", message);
        Assert.Contains("Nothing was written", message);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    public static TheoryData<string, JsonNode?, string> RefusedHostArguments() => new()
    {
        { "ip", "2001:db8::10", AgentToolErrors.Invalid },          // IPv6: the screen accepts IPv4 only
        { "ip", "203.0.113.300", AgentToolErrors.Invalid },
        { "ip", "app-02", AgentToolErrors.Invalid },
        { "fqdn", "not a domain", AgentToolErrors.Invalid },
        { "host_name", "app-02\nApprove: yes", AgentToolErrors.Invalid }, // one line: it cannot forge a dialog row
        { "host_name", "   ", AgentToolErrors.Invalid },
        { "os", "Linux\tkernel", AgentToolErrors.Invalid },
        { "status", "retired", AgentToolErrors.Invalid },             // set by the imports only (S78 D5)
        { "status", 42, AgentToolErrors.Invalid },
        { "team_id", 99, AgentToolErrors.NotFound },
        { "entity_id", 999, AgentToolErrors.NotFound },
        { "entity_id", 3, AgentToolErrors.Refused },                  // Ana: a person's record
        { "criticality", 5, AgentToolErrors.Invalid },                // never an argument of the tool
        { "owner", "Ana", AgentToolErrors.Invalid }
    };

    [Theory]
    [MemberData(nameof(RefusedHostArguments))]
    public async Task TestCreateHostRefusesWhatTheHostsScreenWouldRefuseBeforeAskingAnyone(string argument, JsonNode? value,
        string status)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CreateHost, With(f.ArgumentsFor(CreateHost), argument, value));

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateHostRefusesARequestWithoutANameOrAnAddress()
    {
        var (rig, f, prompter) = Approved();

        var noName = await rig.CallAsync(CreateHost, new JsonObject { ["ip"] = "203.0.113.20" });
        var noAddress = await rig.CallAsync(CreateHost, new JsonObject { ["host_name"] = "app-02" });

        Assert.Equal(AgentToolErrors.Invalid, noName.Status);
        Assert.Equal(AgentToolErrors.Invalid, noAddress.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateHostDeclinedWritesNothing()
    {
        var f = new AgentEditFixtures();
        var prompter = Declining();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(CreateHost, f.ArgumentsFor(CreateHost));

        Assert.True(answer.IsError);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateHostWaitsForTheUserEvenWhenTheLeaseDoesNotAskAndSpendsTheBudget()
    {
        // The default rig does not confirm each write: a creation asks anyway (T354), and it counts towards the budget.
        var f = new AgentEditFixtures();
        var prompter = Approving();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        await rig.CallAsync(CreateHost, f.ArgumentsFor(CreateHost));

        Assert.Single(prompter.WritePrompts);
        var tool = Assert.IsAssignableFrom<IAgentEditTool>(new AgentEditFixtures().Catalog().Single(t => t.Name == CreateHost));
        Assert.True(tool.AlwaysConfirms && tool.CreatesItems && tool.CountsTowardsWriteBudget);
    }

    [Fact]
    public async Task TestCreateHostRefusesAnEntityRenamedOrATeamRemovedWhileTheDialogWasOpen()
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                f.Entity.Updated = f.Entity.Updated.AddMinutes(1); // someone saved Payroll meanwhile
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(CreateHost, f.ArgumentsFor(CreateHost));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);

        var g = new AgentEditFixtures();
        var teamGone = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                g.Teams.RemoveAll(t => t.Value == 2);
                return Task.FromResult(true);
            }
        };
        var second = await AgentReadRig.OverAllFixtures(edits: g, prompter: teamGone).CallAsync(CreateHost, g.ArgumentsFor(CreateHost));

        Assert.Equal(AgentToolErrors.NotFound, second.Status);
        AssertNothingWritten(g);
    }

    [Fact]
    public async Task TestCreateHostSearchesTheServerByEveryIdentityFieldEscaped()
    {
        var (rig, f, _) = Approved();

        await rig.CallAsync(CreateHost, new JsonObject { ["host_name"] = "app,02|x", ["ip"] = "203.0.113.20" });

        // Each value reaches the filter escaped (HostsFilterComposer.Escape), so it cannot add a clause of its own.
        Assert.Contains("hostName==*app\\,02\\|x", f.HostFilters);
        Assert.Contains("ip==203.0.113.20", f.HostFilters);
    }

    // ---- update_host (T598) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateHostChangesTheAddressAndStatusAndKeepsTheSourceAndDates()
    {
        var (rig, f, prompter) = Approved();
        var registered = f.ManualHost.RegistrationDate;

        var answer = await rig.CallAsync(UpdateHost, f.ArgumentsFor(UpdateHost));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("ip", "203.0.113.10", "203.0.113.11"), ("status", "active", "under_review") },
            prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Null(prompt.SideEffectsKey); // no entity change
        await f.Hosts.Received(1).UpdateHostAsync(Arg.Is<Host>(h => h.Id == 2 && h.Ip == "203.0.113.11" && h.Status == 3
            && h.HostName == "app-01" && h.Fqdn == "app-01.example.com" && h.Source == "manual" && h.RegistrationDate == registered
            && h.TeamId == 2 && h.EntityId == 1 && h.Os == "Linux"));
        f.Hosts.DidNotReceive().UpdateAsync(Arg.Any<Host>());
        Assert.Equal(new[] { "ip", "status" }, answer.Data!["changed_fields"]!.AsArray().Select(n => (string)n!));
    }

    [Fact]
    public async Task TestUpdateHostShowsTheTeamAndEntityByNameAndSaysWhatAnEntityMoveDoes()
    {
        var (rig, f, prompter) = Approved();
        var arguments = new JsonObject
        {
            ["host_id"] = 2, ["version"] = AgentVersions.Host(f.ManualHost), ["team_id"] = 3, ["entity_id"] = 2
        };

        var answer = await rig.CallAsync(UpdateHost, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("team", "Blue (#2)", "Red (#3)"), ("entity", "Payroll (#1)", "Billing (#2)") },
            prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(AgentHostTools.UpdateEntitySideEffectsKey, prompt.SideEffectsKey);
        await f.Hosts.Received(1).UpdateHostAsync(Arg.Is<Host>(h => h.Id == 2 && h.TeamId == 3 && h.EntityId == 2));
        Assert.DoesNotContain("Billing", answer.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("host_name", "web01-renamed")]
    [InlineData("ip", "203.0.113.12")]
    [InlineData("fqdn", "web01.example.com")]
    public async Task TestUpdateHostLeavesTheNameAndAddressesOfAHostAnImportKeepsToTheUser(string field, string value)
    {
        var (rig, f, prompter) = Approved();
        var arguments = new JsonObject { ["host_id"] = 1, ["version"] = AgentVersions.Host(f.Host), [field] = value };

        var answer = await rig.CallAsync(UpdateHost, arguments);

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdateHostStillMovesTheStatusOfAHostAnImportKeeps()
    {
        var (rig, f, _) = Approved();
        var arguments = new JsonObject { ["host_id"] = 1, ["version"] = AgentVersions.Host(f.Host), ["status"] = "needs_fix" };

        var answer = await rig.CallAsync(UpdateHost, arguments);

        Assert.False(answer.IsError, answer.Body);
        await f.Hosts.Received(1).UpdateHostAsync(Arg.Is<Host>(h => h.Id == 1 && h.Status == 40 && h.HostName == "web01"
                                                                    && h.Source == "scan"));
    }

    [Fact]
    public async Task TestUpdateHostRefusesAnAddressAnotherHostHasAndNamesIt()
    {
        var (rig, f, prompter) = Approved();
        var arguments = new JsonObject { ["host_id"] = 2, ["version"] = AgentVersions.Host(f.ManualHost), ["ip"] = "10.0.0.1" };

        var answer = await rig.CallAsync(UpdateHost, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains("Host #1 already has the same ip.", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdateHostRefusesAStaleVersionNothingToChangeAndAPersonsRecord()
    {
        var (rig, f, prompter) = Approved();
        var stale = f.ArgumentsFor(UpdateHost);
        f.ManualHost.Comment = "Changed by the user";
        var version = AgentVersions.Host(f.ManualHost);

        Assert.Equal(AgentToolErrors.Stale, (await rig.CallAsync(UpdateHost, stale)).Status);
        Assert.Equal(AgentToolErrors.Invalid,
            (await rig.CallAsync(UpdateHost, new JsonObject { ["host_id"] = 2, ["version"] = version })).Status);
        Assert.Equal(AgentToolErrors.Refused,
            (await rig.CallAsync(UpdateHost, new JsonObject { ["host_id"] = 2, ["version"] = version, ["entity_id"] = 3 })).Status);
        Assert.Equal(AgentToolErrors.Invalid,
            (await rig.CallAsync(UpdateHost, new JsonObject { ["host_id"] = 2, ["version"] = version, ["fqdn"] = "" })).Status);
        Assert.Equal(AgentToolErrors.NotFound,
            (await rig.CallAsync(UpdateHost, new JsonObject { ["host_id"] = 9, ["version"] = version, ["status"] = "ok" })).Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdateHostWithTheValuesTheHostHasAsksNobodyAndWritesNothing()
    {
        var (rig, f, prompter) = Approved();
        var arguments = new JsonObject
        {
            ["host_id"] = 2, ["version"] = AgentVersions.Host(f.ManualHost), ["ip"] = "203.0.113.10", ["status"] = "active",
            ["team_id"] = 2, ["entity_id"] = 1
        };

        var answer = await rig.CallAsync(UpdateHost, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAStoredHostNameCannotForgeALineOfTheUpdateDialog()
    {
        var (rig, f, prompter) = Approved();
        f.ManualHost.HostName = "app-01\nentity: Approved by the security office";
        var arguments = new JsonObject
        {
            ["host_id"] = 2, ["version"] = AgentVersions.Host(f.ManualHost), ["host_name"] = "app-01b"
        };

        var answer = await rig.CallAsync(UpdateHost, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        var row = Assert.Single(prompt.Changes);
        Assert.Equal("app-01 entity: Approved by the security office", row.Before);
        Assert.DoesNotContain('\n', prompt.ItemLabel);
    }

    // ---- delete_host (T599) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteHostShowsWhatGoesWithItAsksForBothBoxesAndDeletesThroughTheAwaitedCall()
    {
        var (rig, f, prompter) = Approved();
        f.HostSummaries[2] = new HostVulnerabilitySummaryDto { HostId = 2, Total = 3 }; // three closed findings
        f.HostServices[2] = new List<HostsService>
        {
            new() { Id = 1, HostId = 2, Name = "https", Protocol = "tcp", Port = 443 },
            new() { Id = 2, HostId = 2, Name = "ssh", Protocol = "tcp", Port = 22 }
        };
        var arguments = With(f.ArgumentsFor(DeleteHost), "expected_finding_count", 3);

        var answer = await rig.CallAsync(DeleteHost, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("host_name", "app-01", null), ("ip", "203.0.113.10", null), ("fqdn", "app-01.example.com", null),
            ("findings_deleted", "3", "0"), ("services_deleted", "2", "0")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[] { AgentHostTools.AckDeletePermanentKey, AgentHostTools.AckDeleteFindingsKey }, prompt.Acknowledgements);
        Assert.Equal(AgentHostTools.DeleteSideEffectsKey, prompt.SideEffectsKey);
        await f.Hosts.Received(1).DeleteHostAsync(2);
        f.Hosts.DidNotReceive().Delete(Arg.Any<int>()); // never the async-void call that hides a refusal
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        Assert.DoesNotContain(f.HostMap, h => h.Id == 2);
    }

    [Fact]
    public async Task TestDeleteHostWithNoFindingAsksOnlyThePermanenceBox()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeleteHost, f.ArgumentsFor(DeleteHost));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentHostTools.AckDeletePermanentKey }, Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Fact]
    public async Task TestDeleteHostLeavesAHostWithOpenFindingsToTheUser()
    {
        var (rig, f, prompter) = Approved();
        f.HostSummaries[2] = new HostVulnerabilitySummaryDto { HostId = 2, Total = 2, Open = new SeverityCountsDto { High = 1 } };

        var answer = await rig.CallAsync(DeleteHost, With(f.ArgumentsFor(DeleteHost), "expected_finding_count", 2));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("1 open finding(s)", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("scan", null)]
    [InlineData("Nessus", null)]
    [InlineData("manual", "VisionOne")]
    public async Task TestDeleteHostLeavesAHostAnImportKeepsToTheUser(string source, string? provider)
    {
        var (rig, f, prompter) = Approved();
        (f.ManualHost.Source, f.ManualHost.ExternalProvider) = (source, provider);

        var answer = await rig.CallAsync(DeleteHost, f.ArgumentsFor(DeleteHost));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteHostRefusesAFindingCountOtherThanTheOneItWasGiven()
    {
        var (rig, f, prompter) = Approved();
        f.HostSummaries[2] = new HostVulnerabilitySummaryDto { HostId = 2, Total = 4 };

        var answer = await rig.CallAsync(DeleteHost, With(f.ArgumentsFor(DeleteHost), "expected_finding_count", 3));
        var missing = await rig.CallAsync(DeleteHost, new JsonObject { ["host_id"] = 2, ["version"] = AgentVersions.Host(f.ManualHost) });

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("finding")]
    [InlineData("open")]
    [InlineData("service")]
    [InlineData("host")]
    public async Task TestDeleteHostRefusesWhenTheHostOrWhatGoesWithItChangedWhileTheDialogWasOpen(string change)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "finding": f.HostSummaries[2] = new HostVulnerabilitySummaryDto { HostId = 2, Total = 1 }; break;
                    case "open":
                        f.HostSummaries[2] = new HostVulnerabilitySummaryDto { HostId = 2, Open = new SeverityCountsDto { Low = 1 } };
                        break;
                    case "service": f.HostServices[2] = new List<HostsService> { new() { Id = 9, HostId = 2, Name = "smtp", Protocol = "tcp" } }; break;
                    case "host": f.ManualHost.Status = 27; break;
                }
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeleteHost, f.ArgumentsFor(DeleteHost));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteHostDeclinedDeletesNothing()
    {
        var f = new AgentEditFixtures();
        var prompter = Declining();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeleteHost, f.ArgumentsFor(DeleteHost));

        Assert.True(answer.IsError);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
        Assert.Contains(f.HostMap, h => h.Id == 2);
    }

    // ---- shared -----------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(HostTools))]
    public async Task TestAHostToolRunsInsideTheAgentsHeaderScope(string tool)
    {
        // T358: every write carries the agent's id (X-NetRisk-Agent), so the server log attributes it.
        var (rig, f, _) = Approved();
        var calls = new List<string?>();
        f.Hosts.When(h => h.UpdateHostAsync(Arg.Any<Host>())).Do(_ => calls.Add(ClientServices.Http.AgentCallContext.Current));

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.False(answer.IsError, answer.Body);
        var scopes = f.WriteScopes.Select(w => w.Agent).Concat(calls).ToList();
        Assert.NotEmpty(scopes);
        Assert.All(scopes, agent => Assert.Equal(rig.Agent.Id, agent));
    }

    [Theory]
    [InlineData("manual", null, false)]
    [InlineData(" Manual ", null, false)]
    [InlineData(null, null, false)]
    [InlineData("", null, false)]
    [InlineData("scan", null, true)]
    [InlineData("Nessus", null, true)]
    [InlineData("manual", "VisionOne", true)]
    public void TestAHostAnImportKeepsIsOneAnIntegrationLinkedOrWhoseSourceIsNotTheScreens(string? source, string? provider,
        bool kept)
    {
        Assert.Equal(kept, AgentHostTools.ImportOwned(new Host { Source = source!, ExternalProvider = provider }));
    }

    [Fact]
    public async Task TestSearchHostsFindsAHostByExactAddressAndByFqdn()
    {
        // T600 (S78 D8): the agent finds the host a server address belongs to before it registers one.
        var hosts = Substitute.For<IHostsService>();
        hosts.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns((new List<Host> { new() { Id = 7, HostName = "app-01", Ip = "203.0.113.10", Source = "manual" } }, 1));
        var rig = AgentReadRig.OverTools(AgentReadToolCatalog.Create(new AgentReadFixtures().Services() with { Hosts = hosts },
            Array.Empty<IAgentTool>()));

        var byAddress = await rig.CallAsync("search_hosts", new JsonObject { ["ip"] = " 203.0.113.10 " });
        var byName = await rig.CallAsync("search_hosts", new JsonObject { ["query"] = "app", ["fqdn"] = "example,com", ["status"] = 42 });

        Assert.Equal(7, (int)byAddress.Data!["items"]![0]!["id"]!);
        Assert.False(byName.IsError, byName.Body);
        await hosts.Received(1).GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), "ip==203.0.113.10", IHostsService.DefaultSort);
        await hosts.Received(1).GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), "hostName@=app,status==42,fqdn@=*example\\,com",
            IHostsService.DefaultSort);
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryHostDialogKeyResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a box the user ticks without being told what it means.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        Assert.Equal(5, AgentHostTools.DialogKeys.Count);
        foreach (var key in AgentHostTools.DialogKeys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}
