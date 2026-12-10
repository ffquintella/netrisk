using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Model.Entities;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// Entity-configuration 2.8 (T497): a person's link with its parent entity — <c>linkType</c> (a fixed list),
/// <c>linkStatus</c> (active or left, default active) and <c>leftAt</c> (a date accepted only while left, never after
/// today) — stored as ordinary properties, and the two generic property types (<c>Choice</c>, <c>Date</c>) and the
/// <c>onlyWhen</c> condition the server validates them with. Reads the real <c>EntitiesConfiguration.yaml</c>.
/// </summary>
[TestSubject(typeof(EntitiesService))]
public class EntitiesPersonLinkTest : InMemoryServiceTestBase
{
    private readonly IEntitiesService _svc;

    public EntitiesPersonLinkTest()
    {
        _svc = GetService<IEntitiesService>();
    }

    private async Task<EntitiesConfiguration> Config() => await _svc.GetEntitiesConfigurationAsync();

    private static EntitiesPropertyDto Dto(string type, string value) => new() { Type = type, Value = value, Name = type };

    private static string Today() => EntityPropertyTypes.FormatDate(DateOnly.FromDateTime(DateTime.UtcNow));

    private static string DaysFromToday(int days) =>
        EntityPropertyTypes.FormatDate(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(days));

    private void Validate(params EntitiesPropertyDto[] properties) =>
        _svc.ValidatePropertyList(PersonLink.Definition, [Dto("name", "Ana"), .. properties]);

    private void Refused(params EntitiesPropertyDto[] properties) =>
        Assert.Throws<Exception>(() => Validate(properties));

    #region The schema

    [Fact]
    public async Task TestThePersonDeclaresTheLinkTypeAsAnOptionalChoiceOfTheFixedList()
    {
        var linkType = (await Config()).Definitions[PersonLink.Definition].Properties[PersonLink.LinkTypeProperty];

        Assert.Equal(EntityPropertyTypes.Choice, linkType.Type);
        Assert.True(linkType.Nullable);
        Assert.False(linkType.Multiple);
        Assert.Equal(PersonLink.LinkTypes, linkType.Options!.Select(o => o.Value));
        Assert.Null(EntityPropertyTypes.DefaultOf(linkType));
    }

    [Fact]
    public async Task TestThePersonDeclaresTheLinkStatusAsActiveOrLeftDefaultingToActive()
    {
        var linkStatus = (await Config()).Definitions[PersonLink.Definition].Properties[PersonLink.LinkStatusProperty];

        Assert.Equal(EntityPropertyTypes.Choice, linkStatus.Type);
        Assert.True(linkStatus.Nullable);
        Assert.Equal([PersonLink.Active, PersonLink.Left], linkStatus.Options!.Select(o => o.Value));
        Assert.Equal(PersonLink.Active, EntityPropertyTypes.DefaultOf(linkStatus));
    }

    [Fact]
    public async Task TestThePersonDeclaresTheLeavingDateOnlyWhileLeftAndNeverInTheFuture()
    {
        var leftAt = (await Config()).Definitions[PersonLink.Definition].Properties[PersonLink.LeftAtProperty];

        Assert.Equal(EntityPropertyTypes.Date, leftAt.Type);
        Assert.True(leftAt.Nullable);
        Assert.False(leftAt.AllowFuture);
        Assert.Equal(PersonLink.LinkStatusProperty, leftAt.OnlyWhen!.Property);
        Assert.Equal(PersonLink.Left, leftAt.OnlyWhen.Value);
    }

    /// <summary>
    /// A misconfigured definition would fail only when someone saves: a Choice with no options refuses every value, and a
    /// condition naming an unknown property or value is never met. Checked over every definition the file declares.
    /// </summary>
    [Fact]
    public async Task TestEveryChoiceAndConditionTheConfigurationDeclaresIsUsable()
    {
        foreach (var (definitionName, definition) in (await Config()).Definitions)
        foreach (var (key, type) in definition.Properties)
        {
            if (type.Type == EntityPropertyTypes.Choice)
            {
                Assert.True(type.Options is { Count: > 0 }, $"{definitionName}.{key} offers no options");
                var values = type.Options!.Select(o => o.Value).ToList();
                Assert.All(values, v => Assert.False(string.IsNullOrWhiteSpace(v), $"{definitionName}.{key}"));
                Assert.Equal(values.Count, values.Distinct(StringComparer.Ordinal).Count());
                Assert.All(type.Options!, o => Assert.False(string.IsNullOrWhiteSpace(o.Label), $"{definitionName}.{key}"));
                Assert.All(values, v => Assert.True(v.Length <= type.MaxSize, $"{definitionName}.{key}: {v} > maxSize"));
            }
            else
            {
                Assert.Null(type.Options);
            }

            if (type.OnlyWhen is { } condition)
            {
                Assert.True(definition.Properties.TryGetValue(condition.Property, out var controlling),
                    $"{definitionName}.{key} depends on undeclared {condition.Property}");
                Assert.False(controlling!.Multiple);
                if (controlling.Type == EntityPropertyTypes.Choice)
                    Assert.True(EntityPropertyTypes.IsAllowedChoice(controlling, condition.Value),
                        $"{definitionName}.{key} waits for a value {condition.Property} cannot hold");
            }
        }
    }

