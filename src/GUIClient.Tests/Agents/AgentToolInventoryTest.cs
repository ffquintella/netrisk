using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.RiskIndex;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T353 (S55 "Never exposed"): the tool surface is the reviewed list in <see cref="AgentToolInventory"/>, which the registry
/// enforces — a tool not on it, or differing from its review, is refused wherever it was composed (M62 review finding 4).
/// Names saying delete, approve, sign, permission, secret, credential, key, token, setting or backup fail, and so does
/// any edit tool that could skip the per-write confirmation gate (M63). The GUI's composition is the DI factory tested here.
/// </summary>
[TestSubject(typeof(AgentToolInventory))]
public class AgentToolInventoryTest
{
    private static IReadOnlyList<IAgentTool> Catalog() => AgentAllTools.Catalog();

    [Fact]
    public void TestTheCatalogIsExactlyTheReviewedSurfaceWithItsReviewedRules()
    {
        var catalog = Catalog();

        Assert.Equal(AgentToolInventory.Reviewed.Keys.OrderBy(n => n), catalog.Select(t => t.Name).OrderBy(n => n));
        foreach (var tool in catalog)
        {
            var review = AgentToolInventory.Reviewed[tool.Name];
            Assert.True(review.Permission == tool.Permission.Description,
                $"{tool.Name} is gated on '{tool.Permission.Description}', reviewed as '{review.Permission}'.");
            Assert.Equal(review.RequiresEdit, tool.RequiresEdit);
        }
    }

    [Fact]
    public void TestTheDiFactoryTheGuiUsesComposesExactlyTheReviewedSurface()
    {
        // The same registrations GeneralServicesBootstrapper makes, over substitutes.
        var services = new ServiceCollection();
        foreach (var contract in new[]
                 {
                     typeof(IRisksService), typeof(IMitigationService), typeof(IVulnerabilitiesService), typeof(IIncidentsService),
                     typeof(IIncidentResponsePlansService), typeof(IAssessmentsService), typeof(IAssessmentEvidenceService),
                     typeof(IEntitiesService), typeof(IHostsService), typeof(IRiskIndexService), typeof(ITeamsService),
                     typeof(IUsersService), typeof(IRiskFlagsService), // M72: the people list and Gate A
                     typeof(IExploitationSignalsService)               // M72: the technique tools
                 })
            services.AddSingleton(contract, Substitute.For(new[] { contract }, Array.Empty<object>()));
        services.AddSingleton<IAgentToolSource>(sp => new RiskOverviewAgentTools(sp.GetRequiredService<IRiskIndexService>()));

        var tools = GUIClient.Agents.EditTools.AgentToolCatalog.Create(services.BuildServiceProvider());
        var registry = new AgentToolRegistry(tools, McpDispatcher.BootstrapToolNames);

        Assert.Equal(AgentToolInventory.Reviewed.Keys.OrderBy(n => n), registry.Tools.Select(t => t.Name));
    }

