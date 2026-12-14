using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using DAL.Auditing;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Exceptions;
using ServerServices.Governance;
using ServerServices.Interfaces;
using ServerServices.Tests.Mock;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>
/// T241 (S39 D-17, S40 §7.5): the entity map is in the field-level audit trail — a change of parent (which moves
/// access, T292) and every property value, the risk-context inputs among them — and the trail of an entity is read
/// by a scoped caller only inside their own subtree.
/// </summary>
[TestSubject(typeof(GovernanceAuditInterceptor))]
public class EntityAuditTrailTest : InMemoryServiceTestBase
{
    private const int Org = 1, UnitX = 10, Process = 12, UnitY = 20;

    [ThreadStatic] private static PrincipalDalService? _building;

    private readonly PrincipalDalService _dal;

    public EntityAuditTrailTest() : base(name => _building = new PrincipalDalService(name, new FixedHttpContextAccessor()))
    {
        _dal = _building!;

        _dal.ActAs(new Claim("scope", "global"));
        using var db = _dal.GetContext();
        // The user the principal's Sid names, so the trail's Include of its author finds a row.
        db.Users.Add(new User
        {
            Value = 1, Enabled = true, Name = "scoped", Login = "scoped", Email = "s@x.test", Type = "local",
            Password = "secret"u8.ToArray(), RoleId = 1
        });
        db.Entities.AddRange(NewEntity(Org, null), NewEntity(UnitX, Org), NewEntity(Process, UnitX), NewEntity(UnitY, Org));
        db.EntitiesProperties.Add(new EntitiesProperty
        {
            Id = 500, Entity = Process, Type = RiskContextProperties.Criticality, Name = "criticality-12", Value = "3",
            OldValue = ""
        });
        db.SaveChanges();
    }

    private static Entity NewEntity(int id, int? parent) => new()
    {
        Id = id, DefinitionName = "organizationUnit", DefinitionVersion = "2.6", Status = "active", Parent = parent,
        Created = DateTime.UtcNow, Updated = DateTime.UtcNow
    };

    [Fact]
    public void TestTheEntityMapIsAudited()
    {
        Assert.Contains(nameof(Entity), GovernanceAuditInterceptor.AuditedTypes);
        Assert.Contains(nameof(EntitiesProperty), GovernanceAuditInterceptor.AuditedTypes);
    }

    [Fact]
    public void TestARe_parentAndAPropertyChangeEachWriteAnAttributedRow()
    {
        _dal.ActAs(new Claim("scope", "global"));
        using (var db = _dal.GetContext())
        {
            db.Entities.Single(e => e.Id == Process).Parent = UnitY;
            var criticality = db.EntitiesProperties.Single(p => p.Id == 500);
            criticality.OldValue = criticality.Value;
            criticality.Value = "5";
            db.SaveChanges();
        }

        using var read = _dal.GetContext(bypassEntityScope: true);
        var rows = read.AuditLogs.AsNoTracking().ToList();

        var parent = Assert.Single(rows, r => r.EntityType == nameof(Entity) && r.Field == nameof(Entity.Parent));
        Assert.Equal((Process, "10", "20", AuditLogAction.Update, "scoped"),
            (parent.EntityId, parent.OldValue, parent.NewValue, parent.Action, parent.Actor));

        var value = Assert.Single(rows, r => r.EntityType == nameof(EntitiesProperty) && r.Field == nameof(EntitiesProperty.Value));
        Assert.Equal((500, "3", "5"), (value.EntityId, value.OldValue, value.NewValue));

        // The churn stamp is not a row of its own.
        Assert.DoesNotContain(rows, r => r.EntityType == nameof(Entity) && r.Field == nameof(Entity.Updated));
    }

    [Fact]
    public void TestCreatingAndDeletingAPropertyAreRecorded()
    {
        _dal.ActAs(new Claim("scope", "global"));
        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Add(new EntitiesProperty
            {
                Id = 501, Entity = Process, Type = RiskContextProperties.InternetFacing, Name = "internetFacing-12",
                Value = "true", OldValue = ""
            });
            db.EntitiesProperties.Remove(db.EntitiesProperties.Single(p => p.Id == 500));
            db.SaveChanges();
        }