    #endregion

    #region Validation

    [Fact]
    public void TestAPersonSavedBeforeTheLinkPropertiesStillValidates()
    {
        Validate();
        Validate(Dto("email", "ana@example.org"));
    }

    [Theory]
    [InlineData("employee")]
    [InlineData("intern")]
    [InlineData("outsourced")]
    [InlineData("contractor")]
    [InlineData("other")]
    public void TestEveryLinkTypeOfTheListIsAccepted(string linkType)
    {
        Validate(Dto(PersonLink.LinkTypeProperty, linkType), Dto(PersonLink.LinkStatusProperty, PersonLink.Active));
    }

    [Theory]
    [InlineData("volunteer")]
    [InlineData("Employee")]  // ordinal: the stored key, not its label
    [InlineData(" employee")]
    [InlineData("")]
    public void TestALinkTypeOutsideTheListIsRefused(string linkType)
    {
        Refused(Dto(PersonLink.LinkTypeProperty, linkType));
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("saiu")]
    [InlineData("")]
    public void TestALinkStatusOtherThanActiveOrLeftIsRefused(string status)
    {
        Refused(Dto(PersonLink.LinkStatusProperty, status));
    }

    [Fact]
    public void TestALinkTypeWithNoValueIsRefusedRatherThanCrashing()
    {
        Assert.Throws<Exception>(() => _svc.ValidatePropertyList(PersonLink.Definition,
            [Dto("name", "Ana"), new EntitiesPropertyDto { Type = PersonLink.LinkTypeProperty, Value = null!, Name = "x" }]));
    }

    [Fact]
    public void TestAPersonWhoLeftIsAcceptedWithOrWithoutTheDate()
    {
        Validate(Dto(PersonLink.LinkStatusProperty, PersonLink.Left));
        Validate(Dto(PersonLink.LinkStatusProperty, PersonLink.Left), Dto(PersonLink.LeftAtProperty, "2025-03-31"));
        Validate(Dto(PersonLink.LinkStatusProperty, PersonLink.Left), Dto(PersonLink.LeftAtProperty, Today()));
    }

    [Fact]
    public void TestALeavingDateWhileActiveIsRefused()
    {
        Refused(Dto(PersonLink.LinkStatusProperty, PersonLink.Active), Dto(PersonLink.LeftAtProperty, "2025-03-31"));
    }

    /// <summary>No status recorded reads as the default, active — so a date alone is refused, not taken as "left".</summary>
    [Fact]
    public void TestALeavingDateWithNoStatusIsRefusedBecauseTheDefaultIsActive()
    {
        Refused(Dto(PersonLink.LeftAtProperty, "2025-03-31"));
    }

    [Theory]
    [InlineData("31/03/2025")]
    [InlineData("2025-3-31")]
    [InlineData("2025-02-30")]
    [InlineData("2025-03-31T00:00:00")]
    [InlineData("yesterday")]
    public void TestALeavingDateNotWrittenAsAValidIsoDayIsRefused(string date)
    {
        Refused(Dto(PersonLink.LinkStatusProperty, PersonLink.Left), Dto(PersonLink.LeftAtProperty, date));
    }

    [Fact]
    public void TestALeavingDateInTheFutureIsRefused()
    {
        Refused(Dto(PersonLink.LinkStatusProperty, PersonLink.Left), Dto(PersonLink.LeftAtProperty, DaysFromToday(30)));
        // +2, not +1, past the tolerance: a run that straddles midnight UTC must not move the boundary onto the value.
        Refused(Dto(PersonLink.LinkStatusProperty, PersonLink.Left),
            Dto(PersonLink.LeftAtProperty, DaysFromToday(EntityPropertyTypes.FutureToleranceDays + 2)));
    }

