using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using Gridify;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Findings;
using ServerServices.Interfaces;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M81, T524 (S69): the facets of the findings list — counts per value, the facet rule (the filter minus the field's own
/// dimension), the field allowlist, the filter refused as the list refuses it, and the caller's entity scope.
/// </summary>
[TestSubject(typeof(FindingFacetsService))]
public class FindingFacetsServiceInMemoryTest : InMemoryServiceTestBase
{
    private readonly IFindingFacetsService _svc;

    public FindingFacetsServiceInMemoryTest()
    {
        _svc = GetService<IFindingFacetsService>();

        Seed(ctx =>
        {
            ctx.Users.Add(User(7, "Ana"));
            ctx.Users.Add(User(8, "Bruno"));
            // A second account with the same display name: the assignee facet speaks names, so the two merge.
            ctx.Users.Add(User(9, "Ana"));
            ctx.Entities.Add(new Entity { Id = 1, DefinitionName = "application", DefinitionVersion = "1", Status = "active" });
            ctx.Entities.Add(new Entity { Id = 2, DefinitionName = "application", DefinitionVersion = "1", Status = "active" });
            ctx.Entities.Add(new Entity { Id = 3, DefinitionName = "application", DefinitionVersion = "1", Status = "active" });
            ctx.EntitiesProperties.Add(new EntitiesProperty { Id = 1, Entity = 1, Type = "name", Name = "name", Value = "Payments API", OldValue = "" });
            ctx.EntitiesProperties.Add(new EntitiesProperty { Id = 2, Entity = 2, Type = "name", Name = "name", Value = "Portal", OldValue = "" });

            ctx.Vulnerabilities.Add(Finding(1, "High", FindingStatus.Active, 7, 1, "nessus"));
            ctx.Vulnerabilities.Add(Finding(2, "High", FindingStatus.Verified, 8, 1, "nessus"));
            ctx.Vulnerabilities.Add(Finding(3, "Critical", FindingStatus.Active, 9, 2, "zap"));
            ctx.Vulnerabilities.Add(Finding(4, "Low", FindingStatus.Mitigated, null, null, "nessus"));
            ctx.Vulnerabilities.Add(Finding(5, "Critical", FindingStatus.Active, 7, 3, "zap"));
        });
    }

    private static User User(int id, string name) => new()
    {
        Value = id, Name = name, Type = "local", Email = $"u{id}@example.invalid", Password = [1], Enabled = true
    };

    private static Vulnerability Finding(int id, string severity, FindingStatus lifecycle, int? analyst, int? entity,
        string source) => new()
    {
        Id = id, Title = $"F{id}", Status = 1, DetectionCount = 1, FirstDetection = new DateTime(2026, 1, 1),
        LastDetection = new DateTime(2026, 1, 2), Severity = severity, LifecycleStatus = lifecycle, AnalystId = analyst,
        EntityId = entity, ImportSource = source
    };

    private static Dictionary<string, int> Counts(List<FindingFacet> facets, string field) =>
        Assert.Single(facets, f => f.Field == field).Values.ToDictionary(v => v.Value ?? "<none>", v => v.Count);

    [Fact]
    public async Task TestEachValueIsCountedMostFrequentFirst()
    {
        var facets = await _svc.GetFacetsAsync(null, "impact");

        var impact = Assert.Single(facets);
        Assert.Equal("impact", impact.Field);
        Assert.Equal(["Critical", "High", "Low"], impact.Values.Select(v => v.Value));
        Assert.Equal([2, 2, 1], impact.Values.Select(v => v.Count));
    }

    /// <summary>The facet rule: ticking a second severity must not zero the first, and the other fields still narrow it.</summary>
    [Fact]
    public async Task TestEachFieldIsCountedUnderTheFilterMinusItsOwnTerms()
    {
        var facets = await _svc.GetFacetsAsync("impact==High,lifecycle==Active", "impact,lifecycle");

        Assert.Equal(new Dictionary<string, int> { ["Critical"] = 2, ["High"] = 1 }, Counts(facets, "impact"));
        Assert.Equal(new Dictionary<string, int> { ["Active"] = 1, ["Verified"] = 1 }, Counts(facets, "lifecycle"));
    }

    [Fact]
    public async Task TestTheRuleDropsTheWholeDimensionOfAField()
    {
        var facets = await _svc.GetFacetsAsync("analyst==7,application==1", "assignee,entity,impact");

        // assignee ignores analyst==7 and entity ignores application==1; impact keeps both.
        Assert.Equal(new Dictionary<string, int> { ["Ana"] = 1, ["Bruno"] = 1 }, Counts(facets, "assignee"));
        Assert.Equal(new Dictionary<string, int> { ["Payments API"] = 1, ["<none>"] = 1 }, Counts(facets, "entity"));
        Assert.Equal(new Dictionary<string, int> { ["High"] = 1 }, Counts(facets, "impact"));
    }

    [Fact]
    public async Task TestNamedFieldsMergeIdsSharingANameAndCountTheUnnamedAsNone()
    {
        var facets = await _svc.GetFacetsAsync(null, "assignee,entity,analyst,application");

        Assert.Equal(new Dictionary<string, int> { ["Ana"] = 3, ["Bruno"] = 1, ["<none>"] = 1 }, Counts(facets, "assignee"));
        // Entity 3 has no name property: it counts with the findings that have no entity, as the name filter sees both.
        Assert.Equal(new Dictionary<string, int> { ["Payments API"] = 2, ["Portal"] = 1, ["<none>"] = 2 },
            Counts(facets, "entity"));
        Assert.Equal(new Dictionary<string, int> { ["7"] = 2, ["8"] = 1, ["9"] = 1, ["<none>"] = 1 }, Counts(facets, "analyst"));
        Assert.Equal(new Dictionary<string, int> { ["1"] = 2, ["2"] = 1, ["3"] = 1, ["<none>"] = 1 },
            Counts(facets, "application"));
    }

    [Fact]
    public async Task TestLifecycleAndSourceAreCountedByTheirFilterValues()
    {
        var facets = await _svc.GetFacetsAsync("", "lifecycle,source,technology");

        Assert.Equal(new Dictionary<string, int> { ["Active"] = 3, ["Verified"] = 1, ["Mitigated"] = 1 }, Counts(facets, "lifecycle"));
        Assert.Equal(new Dictionary<string, int> { ["nessus"] = 3, ["zap"] = 2 }, Counts(facets, "source"));
        Assert.Equal(new Dictionary<string, int> { ["<none>"] = 5 }, Counts(facets, "technology"));
    }

    [Fact]
    public async Task TestFieldsAreAnsweredOnceInTheirInvariantSpellingAndRequestOrder()
    {
        var facets = await _svc.GetFacetsAsync(null, " LIFECYCLE , impact,lifecycle ");

        Assert.Equal(["lifecycle", "impact"], facets.Select(f => f.Field));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ")]
    [InlineData("impact,hostname")]
    [InlineData("title")]
    public async Task TestAFieldOutsideTheAllowlistOrNoFieldIsRefused(string? fields)
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.GetFacetsAsync(null, fields));
        Assert.Equal("fields", ex.ParameterName);
    }

    [Fact]
    public async Task TestOverLongParametersAreRefused()
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.GetFacetsAsync(new string('a', FindingFilterViewRules.MaxFilterLength + 1), "impact"));
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.GetFacetsAsync(null, string.Join(",", Enumerable.Repeat("impact", 100))));
    }

    /// <summary>The whole filter is built once: a bad term of the very field asked for is a 400, not silently dropped.</summary>
    [Fact]
    public async Task TestTheFilterIsRefusedAsTheListRefusesIt()
    {
        await Assert.ThrowsAsync<GridifyFilteringException>(() => _svc.GetFacetsAsync("lifecycle==Bogus", "lifecycle"));
        await Assert.ThrowsAsync<GridifyFilteringException>(() => _svc.GetFacetsAsync("id==abc", "impact"));
        await Assert.ThrowsAsync<GridifyMapperException>(() => _svc.GetFacetsAsync("nope==1", "impact"));
    }

    /// <summary>The list's entity scope applies: another entity's findings are neither counted nor named.</summary>
    [Fact]
    public async Task TestOnlyTheCallersScopeIsCounted()
    {
        ScopeTo(1);

        var facets = await _svc.GetFacetsAsync(null, "impact,entity,assignee");

        Assert.Equal(new Dictionary<string, int> { ["High"] = 2 }, Counts(facets, "impact"));
        Assert.Equal(new Dictionary<string, int> { ["Payments API"] = 2 }, Counts(facets, "entity"));
        Assert.Equal(new Dictionary<string, int> { ["Ana"] = 1, ["Bruno"] = 1 }, Counts(facets, "assignee"));
    }

    [Fact]
    public async Task TestNoScopeCountsNothing()
    {
        ScopeToNothing();

        var facets = await _svc.GetFacetsAsync(null, "impact");

        Assert.Empty(Assert.Single(facets).Values);
    }

    /// <summary>A clause written with the field's translation belongs to the same field, so the rule drops it too.</summary>
    [Fact]
    public async Task TestTheRuleAlsoDropsTheFieldsTranslatedName()
    {
        var previous = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo("pt-BR");

            var facets = await _svc.GetFacetsAsync("impacto==High,lifecycle==Active", "impact,lifecycle");

            Assert.Equal(new Dictionary<string, int> { ["Critical"] = 2, ["High"] = 1 }, Counts(facets, "impact"));
            Assert.Equal(new Dictionary<string, int> { ["Active"] = 1, ["Verified"] = 1 }, Counts(facets, "lifecycle"));
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = previous;
        }
    }
}