        using var read = _dal.GetContext(bypassEntityScope: true);
        var rows = read.AuditLogs.AsNoTracking().Where(r => r.EntityType == nameof(EntitiesProperty)).ToList();

        Assert.Contains(rows, r => r.Action == AuditLogAction.Create && r.EntityId == 501 && r.NewValue!.Contains("internetFacing"));
        Assert.Contains(rows, r => r.Action == AuditLogAction.Delete && r.EntityId == 500 && r.OldValue!.Contains("Value=3"));
    }

    private async Task ChangeCriticality()
    {
        _dal.ActAs(new Claim("scope", "global"));
        await using var db = _dal.GetContext();
        db.EntitiesProperties.Single(p => p.Id == 500).Value = "4";
        db.Entities.Single(e => e.Id == Process).Status = "inactive";
        await db.SaveChangesAsync();
    }

    /// <summary>A scoped reader gets the trail of an entity in their subtree (T292), and of its properties.</summary>
    [Fact]
    public async Task TestAScopedReaderReadsTheTrailInsideTheirSubtree()
    {
        await ChangeCriticality();
        _dal.ActAs(new Claim("entity_id", UnitX.ToString()));
        var trail = GetService<IAuditTrailService>();

        Assert.NotEmpty(await trail.GetForRecordAsync(nameof(Entity), Process));
        Assert.NotEmpty(await trail.GetForRecordAsync(nameof(EntitiesProperty), 500));
    }

    /// <summary>...and not of one outside it, though the map itself is readable by every authenticated user.</summary>
    [Fact]
    public async Task TestAScopedReaderIsRefusedTheTrailOutsideTheirSubtree()
    {
        await ChangeCriticality();
        _dal.ActAs(new Claim("entity_id", UnitY.ToString()));
        var trail = GetService<IAuditTrailService>();

        await Assert.ThrowsAsync<DataNotFoundException>(() => trail.GetForRecordAsync(nameof(Entity), Process));
        await Assert.ThrowsAsync<DataNotFoundException>(() => trail.GetForRecordAsync(nameof(EntitiesProperty), 500));
        await Assert.ThrowsAsync<DataNotFoundException>(() => trail.GetForRecordAsync(nameof(Entity), UnitX));
    }

    private const int Person = 30, PersonEmail = 600, PersonPhone = 601, UnitDescription = 602, UnitName = 603;

    private void SeedPersonAndUnitDetails()
    {
        _dal.ActAs(new Claim("scope", "global"));
        using var db = _dal.GetContext();
        db.Entities.Add(new Entity
        {
            Id = Person, DefinitionName = "person", DefinitionVersion = "2.6", Status = "active", Parent = null,
            Created = DateTime.UtcNow, Updated = DateTime.UtcNow
        });
        db.EntitiesProperties.AddRange(
            new EntitiesProperty { Id = PersonEmail, Entity = Person, Type = "email", Name = "email-30", Value = "ana@old.test", OldValue = "" },
            new EntitiesProperty { Id = PersonPhone, Entity = Person, Type = "phoneNumber", Name = "phoneNumber-30", Value = "+55 21 5555-0101", OldValue = "" },
            new EntitiesProperty { Id = UnitDescription, Entity = UnitX, Type = "description", Name = "description-10", Value = "first", OldValue = "" },
            new EntitiesProperty { Id = UnitName, Entity = UnitX, Type = "name", Name = "name-10", Value = "Unit X", OldValue = "" });
        db.SaveChanges();
    }

    private List<AuditLog> PropertyRows(int propertyId)
    {
        using var read = _dal.GetContext(bypassEntityScope: true);
        return read.AuditLogs.AsNoTracking()
            .Where(r => r.EntityType == nameof(EntitiesProperty) && r.EntityId == propertyId)
            .ToList();
    }

    private List<AuditLog> AllRows()
    {
        using var read = _dal.GetContext(bypassEntityScope: true);
        return read.AuditLogs.AsNoTracking().ToList();
    }

    /// <summary>
    /// S68 (T510) replaces the T241/T242 review's exclusion: the product owner decided that a person's contact details are
    /// traceable like any other property (pending DPO and ESI approval, docs/features/entity-history.md). The same save
    /// that the exclusion test drove now writes the email change, old and new, and the phone's deletion with its value,
    /// each attributed — and nothing twice, through the row's OldValue or Name bookkeeping.
    /// </summary>
    [Fact]
    public void TestAPersonsContactDetailsAreRecordedWithTheirActor()
    {
        SeedPersonAndUnitDetails();

        _dal.ActAs(new Claim("scope", "global"));
        using (var db = _dal.GetContext())
        {
            var stored = db.EntitiesProperties.Single(p => p.Id == PersonEmail);
            stored.OldValue = stored.Value;
            stored.Value = "ana@new.test";
            db.EntitiesProperties.Remove(db.EntitiesProperties.Single(p => p.Id == PersonPhone));
            db.SaveChanges();
        }

        var email = Assert.Single(PropertyRows(PersonEmail), r => r.Action == AuditLogAction.Update);
        Assert.Equal((nameof(EntitiesProperty.Value), "ana@old.test", "ana@new.test", "scoped"),
            (email.Field, email.OldValue, email.NewValue, email.Actor));

        var phone = Assert.Single(PropertyRows(PersonPhone), r => r.Action == AuditLogAction.Delete);
        Assert.Equal($"Entity={Person}; Id={PersonPhone}; Type=phoneNumber; Value=+55 21 5555-0101", phone.OldValue);
        Assert.Equal($"entity:{Person}", phone.Field);

        // The seed's creations are recorded too, and the person's own entity row still is.
        Assert.Contains(PropertyRows(PersonEmail), r => r.Action == AuditLogAction.Create && r.NewValue!.EndsWith("Value=ana@old.test"));
        var rows = AllRows();
        Assert.Contains(rows, r => r.EntityType == nameof(Entity) && r.EntityId == Person && r.Action == AuditLogAction.Create);

        // Never a second copy of a value through the row's own bookkeeping columns.
        Assert.DoesNotContain(rows, r => r.EntityType == nameof(EntitiesProperty) &&
                                         r.Field is nameof(EntitiesProperty.OldValue) or nameof(EntitiesProperty.Name));
        Assert.Single(rows, r => (r.OldValue ?? "").Contains("ana@old.test") && r.Action == AuditLogAction.Update);
    }

    /// <summary>...while a criticality change on the same save path is still recorded with both values.</summary>
    [Fact]
    public void TestACriticalityChangeIsStillRecordedWithItsValues()
    {
        _dal.ActAs(new Claim("scope", "global"));
        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Single(p => p.Id == 500).Value = "1";
            db.SaveChanges();
        }

        var value = Assert.Single(PropertyRows(500), r => r.Field == nameof(EntitiesProperty.Value));
        Assert.Equal(("3", "1", AuditLogAction.Update), (value.OldValue, value.NewValue, value.Action));
    }

    /// <summary>
    /// S68 (T510) replaces "only the risk-context inputs and the name": a free-text property of a unit is recorded as its
    /// name is, each with both values.
    /// </summary>
    [Fact]
    public void TestEveryPropertyIsRecorded()
    {
        SeedPersonAndUnitDetails();

        _dal.ActAs(new Claim("scope", "global"));
        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Single(p => p.Id == UnitDescription).Value = "second";
            db.EntitiesProperties.Single(p => p.Id == UnitName).Value = "Unit X (renamed)";
            db.SaveChanges();
        }

        var description = Assert.Single(PropertyRows(UnitDescription), r => r.Field == nameof(EntitiesProperty.Value));
        Assert.Equal(("first", "second"), (description.OldValue, description.NewValue));
        var name = Assert.Single(PropertyRows(UnitName), r => r.Field == nameof(EntitiesProperty.Value));
        Assert.Equal(("Unit X", "Unit X (renamed)"), (name.OldValue, name.NewValue));
    }

    /// <summary>
    /// The DAL/Model drift guard, restated for S68: DAL still cannot reference <see cref="RiskContextProperties"/>, and
    /// what must not drift now is the redaction rule — it may never swallow a risk-context input, the name, or a key of the
    /// shipped configuration (which has no secret-like key today), or the trail would lose a value the spec requires.
    /// </summary>
    [Fact]
    public async Task TestEveryRiskContextAndConfiguredKeyIsRecordedWithItsValue()
    {
        var configuration = await GetService<IEntitiesService>().GetEntitiesConfigurationAsync();
        var configured = configuration.Definitions.Values.SelectMany(d => d.Properties.Keys).ToHashSet();

        Assert.Contains("email", configuration.Definitions["person"].Properties.Keys);
        Assert.Contains("phoneNumber", configuration.Definitions["person"].Properties.Keys);
        Assert.Subset(configured, RiskContextProperties.Names.ToHashSet());

        foreach (var key in configured.Append("name"))
        {
            Assert.False(EntityPropertyTrail.IsRedactedKey(key), $"'{key}' would be recorded without its value");
            Assert.Equal("v", EntityPropertyTrail.Recordable(key, "v"));
        }
    }

    /// <summary>
    /// S68 (T519): a property's create and delete rows name their owning entity in <c>field</c>, which the history seeks
    /// through <c>idx_audit_logs_entity_type_field</c>; an update row keeps the changed column there. The owner field has a
    /// colon, which no CLR property name of an audited type can, so it is never mistaken for a column.
    /// </summary>
    [Fact]
    public void TestAPropertysCreateAndDeleteRowsNameTheirEntityInTheOwnerField()
    {
        _dal.ActAs(new Claim("scope", "global"));
        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Add(new EntitiesProperty
            {
                Id = 702, Entity = UnitY, Type = "description", Name = "description-20", Value = "one", OldValue = ""
            });
            db.SaveChanges();
        }

        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Single(p => p.Id == 702).Value = "two";
            db.SaveChanges();
        }

        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Remove(db.EntitiesProperties.Single(p => p.Id == 702));
            db.SaveChanges();
        }

        var rows = PropertyRows(702).OrderBy(r => r.Id).ToList();
        Assert.Equal(new[] { ($"entity:{UnitY}", AuditLogAction.Create), (nameof(EntitiesProperty.Value), AuditLogAction.Update),
            ($"entity:{UnitY}", AuditLogAction.Delete) }, rows.Select(r => (r.Field, r.Action)));
        Assert.Equal($"entity:{UnitY}", EntityPropertyTrail.OwnerField(UnitY));

        var columns = GovernanceAuditInterceptor.AuditedTypes
            .Select(name => typeof(Entity).Assembly.GetType("DAL.Entities." + name))
            .OfType<Type>()
            .SelectMany(t => t.GetProperties().Select(p => p.Name));
        Assert.DoesNotContain(columns, c => c.StartsWith(EntityPropertyTrail.OwnerFieldPrefix, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("password", true)]
    [InlineData("adminPassword", true)]
    [InlineData("apiKey", true)]
    [InlineData("api_key", true)]
    [InlineData("secretKey", true)]
    [InlineData("accessToken", true)]
    [InlineData("privateKey", true)]
    [InlineData("credential", true)]
    [InlineData("pin", true)]
    [InlineData("passphrase", true)]
    [InlineData("pinned", false)]
    [InlineData("email", false)]
    [InlineData("phoneNumber", false)]
    [InlineData("technicalOwner", false)]
    [InlineData("description", false)]
    [InlineData(null, false)]
    public void TestWhichKeysAreRedacted(string? key, bool redacted)
    {
        Assert.Equal(redacted, EntityPropertyTrail.IsRedactedKey(key));
    }

    /// <summary>A secret-like key is recorded as set, changed and cleared, never with its value (S68, T510).</summary>
    [Fact]
    public void TestASecretLikePropertyIsRecordedWithoutItsValue()
    {
        _dal.ActAs(new Claim("scope", "global"));
        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Add(new EntitiesProperty
            {
                Id = 700, Entity = UnitX, Type = "apiToken", Name = "apiToken-10", Value = "s3cr3t-one", OldValue = ""
            });
            db.SaveChanges();
        }

        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Single(p => p.Id == 700).Value = "s3cr3t-two";
            db.SaveChanges();
        }

        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Remove(db.EntitiesProperties.Single(p => p.Id == 700));
            db.SaveChanges();
        }

        var rows = PropertyRows(700);
        Assert.Equal(new[] { AuditLogAction.Create, AuditLogAction.Update, AuditLogAction.Delete },
            rows.OrderBy(r => r.Id).Select(r => r.Action));
        var update = Assert.Single(rows, r => r.Action == AuditLogAction.Update);
        Assert.Equal((EntityPropertyTrail.RedactedValue, EntityPropertyTrail.RedactedValue), (update.OldValue, update.NewValue));
        Assert.DoesNotContain(AllRows(), r => (r.OldValue ?? "").Contains("s3cr3t") || (r.NewValue ?? "").Contains("s3cr3t"));
    }

    /// <summary>A free-text value is cut at the cap and marked with its length, on a change and in a create dump.</summary>
    [Fact]
    public void TestALongValueIsCappedAndMarked()
    {
        var first = new string('a', EntityPropertyTrail.MaxValueLength + 976);
        var second = new string('b', 5000);

        _dal.ActAs(new Claim("scope", "global"));
        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Add(new EntitiesProperty
            {
                Id = 701, Entity = UnitX, Type = "description", Name = "description-10", Value = first, OldValue = ""
            });
            db.SaveChanges();
        }

        using (var db = _dal.GetContext())
        {
            db.EntitiesProperties.Single(p => p.Id == 701).Value = second;
            db.SaveChanges();
        }

        var rows = PropertyRows(701);
        var update = Assert.Single(rows, r => r.Action == AuditLogAction.Update);
        Assert.True(EntityPropertyTrail.TryReadTruncation(update.NewValue, out var kept, out var length));
        Assert.Equal((new string('b', EntityPropertyTrail.MaxValueLength), 5000), (kept, length));
        Assert.True(EntityPropertyTrail.TryReadTruncation(update.OldValue, out _, out var oldLength));
        Assert.Equal(first.Length, oldLength);

        var create = Assert.Single(rows, r => r.Action == AuditLogAction.Create);
        Assert.True(create.NewValue!.Length < first.Length);
        Assert.EndsWith($"[truncated: {first.Length} characters]", create.NewValue);
    }

    [Theory]
    [InlineData("short", false, "short", 0)]
    [InlineData("", false, "", 0)]
    [InlineData("abc… [truncated: 9000 characters]", true, "abc", 9000)]
    [InlineData("abc… [truncated: lots characters]", false, "abc… [truncated: lots characters]", 0)]
    public void TestATruncationMarkerReadsBack(string stored, bool truncated, string kept, int length)
    {
        Assert.Equal((truncated, kept, length),
            (EntityPropertyTrail.TryReadTruncation(stored, out var k, out var l), k, l));
    }

    /// <summary>
    /// S68 (T512): an ambient change set makes every save on every context one correlation id — an /Entities request
    /// saves the entity and each property through separate contexts. Without it each save has its own; a context's own
    /// id (the risk-context batch) still wins over it.
    /// </summary>
    [Fact]
    public void TestSavesInsideAChangeSetShareOneCorrelationId()
    {
        _dal.ActAs(new Claim("scope", "global"));
        void ChangeCriticalityTo(string value, string? own = null)
        {
            using var db = _dal.GetContext();
            if (own is not null) db.AuditCorrelationId = own;
            db.EntitiesProperties.Single(p => p.Id == 500).Value = value;
            db.SaveChanges();
        }

        string? scopeId;
        using (AuditCorrelation.Begin())
        {
            scopeId = AuditCorrelation.CurrentId;
            ChangeCriticalityTo("4");
            using (var db = _dal.GetContext())
            {
                db.Entities.Single(e => e.Id == Process).Status = "inactive";
                db.SaveChanges();
            }

            ChangeCriticalityTo("2", own: "batch-1");
        }

        Assert.Null(AuditCorrelation.CurrentId);
        ChangeCriticalityTo("1");
        ChangeCriticalityTo("5");

        var rows = AllRows().Where(r => r.Field is nameof(EntitiesProperty.Value) or nameof(Entity.Status))
            .OrderBy(r => r.Id).ToList();
        Assert.Equal(5, rows.Count);
        Assert.NotNull(scopeId);
        Assert.Equal(new[] { scopeId, scopeId, "batch-1" }, rows.Take(3).Select(r => r.CorrelationId));
        Assert.NotEqual(rows[3].CorrelationId, rows[4].CorrelationId);
        Assert.DoesNotContain(rows.Skip(3), r => r.CorrelationId == scopeId);
    }

    [Fact]
    public async Task TestAnUnrestrictedReaderReadsEveryEntitysTrail()
    {
        await ChangeCriticality();
        _dal.ActAs(new Claim("scope", "global"));

        Assert.NotEmpty(await GetService<IAuditTrailService>().GetForRecordAsync(nameof(Entity), Process));
    }
}