    /// <summary>A user east of UTC enters their own today while the server's UTC date is still yesterday.</summary>
    [Fact]
    public void TestTomorrowInUtcIsToleratedForAUserAheadOfUtc()
    {
        Validate(Dto(PersonLink.LinkStatusProperty, PersonLink.Left),
            Dto(PersonLink.LeftAtProperty, DaysFromToday(EntityPropertyTypes.FutureToleranceDays)));
    }

    #endregion

    #region The PUT path (ReplaceProperties validates the complete set itself)

    private Entity NewPerson() => _svc.CreateInstance(1, PersonLink.Definition);

    private string? Stored(Entity entity, string type) =>
        _svc.GetEntity(entity.Id).EntitiesProperties.FirstOrDefault(p => p.Type == type)?.Value;

    [Fact]
    public void TestReplacePropertiesStoresTheLinkAndTheLeavingDate()
    {
        var person = NewPerson();

        _svc.ReplaceProperties(person, [
            Dto("name", "Ana"), Dto(PersonLink.LinkTypeProperty, "intern"),
            Dto(PersonLink.LinkStatusProperty, PersonLink.Left), Dto(PersonLink.LeftAtProperty, "2025-03-31")
        ]);

        Assert.Equal("intern", Stored(person, PersonLink.LinkTypeProperty));
        Assert.Equal(PersonLink.Left, Stored(person, PersonLink.LinkStatusProperty));
        Assert.Equal("2025-03-31", Stored(person, PersonLink.LeftAtProperty));
    }

    [Fact]
    public void TestReplacePropertiesRefusesALeavingDateWhileActiveAndWritesNothing()
    {
        var person = NewPerson();

        Assert.Throws<Exception>(() => _svc.ReplaceProperties(person, [
            Dto("name", "Ana"), Dto(PersonLink.LinkStatusProperty, PersonLink.Active),
            Dto(PersonLink.LeftAtProperty, "2025-03-31")
        ]));

        Assert.Empty(_svc.GetEntity(person.Id).EntitiesProperties);
    }

    [Fact]
    public void TestReplacePropertiesRefusesAnUnknownLinkType()
    {
        var person = NewPerson();

        Assert.Throws<Exception>(() => _svc.ReplaceProperties(person, [
            Dto("name", "Ana"), Dto(PersonLink.LinkTypeProperty, "volunteer")
        ]));
    }

    /// <summary>The form leaves the date out when the person is set back to active; absent means cleared.</summary>
    [Fact]
    public void TestAPersonSetBackToActiveLosesItsLeavingDate()
    {
        var person = NewPerson();
        _svc.ReplaceProperties(person, [
            Dto("name", "Ana"), Dto(PersonLink.LinkStatusProperty, PersonLink.Left),
            Dto(PersonLink.LeftAtProperty, "2025-03-31")
        ]);

        _svc.ReplaceProperties(person, [Dto("name", "Ana"), Dto(PersonLink.LinkStatusProperty, PersonLink.Active)]);

        Assert.Equal(PersonLink.Active, Stored(person, PersonLink.LinkStatusProperty));
        Assert.Null(Stored(person, PersonLink.LeftAtProperty));
    }

    #endregion

    #region The shared rules

    [Fact]
    public void TestAConditionNamingAnUndeclaredPropertyIsNeverMet()
    {
        var definition = new EntityDefinition
        {
            Properties = new Dictionary<string, EntityType>
            {
                ["leftAt"] = new() { Type = EntityPropertyTypes.Date, OnlyWhen = new() { Property = "missing", Value = "x" } }
            }
        };

        Assert.False(EntityPropertyTypes.IsConditionMet(definition, definition.Properties["leftAt"], _ => "x"));
    }

    [Fact]
    public void TestAChoiceDefaultOutsideItsListCountsAsNoDefault()
    {
        var type = new EntityType
        {
            Type = EntityPropertyTypes.Choice, DefaultValue = "unknown",
            Options = [new EntityTypeOption { Value = "a", Label = "A" }]
        };

        Assert.Null(EntityPropertyTypes.DefaultOf(type));
    }

    [Fact]
    public void TestOnlyAPersonWhoseStatusIsLeftHasLeft()
    {
        Assert.True(PersonLink.HasLeft("person", [("name", "Ana"), ("linkStatus", "left")]));
        Assert.False(PersonLink.HasLeft("person", [("name", "Ana"), ("linkStatus", "active")]));
        Assert.False(PersonLink.HasLeft("person", [("name", "Ana")]));
        // Another definition with a property of the same name is not a person who left.
        Assert.False(PersonLink.HasLeft("team", [("linkStatus", "left")]));
    }

    #endregion
}
