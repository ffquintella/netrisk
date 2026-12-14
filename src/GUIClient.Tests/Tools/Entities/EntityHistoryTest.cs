using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using DAL.Auditing;
using GUIClient.Tests.Resources;
using GUIClient.Tools.Entities;
using JetBrains.Annotations;
using Model.Entities;
using Xunit;

namespace GUIClient.Tests.Tools.Entities;

/// <summary>
/// S68 (T514): what the Entities screen's History dialog lists — one row per change, the property by its label, values
/// readable (names for ids, labels for choices, Yes/No, a capped or withheld value said so), one change-set number per
/// save, the record's own create/delete summarised — and its filters and error messages.
/// </summary>
[TestSubject(typeof(EntityHistory))]
public class EntityHistoryTest
{
    private static readonly DateTime T0 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static readonly EntityDefinition Person = new()
    {
        Properties = new Dictionary<string, EntityType>
        {
            ["name"] = new() { Type = "String", Label = "Name" },
            ["email"] = new() { Type = "String", Label = "Email" },
            ["phoneNumber"] = new() { Type = "String", Label = "Phone Number" },
            ["linkStatus"] = new()
            {
                Type = "Choice", Label = "Link Status",
                Options = [new() { Value = "active", Label = "Active" }, new() { Value = "left", Label = "Has Left" }]
            },
            ["internetFacing"] = new() { Type = "Boolean", Label = "Internet Facing" },
            ["team"] = new() { Type = "Definition(team)", Label = "Team" }
        }
    };

    /// <summary>The localizer as "[key]", so a test sees which resource each label came from.</summary>
    private static EntityHistoryContext Context(EntityDefinition? definition = null) => new()
    {
        Definition = definition ?? Person,
        Localize = key => key switch
        {
            "EntityHistoryTruncatedFMT" => "(cut, {0})",
            _ => "[" + key + "]"
        },
        EntityName = id => id switch { 10 => "Unit X", 20 => "Unit Y", 31 => "Blue team", _ => null },
        FormatTime = at => at.ToString("HH:mm") + (at.Kind == DateTimeKind.Utc ? "Z" : "?")
    };

    private static EntityHistoryEntryDto Entry(int minutes, string action, string property, string? oldValue,
        string? newValue, string? correlation, string actor = "ana", string? justification = null) =>
        new(T0.AddMinutes(minutes), action, property, oldValue, newValue, actor, correlation, justification);

    [Fact]
    public void TestEachSaveIsOneChangeSetNumberedOldestFirst()
    {
        var rows = EntityHistory.Present(
        [
            Entry(20, "Update", "Parent", "10", "20", "c3"),
            Entry(20, "Update", "Status", "active", "inactive", "c3"),
            Entry(10, "Update", "email", "a@x.invalid", "b@x.invalid", "c2"),
            Entry(10, "Delete", "phoneNumber", "+55 21 5555-0101", null, "c2"),
            Entry(5, "Update", "name", "Ana", "Ana Lima", null),
            Entry(0, "Create", "", null, "DefinitionName=person; Id=7; Parent=10; Status=active", "c1")
        ], Context());

        Assert.Equal(new[] { 4, 4, 3, 3, 2, 1 }, rows.Select(r => r.ChangeSet));
        Assert.Equal("12:20Z", rows[0].When);
    }

    [Fact]
    public void TestPropertiesReadByTheirLabelAndEntityColumnsByTheirResource()
    {
        var context = Context();

        Assert.Equal("[Email]", EntityHistory.PropertyLabel("email", context));
        Assert.Equal("[Phone Number]", EntityHistory.PropertyLabel("phoneNumber", context));
        Assert.Equal("[Parent]", EntityHistory.PropertyLabel("Parent", context));
        Assert.Equal("[Type]", EntityHistory.PropertyLabel("DefinitionName", context));
        Assert.Equal("[EntityHistoryRecord]", EntityHistory.PropertyLabel("", context));
        // A key the definition no longer declares still reads, as itself.
        Assert.Equal("retiredKey", EntityHistory.PropertyLabel("retiredKey", context));
    }

    [Theory]
    [InlineData("Parent", "10", "Unit X (#10)")]
    [InlineData("Parent", "99", "99")]
    [InlineData("team", "31", "Blue team (#31)")]
    [InlineData("internetFacing", "true", "[Yes]")]
    [InlineData("internetFacing", "false", "[No]")]
    [InlineData("linkStatus", "left", "[Has Left]")]
    [InlineData("linkStatus", "unknown", "unknown")]
    [InlineData("email", "ana@x.invalid", "ana@x.invalid")]
    [InlineData("email", null, "—")]
    [InlineData("email", "", "—")]
    [InlineData("apiToken", EntityPropertyTrail.RedactedValue, "[EntityHistoryRedacted]")]
    public void TestAValueIsShownReadably(string key, string? value, string shown)
    {
        Assert.Equal(shown, EntityHistory.FormatValue(key, value, Context()));
    }

