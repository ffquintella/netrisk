using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Integrations;
using NSubstitute;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.Tenable;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// T11 (connector spec S4 §6, D4): /Tenable over the generic store keeps its DTOs and error codes — a read-only
/// <c>base_url</c> is still <c>base_url_invalid</c>, Security Center still <c>product_not_supported</c> — and the built-in
/// key precedence; a connection of another kind is not a Tenable connection.
/// </summary>
[TestSubject(typeof(TenableConnectorShim))]
public class TenableConnectorShimTest
{
    private readonly IConnectorConnectionService _generic = Substitute.For<IConnectorConnectionService>();

    private static TenableConnectionUpsert Body(string? baseUrl = null, TenableProduct product = TenableProduct.VulnerabilityManagement,
        string? accessKey = "AK", string? accessRef = null, bool clearAccess = false, bool allowInvalid = false) =>
        new("Tenable FGV", product, baseUrl, 8, true, 12, false, true, true, false, 3, 120, true, allowInvalid,
            accessKey, null, accessRef, "vault:v1:3:sk", clearAccess, true);

    private static ConnectorConnectionView View(int id = 1, string kind = TenableConnectorShim.Kind,
        Dictionary<string, string>? settings = null) =>
        new(id, kind, "TenablePlugin", "Tenable FGV", 8, true, 24, settings ?? new Dictionary<string, string>(), true,
            [new ConnectorSecretState("access_key", true, null), new ConnectorSecretState("secret_key", true, "vault:v1:3:sk")],
            2, null, null, null, null);

    [Fact]
    public void TestTheUpsertCarriesEverySettingAndTheBuiltInKeyPrecedence()
    {
        var upsert = TenableConnectorShim.ToUpsert(Body("HTTPS://cloud.tenable.com/", accessRef: "vault:v1:3:ak", clearAccess: true));

        Assert.Equal(TenableConnectorShim.Kind, upsert.Kind);
        Assert.Equal("https://cloud.tenable.com", upsert.Settings![TenableConnectorShim.BaseUrl]);
        Assert.Equal("VulnerabilityManagement", upsert.Settings[TenableConnectorShim.Product]);
        Assert.Equal(("false", "true", "3", "120", "true"), (upsert.Settings["sync_findings"], upsert.Settings["sync_assets"],
            upsert.Settings["min_severity"], upsert.Settings["initial_window_days"], upsert.Settings["include_unlicensed"]));
        Assert.Equal(("vault:v1:3:ak", (string?)null, false), (upsert.Secrets!["access_key"].VaultReference,
            upsert.Secrets["access_key"].Value, upsert.Secrets["access_key"].Clear));
        Assert.Equal("vault:v1:3:sk", upsert.Secrets["secret_key"].VaultReference);
    }

    [Fact]
    public void TestAnOmittedKeyIsKeptAndAnInvalidCertificateIsRefusedAsBefore()
    {
        var keep = TenableConnectorShim.ToUpsert(Body(accessKey: null) with { SecretKeyVaultReference = null, ClearSecretKey = false });
        var refused = Assert.Throws<TenableException>(() => TenableConnectorShim.ToUpsert(Body(allowInvalid: true)));

        Assert.Empty(keep.Secrets!);
        Assert.False(keep.Settings!.ContainsKey(TenableConnectorShim.BaseUrl));
        Assert.Equal(TenableErrors.InvalidParameter, refused.Code);
    }

    [Theory]
    [InlineData(TenableConnectorShim.BaseUrl, TenableErrors.BaseUrlInvalid)]
    [InlineData(TenableConnectorShim.Product, TenableErrors.ProductNotSupported)]
    [InlineData("region", ConnectorErrors.FieldReadOnly)]
    public void TestAReadOnlyRefusalKeepsTheTenableCode(string field, string expected)
    {
        var ex = TenableConnectorShim.ToTenable(new ConnectorConnectionException(400, ConnectorErrors.FieldReadOnly, "ro", field));

        Assert.Equal((400, expected), (ex.Status, ex.Code));
    }

    [Fact]
    public void TestTheViewTakesTheTenableDefaultsAndNeverAKey()
    {
        var view = TenableConnectorShim.ToView(View(settings: new() { ["min_severity"] = "4", ["collect_aes"] = "true" }));

        Assert.Equal((TenableProduct.VulnerabilityManagement, "https://cloud.tenable.com", 4, 90), (view.Product, view.BaseUrl,
            view.MinSeverity, view.InitialWindowDays));
        Assert.Equal((true, true, true, false), (view.SyncFindings, view.SyncAssets, view.CollectAes, view.CollectAcr));
        Assert.Equal((true, true, (string?)null, "vault:v1:3:sk"), (view.HasAccessKey, view.HasSecretKey,
            view.AccessKeyVaultReference, view.SecretKeyVaultReference));
        Assert.False(view.AllowInvalidCertificate);
    }

    [Fact]
    public async Task TestAConnectionOfAnotherKindIsNotATenableConnection()
    {
        _generic.GetConnectionAsync(7, Arg.Any<CancellationToken>()).Returns(View(7, "fixture-vm"));
        var shim = new TenableConnectorShim(_generic);

        var ex = await Assert.ThrowsAsync<TenableException>(() => shim.QueueSyncAsync(7));

        Assert.Equal((404, TenableErrors.NotFound), (ex.Status, ex.Code));
        await _generic.DidNotReceiveWithAnyArgs().QueueSyncAsync(default);
    }

    [Fact]
    public async Task TestTheShimDelegatesToTheGenericStoreAndTranslatesItsRefusals()
    {
        _generic.GetConnectionAsync(1, Arg.Any<CancellationToken>()).Returns(View());
        _generic.GetConnectionsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new List<ConnectorConnectionView>());
        _generic.QueueSyncAsync(1, Arg.Any<CancellationToken>()).Returns(new ConnectorSyncQueuedDto(77));
        _generic.TestConnectionAsync(1, Arg.Any<CancellationToken>()).Returns(new ConnectorTestResultView(false,
            [new ConnectorTestStepView("connector", false, ConnectorConnectionService.DisabledKey, [], "disabled")]));
        _generic.CreateConnectionAsync(Arg.Any<ConnectorConnectionUpsert>(), Arg.Any<CancellationToken>())
            .Returns<Task<ConnectorConnectionView>>(_ => throw new ConnectorConnectionException(409,
                ConnectorErrors.NameTaken, "taken"));
        var shim = new TenableConnectorShim(_generic);

        Assert.Equal(77, (await shim.QueueSyncAsync(1)).LogId);
        var test = await shim.TestConnectionAsync(1);
        var taken = await Assert.ThrowsAsync<TenableException>(() => shim.CreateConnectionAsync(Body()));

        Assert.Equal((false, ConnectorConnectionService.DisabledKey), (test.Success, Assert.Single(test.Steps).MessageKey));
        Assert.Equal((409, TenableErrors.NameTaken), (taken.Status, taken.Code));

        await shim.GetSyncLogAsync(10);
        await shim.GetConnectionsAsync();
        await _generic.Received(1).GetSyncLogAsync(TenableConnectorShim.Kind, 10, Arg.Any<CancellationToken>());
        await _generic.Received(1).GetConnectionsAsync(TenableConnectorShim.Kind, Arg.Any<CancellationToken>());
    }
}
