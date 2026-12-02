using System;
using System.Collections.Generic;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using ServerServices.Integrations.Adoption;
using ServerServices.Integrations.Connectors;
using Xunit;

namespace ServerServices.Tests.Track4.Adoption;

/// <summary>
/// T23 (connector spec S6 §3, §4, §8): the column mapping between <c>tenable_connections</c> and the generic store — the
/// settings JSON from the typed columns, the cursors in the plugin's ISO-8601 encoding, and back again on rollback.
/// </summary>
[TestSubject(typeof(TenableAdoptionMapping))]
public class TenableAdoptionMappingTest
{
    private static TenableConnection Row() => new()
    {
        Id = 3, Name = "Tenable FGV", Product = TenableProduct.VulnerabilityManagement, BaseUrl = "HTTPS://cloud.tenable.com/",
        Enabled = true, SyncIntervalHours = 12, SyncFindings = true, SyncAssets = false, CollectAcr = true, CollectAes = false,
        MinSeverity = 2, InitialWindowDays = 120, IncludeUnlicensed = true,
        FindingsCursor = new DateTime(2026, 11, 30, 8, 15, 42, 512, DateTimeKind.Utc)
    };

    [Fact]
    public void TestEveryDeclaredNonSecretFieldIsWrittenFromItsColumnAndNothingElse()
    {
        var settings = ConnectorDeclaration.ParseSettings(ConnectorDeclaration.Serialize(TenableAdoptionMapping.Settings(Row())));

        Assert.Equal(new Dictionary<string, string>
        {
            ["base_url"] = "https://cloud.tenable.com", ["collect_acr"] = "true", ["collect_aes"] = "false",
            ["include_unlicensed"] = "true", ["initial_window_days"] = "120", ["min_severity"] = "2",
            ["product"] = "VulnerabilityManagement", ["sync_assets"] = "false", ["sync_findings"] = "true"
        }, settings);
    }

    [Fact]
    public void TestACursorBecomesAnIsoInstantToTheSecondAndAnUnsetOneIsAbsent()
    {
        var cursors = TenableAdoptionMapping.Cursors(Row());

        Assert.Equal(new Dictionary<string, string> { ["findings_cursor"] = "2026-11-30T08:15:42Z" }, cursors);
    }

    [Theory]
    [InlineData("2026-11-30T08:15:42Z", "2026-11-30T08:15:42")]
    [InlineData("2026-11-30T08:15:42.123Z", "2026-11-30T08:15:42.123")]
    [InlineData("2026-11-30T05:15:42-03:00", "2026-11-30T08:15:42")]
    public void TestACursorReadsBackAsUtcWhateverZoneItCarries(string text, string expectedUtc)
    {
        var read = TenableAdoptionMapping.ReadCursor(text);

        Assert.Equal(DateTime.Parse(expectedUtc, System.Globalization.CultureInfo.InvariantCulture), read);
        Assert.Equal(DateTimeKind.Utc, read!.Value.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yesterday")]
    [InlineData("2026-11-30 08:15:42")]
    public void TestAnAbsentOrUnreadableCursorIsNullSoTheWindowIsReReadNeverSkipped(string? text) =>
        Assert.Null(TenableAdoptionMapping.ReadCursor(text));

    [Fact]
    public void TestRollbackWritesTheGenericStateBackOntoTheTypedColumns()
    {
        var generic = new IntegrationConnection
        {
            Name = "renamed", EntityId = 9, Enabled = false, SyncIntervalHours = 48,
            SettingsJson = """{"min_severity":"4","sync_assets":"true","collect_aes":"true","product":"VulnerabilityManagement"}""",
            CursorsJson = """{"assets_cursor":"2026-12-01T10:00:00Z","findings_cursor":"garbage"}"""
        };
        var row = Row();

        var readable = TenableAdoptionMapping.CopyToBuiltin(generic,
            new Dictionary<string, string> { ["access_key"] = "enc:v2:new", ["secret_key"] = "vault:v1:3:abc" }, row);

        Assert.True(readable);
        Assert.Equal(("renamed", 9, false, 48), (row.Name, row.EntityId, row.Enabled, row.SyncIntervalHours));
        Assert.Equal((4, true, true), (row.MinSeverity, row.SyncAssets, row.CollectAes));
        // Absent from the settings: the built-in value stays, nothing falls back to a default.
        Assert.Equal((120, true, true), (row.InitialWindowDays, row.IncludeUnlicensed, row.CollectAcr));
        Assert.Equal(("enc:v2:new", "vault:v1:3:abc"), (row.EncryptedAccessKey, row.EncryptedSecretKey));
        Assert.Equal(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), row.AssetsCursor);
        Assert.Null(row.FindingsCursor);
    }

    [Fact]
    public void TestUnreadableSettingsKeepEveryTypedColumnAndAreReported()
    {
        var row = Row();

        var readable = TenableAdoptionMapping.CopyToBuiltin(
            new IntegrationConnection { Name = row.Name, SettingsJson = "not json", CursorsJson = "{}", SyncIntervalHours = 12 },
            new Dictionary<string, string>(), row);

        Assert.False(readable);
        Assert.Equal((2, 120, false), (row.MinSeverity, row.InitialWindowDays, row.SyncAssets));
    }
}