    [Fact]
    public void TestACappedValueSaysItWasTruncatedAndHowLongItWas()
    {
        var stored = EntityPropertyTrail.Recordable("description", new string('x', 3000));

        var shown = EntityHistory.FormatValue("description", stored, Context());

        Assert.Equal(new string('x', EntityPropertyTrail.MaxValueLength) + " (cut, 3000)", shown);
    }

    [Fact]
    public void TestTheRecordsOwnCreateAndDeleteAreSummarised()
    {
        var rows = EntityHistory.Present(
        [
            Entry(9, "Delete", "", "Created=2026-12-01T09:00:00; DefinitionName=person; Id=7; Parent=20; Status=inactive", null, "d"),
            Entry(0, "Create", "", null, "Created=2026-12-01T09:00:00; CreatedBy=1; DefinitionName=person; Id=7; Parent=10; Status=active", "c")
        ], Context());

        Assert.Equal(("[AuditActionDelete]", "[EntityHistoryRecord]", "[Type]: [person] · [Parent]: Unit Y (#20) · [Status]: inactive", "—"),
            (rows[0].Action, rows[0].Property, rows[0].OldValue, rows[0].NewValue));
        Assert.Equal(("[AuditActionCreate]", "—", "[Type]: [person] · [Parent]: Unit X (#10) · [Status]: active"),
            (rows[1].Action, rows[1].OldValue, rows[1].NewValue));
        Assert.Equal("—", EntityHistory.SummarizeRecord("Id=7", Context()));
    }

    [Fact]
    public void TestAJustificationAndTheActorAreCarriedAndAnUnspecifiedInstantIsUtc()
    {
        var unspecified = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Unspecified);
        var row = Assert.Single(EntityHistory.Present(
            [new EntityHistoryEntryDto(unspecified, "Update", "criticality", "3", "5", "maria", "b1", "BIA review 2026")],
            Context()));

        Assert.Equal(("maria", "BIA review 2026", "[AuditActionUpdate]", DateTimeKind.Utc, "12:00Z"),
            (row.Actor, row.Reason, row.Action, row.OccurredAtUtc.Kind, row.When));
    }

    [Fact]
    public void TestTheFiltersKeepAPropertyAndAnActor()
    {
        var rows = EntityHistory.Present(
        [
            Entry(3, "Update", "email", "a", "b", "c3", actor: "ana"),
            Entry(2, "Update", "name", "A", "B", "c2", actor: "bruno"),
            Entry(1, "Update", "email", "z", "a", "c1", actor: "bruno")
        ], Context());

        Assert.Equal(new[] { "[Email]", "[Name]" }, EntityHistory.Properties(rows));
        Assert.Equal(new[] { "ana", "bruno" }, EntityHistory.Actors(rows));
        Assert.Equal(2, EntityHistory.Filter(rows, "[Email]", null).Count);
        Assert.Single(EntityHistory.Filter(rows, "[Email]", "bruno"));
        Assert.Empty(EntityHistory.Filter(rows, "[Name]", "ana"));
        Assert.Equal(3, EntityHistory.Filter(rows, null, "").Count);
    }

    [Fact]
    public void TestNothingRecordedIsAnEmptyList()
    {
        Assert.Empty(EntityHistory.Present([], Context()));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, null, "EntityHistoryForbiddenMSG")]
    [InlineData(null, EntityRiskContextErrors.HistoryRequiresPermission, "EntityHistoryForbiddenMSG")]
    [InlineData(HttpStatusCode.NotFound, null, "EntityHistoryNotFoundMSG")]
    [InlineData(HttpStatusCode.BadRequest, EntityRiskContextErrors.EntityNotFound, "EntityHistoryNotFoundMSG")]
    [InlineData(HttpStatusCode.InternalServerError, null, "EntityHistoryLoadErrorMSG")]
    [InlineData(null, null, "EntityHistoryLoadErrorMSG")]
    public void TestALoadFailureNamesItsCause(HttpStatusCode? status, string? code, string key)
    {
        Assert.Equal(key, EntityHistory.ErrorKey(status, code));
    }

    /// <summary>src/GUIClient/Resources/<paramref name="file"/>, found from this file two folders below the test project.</summary>
    private static string ResourcePath(string file, [CallerFilePath] string thisFile = "")
    {
        var src = new FileInfo(thisFile).Directory!.Parent!.Parent!.Parent!.FullName;
        return Path.Combine(src, "GUIClient", "Resources", file);
    }

    /// <summary>The keys this type asks the localizer for are computed, so the literal scan cannot see them.</summary>
    [Fact]
    public void TestEveryResourceKeyResolvesInAllThreeFiles()
    {
        foreach (var file in EntityConfigurationSchema.ResourceFiles)
        {
            var declared = XDocument.Load(ResourcePath(file)).Root!.Elements("data")
                .Select(d => d.Attribute("name")?.Value).ToHashSet(StringComparer.Ordinal);

            var missing = EntityHistory.ResourceKeys.Where(k => !declared.Contains(k)).ToList();
            Assert.True(missing.Count == 0, $"{file} lacks: {string.Join(", ", missing)}");
        }
    }
}
