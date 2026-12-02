using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Auditing;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using ServerServices.Governance;
using ServerServices.Interfaces;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>
/// T7 (connector spec S6 §6): a plugin connector's connection is audited like the Tenable one it replaces — its
/// configuration and its <c>ConfigVersion</c>, never a secret, a cursor or the per-run sync state — and its secrets table is
/// not an audited type at all, so no future secret column can reach the append-only trail by a missed ignore entry.
/// </summary>
[TestSubject(typeof(GovernanceAuditInterceptor))]
public class IntegrationConnectionAuditTest : InMemoryServiceTestBase
{
    private const int ConnectionId = 1001;
    private const string Ciphertext = "enc:v2:SECRET-CIPHERTEXT-0001";
    private const string Cursor = "2026-11-30T12:00:00Z";
    private static readonly DateTime Now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private void SeedConnection() => Seed(ctx => ctx.IntegrationConnections.Add(new IntegrationConnection
    {
        Id = ConnectionId, Kind = "tenable-vm", PluginName = "Fixture", Name = "prod", SyncIntervalHours = 24,
        SettingsJson = """{"min_severity":"high"}""", CursorsJson = $$"""{"assets_cursor":"{{Cursor}}"}""", CreatedAt = Now,
        Secrets = [new IntegrationConnectionSecret { FieldKey = "secret_key", EncryptedValue = Ciphertext, CreatedAt = Now }]
    }));

    private AuditLog[] Rows()
    {
        using var db = OpenContext();
        return db.AuditLogs.OrderBy(a => a.Id).ToArray();
    }

    private static bool Mentions(AuditLog row, string text) =>
        (row.OldValue ?? "").Contains(text) || (row.NewValue ?? "").Contains(text) || row.Field.Contains(text);

    [Fact]
    public void TestTheConnectionIsAuditedAndItsSecretsAreNot()
    {
        Assert.Contains(nameof(IntegrationConnection), GovernanceAuditInterceptor.AuditedTypes);
        Assert.DoesNotContain(nameof(IntegrationConnectionSecret), GovernanceAuditInterceptor.AuditedTypes);
    }

    [Fact]
    public void TestACreatedConnectionIsRecordedWithoutItsSecretOrCursor()
    {
        SeedConnection();

        var rows = Rows();
        var create = Assert.Single(rows, r => r.EntityType == nameof(IntegrationConnection));
        Assert.Equal((AuditLogAction.Create, ConnectionId), (create.Action, create.EntityId));
        Assert.Contains("ConfigVersion=1", create.NewValue);
        Assert.Contains("""SettingsJson={"min_severity":"high"}""", create.NewValue);

        Assert.DoesNotContain(nameof(IntegrationConnection.CursorsJson), create.NewValue);
        Assert.DoesNotContain(rows, r => r.EntityType == nameof(IntegrationConnectionSecret));
        Assert.DoesNotContain(rows, r => Mentions(r, Ciphertext) || Mentions(r, Cursor) || r.Field.StartsWith("Encrypted"));
    }

    /// <summary>A rotation is an operator's write of a secret: it bumps <c>ConfigVersion</c>, which the trail records.</summary>
    [Fact]
    public void TestARotationRecordsTheConfigVersionAndNotTheValue()
    {
        SeedConnection();
        Seed(ctx =>
        {
            var connection = ctx.IntegrationConnections.Include(c => c.Secrets).Single();
            connection.Secrets.Single().EncryptedValue = "enc:v2:ROTATED-0002";
            connection.ConfigVersion++;
            connection.UpdatedAt = Now.AddHours(1);
        });

        var updates = Rows().Where(r => r.Action == AuditLogAction.Update).ToArray();
        var bump = Assert.Single(updates);
        Assert.Equal((nameof(IntegrationConnection), ConnectionId, nameof(IntegrationConnection.ConfigVersion), "1", "2"),
            (bump.EntityType, bump.EntityId, bump.Field, bump.OldValue, bump.NewValue));
        Assert.DoesNotContain(Rows(), r => Mentions(r, "ROTATED") || Mentions(r, Ciphertext));
    }

    /// <summary>The sync writes cursors and run state on every run; none of it is configuration, so none of it is a row.</summary>
    [Fact]
    public void TestASyncWriteOfCursorsAndRunStateLeavesNoRow()
    {
        SeedConnection();
        Seed(ctx =>
        {
            var connection = ctx.IntegrationConnections.Single();
            connection.CursorsJson = """{"assets_cursor":"2026-12-01T00:00:00Z"}""";
            connection.NextDueAt = Now.AddDays(1);
            connection.LastSyncAt = Now;
            connection.LastSyncStatus = IntegrationSyncStatus.Failed;
            connection.LastSyncError = "the connection changed while it ran";
        });

        Assert.DoesNotContain(Rows(), r => r.Action == AuditLogAction.Update);
    }

    [Fact]
    public void TestADeleteIsRecordedWithoutTheSecret()
    {
        SeedConnection();
        Seed(ctx => ctx.IntegrationConnections.Remove(ctx.IntegrationConnections.Include(c => c.Secrets).Single()));

        var rows = Rows();
        var delete = Assert.Single(rows, r => r.Action == AuditLogAction.Delete);
        Assert.Equal((nameof(IntegrationConnection), ConnectionId), (delete.EntityType, delete.EntityId));
        Assert.DoesNotContain(rows, r => r.EntityType == nameof(IntegrationConnectionSecret) || Mentions(r, Ciphertext));
    }

    /// <summary>The trail is integration configuration: global scope reads it, a scoped reader is refused it.</summary>
    [Fact]
    public async Task TestTheTrailIsServedToGlobalScopeOnly()
    {
        SeedConnection();
        var trail = GetService<IAuditTrailService>();

        Assert.True(AuditTrailService.RecordScopes.ContainsKey(nameof(IntegrationConnection)));
        Assert.NotEmpty(await trail.GetForRecordAsync(nameof(IntegrationConnection), ConnectionId));

        ScopeTo(100);
        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            trail.GetForRecordAsync(nameof(IntegrationConnection), ConnectionId));
    }
}