    [Fact]
    public void TestTheRegistryRefusesAToolThatIsNotOnTheReviewedList()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            new AgentToolRegistry(new IAgentTool[] { new StubTool("read_item", false) }, McpDispatcher.BootstrapToolNames));
        Assert.Contains("not on the reviewed tool list", error.Message);
    }

    [Fact]
    public void TestTheRegistryRefusesAToolThatDiffersFromItsReview()
    {
        // A reviewed name with a looser rule, and one that turned into an edit tool.
        var looser = new StubTool("search_risks", false, AgentToolPermission.SignedIn);
        var editing = new StubTool("get_risk", true, AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement"));

        Assert.Throws<ArgumentException>(() => new AgentToolRegistry(new IAgentTool[] { looser }, McpDispatcher.BootstrapToolNames));
        Assert.Throws<ArgumentException>(() => new AgentToolRegistry(new IAgentTool[] { editing }, McpDispatcher.BootstrapToolNames));
    }

    [Fact]
    public void TestTheRuntimeRefusesToStartWithAnUnreviewedTool()
    {
        Assert.Throws<ArgumentException>(() => new AgentCoworkRuntime(new InMemoryAgentRegistrationStore(), new ScriptedPrompter(),
            new RecordingAuditSink(), new ManualTimeProvider(),
            new AgentCoworkOptions { Tools = Catalog().Append(new StubTool("export_everything", false)).ToList() }));
    }

    [Fact]
    public void TestEveryEditToolIsReviewedAsAnEditAndPreparesAPlanForTheGate()
    {
        var edits = Catalog().Where(t => t.RequiresEdit).ToList();

        Assert.Equal(AgentToolInventory.Reviewed.Values.Where(t => t.RequiresEdit).Select(t => t.Name).OrderBy(n => n),
            edits.Select(t => t.Name).OrderBy(n => n));
        // M72 (T464): 12 before, plus update_risk_classification, close_risk and set_risk_response_plan, plus
        // add_risk_techniques and unlink_risk_techniques.
        Assert.Equal(17, edits.Count);
        Assert.All(edits, t => Assert.IsAssignableFrom<IAgentEditTool>(t));
        Assert.All(Catalog().Where(t => !t.RequiresEdit), t => Assert.False(t is IAgentEditTool, t.Name));
        // Every edit rule refuses the third line, as ThirdLineReadOnlyRequirement does on every API policy.
        Assert.All(edits, t => Assert.EndsWith(" and not the third line", t.Permission.Description));
    }

    [Fact]
    public void TestOnlyTheTwoCreateToolsCreateItemsAndNoReadToolDoes()
    {
        // T354: a creating tool's every write waits for the user (McpDispatcher), so the set is reviewed here by name.
        var creating = Catalog().OfType<IAgentEditTool>().Where(t => t.CreatesItems).Select(t => t.Name).OrderBy(n => n);

        Assert.Equal(new[] { "create_incident", "create_risk" }, creating);
        Assert.All(Catalog().Where(t => t.Name.StartsWith("create_", StringComparison.Ordinal)),
            t => Assert.True(((IAgentEditTool)t).CreatesItems, t.Name));
    }

    [Fact]
    public void TestTheRegistryRefusesAnEditToolThatCouldSkipTheConfirmationGate()
    {
        // An edit tool that writes from InvokeAsync would never reach the per-write dialog (T357).
        var direct = new StubTool("edit_direct", requiresEdit: true);
        var reviewed = AgentRig.ReviewedWithStandIns(new IAgentTool[] { direct });

        var error = Assert.Throws<ArgumentException>(() =>
            new AgentToolRegistry(new IAgentTool[] { direct }, McpDispatcher.BootstrapToolNames, reviewed));
        Assert.Contains("IAgentEditTool", error.Message);
    }

    // Arguments that would let an agent take a decision that carries segregation of duties, or name a credential.
    private static readonly string[] ForbiddenArgumentStems =
    {
        "status", "owner", "manager", "approv", "review", "accept", "close", "sign", "category", "score", "likelihood",
        "impact_id", "parent", "criticality", "internet", "classification", "assign", "analyst", "kind", "permission",
        "role", "delete", "password", "secret", "token", "key", "credential", "submitted", "date"
    };

    /// <summary>
    /// M72: one argument a stem forbids, allowed on one tool only — with its JSON type fixed, and only while the tool
    /// declares what makes it safe (every write confirmed, or a creation the user approves whole). The stems stay.
    /// </summary>
    private sealed record DecisionArgument(string Argument, string Type, bool AlwaysConfirms, bool CreatesItems = false,
        string[]? Enum = null);

    private static readonly IReadOnlyDictionary<string, DecisionArgument[]> DecisionArguments =
        new Dictionary<string, DecisionArgument[]>(StringComparer.Ordinal)
        {
            // The one status argument is the finding lifecycle's, limited to the two open-work states.
            ["update_finding_status"] = new[] { new DecisionArgument("status", "string", false, Enum: new[] { "active", "verified" }) },
            // T354: a new risk must be filed under a category — the server requires one and the screen offers no default.
            // The agent proposes one from NetRisk's own list (an integer id, checked against that list), and a creating tool
            // is never written without the user approving the whole new item on screen.
            ["create_risk"] = new[] { new DecisionArgument("category_id", "integer", true, CreatesItems: true) },
            // M72 (T464): the review tools move a risk's classification, people and life-cycle — each an integer from one of
            // NetRisk's own lists (list_risk_categories_and_sources, list_risk_assignees, list_risk_review_options), checked
            // against it, and every write shown by name and approved on screen (AlwaysConfirms, outside the write budget).
            ["update_risk_classification"] = new[]
            {
                new DecisionArgument("category_id", "integer", true), new DecisionArgument("owner_id", "integer", true),
                new DecisionArgument("manager_id", "integer", true), new DecisionArgument("likelihood", "integer", true),
                new DecisionArgument("impact", "integer", true)
            },
            // The close reason is an id from NetRisk's list; accepting open work only asks the user to tick it on screen.
            ["close_risk"] = new[]
            {
                new DecisionArgument("close_reason_id", "integer", true), new DecisionArgument("accept_open_work", "boolean", true)
            },
            // The technique ids (an array of identifiers checked against the loaded catalogue) and their own version token;
            // pinned by type here although no stem forbids them, so neither can turn into free text or lose AlwaysConfirms.
            ["add_risk_techniques"] = new[]
            {
                new DecisionArgument("technique_ids", "array", true), new DecisionArgument("techniques_version", "string", true)
            },
            ["unlink_risk_techniques"] = new[]
            {
                new DecisionArgument("technique_ids", "array", true), new DecisionArgument("techniques_version", "string", true)
            }
        };

    /// <summary>M72 D1: the risk-review tools, each always confirmed and outside the write budget (T464).</summary>
    private static readonly IReadOnlySet<string> RiskReviewTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "update_risk_classification", "close_risk", "set_risk_response_plan", "add_risk_techniques", "unlink_risk_techniques"
    };

    /// <summary>The arguments left to screen once <paramref name="allowlist"/> vouched for the tool's own exceptions.</summary>
    private static List<string> AfterAllowlist(IAgentTool tool, IReadOnlyDictionary<string, DecisionArgument[]> allowlist)
    {
        var properties = tool.InputSchema()["properties"]!.AsObject();
        var arguments = properties.Select(p => p.Key).ToList();
        if (!allowlist.TryGetValue(tool.Name, out var entries)) return arguments;
        var edit = Assert.IsAssignableFrom<IAgentEditTool>(tool);
        foreach (var entry in entries)
        {
            var schema = Assert.IsType<JsonObject>(properties[entry.Argument]); // an exception names an argument the tool has
            Assert.Equal(entry.Type, (string?)schema["type"]);
            if (entry.Enum is not null) Assert.Equal(entry.Enum, schema["enum"]!.AsArray().Select(v => (string)v!));
            if (entry.AlwaysConfirms) Assert.True(edit.AlwaysConfirms, $"{tool.Name}.{entry.Argument} needs AlwaysConfirms");
            if (entry.CreatesItems) Assert.True(edit.CreatesItems, $"{tool.Name}.{entry.Argument} needs CreatesItems");
            arguments.Remove(entry.Argument);
        }
        return arguments;
    }

    private static List<string> Forbidden(IEnumerable<string> arguments) =>
        arguments.Where(a => ForbiddenArgumentStems.Any(stem => a.Contains(stem, StringComparison.Ordinal))
                             || AgentSecretNames.IsCredentialLike(a)).ToList();

    [Theory]
    [MemberData(nameof(EditTools))]
    public void TestNoEditToolTakesAnArgumentThatCarriesADecisionOrACredential(string name)
    {
        var tool = Catalog().Single(t => t.Name == name);

        var forbidden = Forbidden(AfterAllowlist(tool, DecisionArguments));

        Assert.True(forbidden.Count == 0, $"{name} takes {string.Join(", ", forbidden)}");
    }

    [Fact]
    public void TestTheDecisionArgumentAllowlistFixesTheTypeAndRequiresTheDeclaration()
    {
        // The rule the M72 review tools are held to, proved on a fixture until they exist (F5).
        var allowlist = new Dictionary<string, DecisionArgument[]>(StringComparer.Ordinal)
        {
            ["review_fixture"] = new[] { new DecisionArgument("owner_id", "integer", true) }
        };
        static IAgentEditTool Fixture(string type, bool alwaysConfirms, params string[] extra) => new AgentEditTool(
            "review_fixture", "fixture", AgentToolPermission.Claim(StubTool.StubPermission),
            AgentSchema.Object(new[] { AgentSchema.Id("risk_id", "The risk."), ("owner_id", new JsonObject { ["type"] = type }, false) }
                .Concat(extra.Select(e => (e, new JsonObject { ["type"] = "integer" }, false))).ToArray()),
            (_, _, _) => throw new InvalidOperationException("never prepared here"), alwaysConfirms: alwaysConfirms);

        Assert.Empty(Forbidden(AfterAllowlist(Fixture("integer", true), allowlist)));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AfterAllowlist(Fixture("string", true), allowlist));  // type not fixed
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AfterAllowlist(Fixture("integer", false), allowlist)); // not confirmed
        Assert.Equal(new[] { "manager_id" }, Forbidden(AfterAllowlist(Fixture("integer", true, "manager_id"), allowlist)));
        Assert.Equal(new[] { "owner_id" }, Forbidden(AfterAllowlist(Fixture("integer", true), DecisionArguments)));
        // What such a tool declares: every write confirmed, and none of them spends the write budget.
        Assert.True(Fixture("integer", true).AlwaysConfirms);
        Assert.False(Fixture("integer", true).CountsTowardsWriteBudget);
        Assert.True(Fixture("integer", false).CountsTowardsWriteBudget);
    }

    [Fact]
    public void TestEveryRiskReviewToolAlwaysConfirmsAndIsOutsideTheBudget()
    {
        var edits = Catalog().OfType<IAgentEditTool>().ToList();

        // The set is fixed by name: exactly the edit tools that always confirm without creating anything.
        Assert.Equal(RiskReviewTools.OrderBy(n => n, StringComparer.Ordinal),
            edits.Where(t => t.AlwaysConfirms && !t.CreatesItems).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));
        foreach (var name in RiskReviewTools)
        {
            var tool = edits.Single(t => t.Name == name);
            Assert.True(tool.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
            Assert.False(tool.CountsTowardsWriteBudget, name);
            Assert.EndsWith(" and not the third line", tool.Permission.Description);
        }
        Assert.All(DecisionArguments.Where(p => RiskReviewTools.Contains(p.Key)).SelectMany(p => p.Value),
            e => Assert.True(e.AlwaysConfirms, e.Argument));
        // The inventory pins AlwaysConfirms for every tool; a creation confirms and still counts; every other edit counts.
        foreach (var tool in Catalog())
        {
            var edit = tool as IAgentEditTool;
            Assert.True(AgentToolInventory.Reviewed[tool.Name].AlwaysConfirms == (edit?.AlwaysConfirms ?? false), tool.Name);
            if (edit is null) continue;
            Assert.True(edit.CountsTowardsWriteBudget == (!edit.AlwaysConfirms || edit.CreatesItems), tool.Name);
            if (edit.CreatesItems) Assert.True(edit.AlwaysConfirms && edit.CountsTowardsWriteBudget, tool.Name);
        }
    }

    [Fact]
    public void TestTheReviewListsAreReadToolsAndThePeopleListIsNeverTheThirdLines()
    {
        // M72: where the review tools take their values from. Reads, at the risk module's rule (stricter than the routes,
        // which admit any valid user); the people list also refuses the third line, which can set no owner or manager.
        var catalog = Catalog();
        var people = catalog.Single(t => t.Name == "list_risk_assignees");
        var options = catalog.Single(t => t.Name == "list_risk_review_options");

        Assert.False(people.RequiresEdit || people is IAgentEditTool);
        Assert.False(options.RequiresEdit || options is IAgentEditTool);
        Assert.Equal("role Administrator or permission riskmanagement and not the third line", people.Permission.Description);
        Assert.Equal("role Administrator or permission riskmanagement", options.Permission.Description);
        // The people list takes a name to search and nothing else: no paging through the whole directory.
        Assert.Equal(new[] { "query" }, people.InputSchema()["properties"]!.AsObject().Select(p => p.Key));
        Assert.Empty(options.InputSchema()["properties"]!.AsObject());
    }

    [Fact]
    public void TestTheTechniqueToolsTakeIdsAndTheirOwnVersionOnly()
    {
        // M72: the writes take a risk, its techniques_version and 1 to 5 ids — never a name (the catalogue's wins), never the
        // risk's 'version' (it does not cover techniques, D3); the reads mirror their routes exactly.
        foreach (var name in new[] { "add_risk_techniques", "unlink_risk_techniques" })
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(Catalog().Single(t => t.Name == name));
            var schema = tool.InputSchema();
            var properties = schema["properties"]!.AsObject();
            Assert.Equal(new[] { "risk_id", "technique_ids", "techniques_version" },
                properties.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(new[] { "risk_id", "technique_ids", "techniques_version" },
                schema["required"]!.AsArray().Select(r => (string)r!).OrderBy(k => k, StringComparer.Ordinal));
            var ids = properties["technique_ids"]!.AsObject();
            Assert.Equal((1, 5), ((int)ids["minItems"]!, (int)ids["maxItems"]!));
            Assert.Equal(("string", 16), ((string?)ids["items"]!["type"], (int)ids["items"]!["maxLength"]!));
            Assert.True(tool.AlwaysConfirms && !tool.CreatesItems && !tool.CountsTowardsWriteBudget, name);
            Assert.Equal("role Administrator or permission riskmanagement and claim submit_risks and not the third line",
                tool.Permission.Description);
        }

        var risk = Catalog().Single(t => t.Name == "get_risk_techniques");
        var search = Catalog().Single(t => t.Name == "search_attack_techniques");
        Assert.False(risk.RequiresEdit || risk is IAgentEditTool || search.RequiresEdit || search is IAgentEditTool);
        Assert.Equal("role Administrator or permission riskmanagement", risk.Permission.Description); // RequireRiskmanagement
        Assert.Equal("signed-in user", search.Permission.Description);                                 // RequireValidUser
        Assert.Equal(new[] { "risk_id" }, risk.InputSchema()["properties"]!.AsObject().Select(p => p.Key));
        var query = search.InputSchema()["properties"]!["query"]!.AsObject();
        Assert.Equal(64, (int)query["maxLength"]!);
        Assert.Equal(50, (int)search.InputSchema()["properties"]!["page_size"]!["maximum"]!);
    }

    /// <summary>Client calls that remove a row, by the ClientServices method's name.</summary>
    private static readonly string[] DeletingVerbs = { "Delete", "Remove", "Unlink", "Reopen", "Clean", "Purge", "Drop" };

    [Fact]
    public async Task TestOnlyTheUnlinkToolsDeleteAnyRow()
    {
        // M72: every edit tool run once with its arguments (and set_risk_response_plan once more with clear), approved on
        // screen. A row goes only through unlink_risk_techniques (a technique link) and set_risk_response_plan with clear
        // (the plan link): both associations, not records. update_* and close_risk remove nothing.
        var removals = new List<string>();
        var runs = new AgentEditFixtures().Catalog().Select(t => (t.Name, Clear: false))
            .Append(("set_risk_response_plan", Clear: true)).ToList();
        foreach (var (tool, clear) in runs)
        {
            var f = new AgentEditFixtures();
            f.Risk.IncidentResponsePlanId = clear ? 1 : null;
            var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) });
            var answer = await rig.CallAsync(tool, clear
                ? new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["clear"] = true }
                : f.ArgumentsFor(tool));
            Assert.False(answer.IsError, tool + ": " + answer.Body);

            var services = new object[]
            {
                f.Risks, f.Findings, f.TeamsService, f.Incidents, f.Assessments, f.Entities, f.Hosts, f.Mitigations, f.Plans,
                f.Users, f.RiskFlags, f.Signals
            };
            removals.AddRange(services.SelectMany(s => s.ReceivedCalls()).Select(c => c.GetMethodInfo().Name)
                .Where(m => DeletingVerbs.Any(v => m.StartsWith(v, StringComparison.Ordinal)))
                .Select(m => (clear ? tool + "(clear)" : tool) + " -> " + m));
        }

        Assert.Equal(new[]
        {
            "set_risk_response_plan(clear) -> " + nameof(IRisksService.UnlinkIncidentResponsePlanAsync),
            "unlink_risk_techniques -> " + nameof(IExploitationSignalsService.DeleteRiskTechniqueAsync)
        }, removals.OrderBy(r => r, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("reviewed_confirming_but_quiet")]
    [InlineData("unreviewed_confirming")]
    [InlineData("creating_without_confirming")]
    [InlineData("escaping_the_budget")]
    [InlineData("read_reviewed_as_confirming")]
    public void TestTheRegistryRefusesAToolWhoseConfirmationDiffersFromItsReview(string mismatch)
    {
        // M72 D1: whether every write waits for the user is pinned by name, so a tool cannot quietly stop confirming.
        IAgentTool tool = mismatch switch
        {
            "unreviewed_confirming" => new StubEditTool("review_item") { AlwaysConfirms = true },
            "creating_without_confirming" => new StubEditTool("review_item") { CreatesItems = true },
            "escaping_the_budget" => new StubEditTool("review_item") { Counts = false },
            "read_reviewed_as_confirming" => new StubTool("review_item", false),
            _ => new StubEditTool("review_item")
        };
        var reviewed = AgentRig.ReviewedWithStandIns(new[] { tool }).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var own = reviewed["review_item"];
        reviewed["review_item"] = mismatch switch
        {
            "unreviewed_confirming" => own with { AlwaysConfirms = false },
            "creating_without_confirming" or "escaping_the_budget" => own,
            _ => own with { AlwaysConfirms = true }
        };

        var error = Assert.Throws<ArgumentException>(() =>
            new AgentToolRegistry(new[] { tool }, McpDispatcher.BootstrapToolNames, reviewed));
        Assert.Contains("confirm", error.Message);
    }

    public static TheoryData<string> EditTools() => AgentEditFixtures.AllTools();

    [Fact]
    public async Task TestNoListedToolNamesAForbiddenAction()
    {
        // Everything an administrator holding every permission is shown: the bootstrap tools and the whole catalog.
        var admin = AgentReadRig.Everything();
        admin.IsAdmin = true;
        var listed = await AgentReadRig.OverAllFixtures(user: admin).ListAsync();

        Assert.Equal(McpDispatcher.BootstrapToolNames.Concat(AgentToolInventory.Reviewed.Keys).OrderBy(n => n, StringComparer.Ordinal),
            listed.OrderBy(n => n, StringComparer.Ordinal));
        Assert.DoesNotContain(listed, NamesForbiddenAction);
        Assert.DoesNotContain(AgentToolInventory.Reviewed.Keys, NamesForbiddenAction);
    }

    [Fact]
    public async Task TestEveryListedEditToolSaysItNeedsAReadWriteLeaseAndNoReadToolDoes()
    {
        // T425: edit tools are listed under any lease, so the definition itself tells the agent what running one takes.
        var admin = AgentReadRig.Everything();
        admin.IsAdmin = true;
        var definitions = await AgentReadRig.OverAllFixtures(user: admin, mode: AgentAccessMode.Read).ListDefinitionsAsync();

        var edits = 0;
        foreach (var definition in definitions)
        {
            var name = (string)definition!["name"]!;
            var description = (string)definition["description"]!;
            if (AgentToolInventory.Reviewed.TryGetValue(name, out var reviewed) && reviewed.RequiresEdit)
            {
                edits++;
                Assert.EndsWith(McpDispatcher.EditLeaseNote, description);
            }
            else
                Assert.DoesNotContain(McpDispatcher.EditLeaseNote, description);
        }
        Assert.Equal(AgentToolInventory.Reviewed.Values.Count(t => t.RequiresEdit), edits);
    }

    [Theory]
    [InlineData("delete_risk")]
    [InlineData("bulk_delete_findings")]
    [InlineData("approve_risk_acceptance")]
    [InlineData("sign_off_review")]
    [InlineData("signoff_gate")]
    [InlineData("set_user_permissions")]
    [InlineData("assign_role_permission")]
    [InlineData("read_secret")]
    [InlineData("list_credentials")]
    [InlineData("get_api_key")]
    [InlineData("refresh_token")]
    [InlineData("update_settings")]
    [InlineData("run_backup")]
    [InlineData("restore_backup")]
    [InlineData("reset_password")]
    [InlineData("list_vault_connections")]
    public void TestTheForbiddenNameRuleCatchesEachForbiddenAction(string name)
    {
        Assert.True(NamesForbiddenAction(name), name);
    }

    [Theory]
    [InlineData("search_risks")]
    [InlineData("update_finding_assignment")] // M63: "assignment" is not "sign"
    [InlineData("get_risk_overview")]
    [InlineData("list_risk_reviews")]
    public void TestTheForbiddenNameRuleLeavesOrdinaryNamesAlone(string name)
    {
        Assert.False(NamesForbiddenAction(name), name);
    }

    [Fact]
    public void TestEveryToolDeclaresAnObjectSchemaAndAResultShape()
    {
        foreach (var tool in Catalog())
        {
            Assert.Matches(AgentToolRegistry.NamePattern, tool.Name);
            Assert.Equal("object", (string?)tool.InputSchema()["type"]);
            Assert.False(tool.InputSchema()["properties"]!.AsObject().ContainsKey("agent_key"),
                tool.Name + " must not declare agent_key itself: the dispatcher adds it and never forwards it");
            Assert.NotNull(tool.ResultType);
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
        }
    }

    [Fact]
    public void TestEveryToolHasTestArguments()
    {
        var edits = new AgentEditFixtures();
        foreach (var tool in edits.Catalog()) Assert.NotNull(edits.ArgumentsFor(tool.Name));
        Assert.Equal(AgentToolInventory.Reviewed.Keys.OrderBy(n => n),
            AgentReadToolArguments.Names.Concat(edits.Catalog().Select(t => t.Name)).OrderBy(n => n));
    }

    [Fact]
    public void TestTheRegistryRefusesMalformedAndReservedNames()
    {
        var reviewed = AgentRig.ReviewedWithStandIns(new IAgentTool[]
        {
            new StubTool("Get-Risk", false), new StubTool("request_access", false), new StubTool("read_item", false)
        });
        Assert.Throws<ArgumentException>(() => new AgentToolRegistry(new[] { new StubTool("Get-Risk", false) },
            McpDispatcher.BootstrapToolNames, reviewed));
        Assert.Throws<ArgumentException>(() => new AgentToolRegistry(new[] { new StubTool("request_access", false) },
            McpDispatcher.BootstrapToolNames, reviewed));
        Assert.Throws<ArgumentException>(() => new AgentToolRegistry(
            new[] { new StubTool("read_item", false), new StubTool("read_item", false) }, McpDispatcher.BootstrapToolNames, reviewed));
    }

    // Whole words of the name that start with a forbidden stem ("sign" but not "assignment"), and stems that are
    // forbidden anywhere in the name ("apitoken", "bulkdelete").
    private static readonly string[] WordStems =
        { "delete", "remove", "purge", "approv", "sign", "permission", "role", "secret", "credential", "key", "token",
          "setting", "backup", "restore", "password", "vault" };

    private static readonly string[] AnywhereStems =
        { "delete", "approv", "permission", "secret", "credential", "token", "setting", "backup", "password", "vault" };

    private static bool NamesForbiddenAction(string name) =>
        name.Split('_').Any(word => WordStems.Any(stem => word.StartsWith(stem, StringComparison.Ordinal)))
        || AnywhereStems.Any(stem => name.Contains(stem, StringComparison.Ordinal));
}
