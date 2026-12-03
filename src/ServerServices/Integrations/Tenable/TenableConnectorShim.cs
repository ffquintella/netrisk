using System.Globalization;
using DAL.Entities;
using Model.Integrations;
using ServerServices.Integrations.Connectors;

namespace ServerServices.Integrations.Tenable;

/// <summary>
/// /Tenable over the generic store (connector spec S4 §6, D4; T11), used only while the engine switch of <c>tenable-vm</c>
/// is <c>plugin</c>: the same routes, DTOs and error codes, translated to the settings map and secret fields the Tenable
/// connector declares (S3 §1). Removal condition: a release after the built-in connector is retired (T25).
/// </summary>
public sealed class TenableConnectorShim(IConnectorConnectionService connections) : ITenableEndpoints
{
    public const string Kind = ConnectorIntegrationKinds.TenableVm;

    // The field keys of S3 §1.
    public const string AccessKey = "access_key", SecretKey = "secret_key", BaseUrl = "base_url", Product = "product";
    public const string SyncAssets = "sync_assets", SyncFindings = "sync_findings", MinSeverity = "min_severity";
    public const string InitialWindowDays = "initial_window_days", CollectAcr = "collect_acr", CollectAes = "collect_aes";
    public const string IncludeUnlicensed = "include_unlicensed";

    // The S3 §1 defaults of a flag that is not stored; the readers of S6 §5 share them (TenableConnectionStore).
    public const bool DefaultSyncFindings = true, DefaultSyncAssets = true, DefaultCollectAcr = false, DefaultCollectAes = false;

    public async Task<List<TenableConnectionView>> GetConnectionsAsync(CancellationToken ct = default) =>
        (await Translate(() => connections.GetConnectionsAsync(Kind, ct))).Select(ToView).ToList();

    public async Task<TenableConnectionView> GetConnectionAsync(int id, CancellationToken ct = default) =>
        ToView(await OwnAsync(id, ct));

    public async Task<TenableConnectionView> CreateConnectionAsync(TenableConnectionUpsert request,
        CancellationToken ct = default) =>
        ToView(await Translate(() => connections.CreateConnectionAsync(ToUpsert(request), ct)));

    public async Task<TenableConnectionView> UpdateConnectionAsync(int id, TenableConnectionUpsert request,
        CancellationToken ct = default)
    {
        await OwnAsync(id, ct);
        return ToView(await Translate(() => connections.UpdateConnectionAsync(id, ToUpsert(request), ct)));
    }

    public async Task DeleteConnectionAsync(int id, CancellationToken ct = default)
    {
        await OwnAsync(id, ct);
        await Translate(async () =>
        {
            await connections.DeleteConnectionAsync(id, ct);
            return true;
        });
    }

    public async Task<TenableTestResult> TestConnectionAsync(int id, CancellationToken ct = default)
    {
        await OwnAsync(id, ct);
        var result = await Translate(() => connections.TestConnectionAsync(id, ct));
        return new TenableTestResult(result.Success,
            result.Steps.Select(s => new TenableTestStepDto(s.StepKey, s.Passed, s.MessageKey, s.Detail)).ToList());
    }

    public async Task<TenableSyncQueuedDto> QueueSyncAsync(int id, CancellationToken ct = default)
    {
        await OwnAsync(id, ct);
        return new TenableSyncQueuedDto((await Translate(() => connections.QueueSyncAsync(id, ct))).LogId);
    }

    public Task<List<IntegrationSyncLog>> GetSyncLogAsync(int limit = 50, CancellationToken ct = default) =>
        Translate(() => connections.GetSyncLogAsync(Kind, limit, ct));

    // --- translation -------------------------------------------------------------------------------------------------------

    /// <summary>A connection of another kind is not a Tenable connection: 404, as the built-in service answers.</summary>
    private async Task<ConnectorConnectionView> OwnAsync(int id, CancellationToken ct)
    {
        var view = await Translate(() => connections.GetConnectionAsync(id, ct));
        return view.Kind == Kind ? view : throw TenableException.NotFound($"Tenable connection {id} was not found.");
    }

    /// <summary>The generic refusal as /Tenable's: a read-only <c>base_url</c> or <c>product</c> keeps its old code.</summary>
    public static async Task<T> Translate<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (ConnectorConnectionException ex)
        {
            throw ToTenable(ex);
        }
    }

    public static TenableException ToTenable(ConnectorConnectionException ex)
    {
        var code = ex.Code == ConnectorErrors.FieldReadOnly
            ? ex.Field switch
            {
                BaseUrl => TenableErrors.BaseUrlInvalid,
                Product => TenableErrors.ProductNotSupported,
                _ => ex.Code
            }
            : ex.Code;
        return new TenableException(ex.Status, code, ex.Message);
    }

    /// <summary>
    /// The built-in request as a generic upsert. The built-in key precedence is kept (a reference wins over a typed key, a
    /// typed key over a clear), and an equivalent spelling of the fixed URL is sent as the declared value.
    /// </summary>
    public static ConnectorConnectionUpsert ToUpsert(TenableConnectionUpsert request)
    {
        if (request is null) throw TenableException.BadRequest(TenableErrors.InvalidParameter, "A body is required.");
        if (request.AllowInvalidCertificate)
            throw TenableException.BadRequest(TenableErrors.InvalidParameter,
                "Accepting an invalid certificate is a Security Center option (T269), never Vulnerability Management's.");

        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [Product] = request.Product.ToString(),
            [SyncAssets] = Flag(request.SyncAssets),
            [SyncFindings] = Flag(request.SyncFindings),
            [MinSeverity] = request.MinSeverity.ToString(CultureInfo.InvariantCulture),
            [InitialWindowDays] = request.InitialWindowDays.ToString(CultureInfo.InvariantCulture),
            [CollectAcr] = Flag(request.CollectAcr),
            [CollectAes] = Flag(request.CollectAes),
            [IncludeUnlicensed] = Flag(request.IncludeUnlicensed)
        };

        var url = request.BaseUrl?.Trim();
        if (!string.IsNullOrEmpty(url))
            settings[BaseUrl] = string.Equals(url.TrimEnd('/'), TenableClient.VulnerabilityManagementUrl,
                StringComparison.OrdinalIgnoreCase)
                ? TenableClient.VulnerabilityManagementUrl
                : url;

        var secrets = new Dictionary<string, ConnectorSecretInput>(StringComparer.Ordinal);
        AddKey(secrets, AccessKey, request.AccessKey, request.AccessKeyVaultReference, request.ClearAccessKey);
        AddKey(secrets, SecretKey, request.SecretKey, request.SecretKeyVaultReference, request.ClearSecretKey);

        return new ConnectorConnectionUpsert
        {
            Kind = Kind, Name = request.Name, EntityId = request.EntityId, Enabled = request.Enabled,
            SyncIntervalHours = request.SyncIntervalHours, Settings = settings, Secrets = secrets
        };
    }

    private static void AddKey(Dictionary<string, ConnectorSecretInput> secrets, string key, string? typed, string? reference,
        bool clear)
    {
        if (!string.IsNullOrWhiteSpace(reference)) secrets[key] = new ConnectorSecretInput { VaultReference = reference.Trim() };
        else if (!string.IsNullOrEmpty(typed)) secrets[key] = new ConnectorSecretInput { Value = typed };
        else if (clear) secrets[key] = new ConnectorSecretInput { Clear = true };
    }

    /// <summary>The generic view as the built-in one, with the S3 §1 defaults for a setting that is not stored.</summary>
    public static TenableConnectionView ToView(ConnectorConnectionView v)
    {
        var s = v.Settings;
        var access = v.Secrets.FirstOrDefault(x => x.FieldKey == AccessKey);
        var secret = v.Secrets.FirstOrDefault(x => x.FieldKey == SecretKey);

        return new TenableConnectionView(v.Id, v.Name,
            Enum.TryParse<DAL.Enums.TenableProduct>(s.GetValueOrDefault(Product), out var product)
                ? product
                : DAL.Enums.TenableProduct.VulnerabilityManagement,
            s.GetValueOrDefault(BaseUrl) ?? TenableClient.VulnerabilityManagementUrl, v.EntityId, v.Enabled, v.SyncIntervalHours,
            Bool(s, SyncFindings, DefaultSyncFindings), Bool(s, SyncAssets, DefaultSyncAssets),
            Bool(s, CollectAcr, DefaultCollectAcr), Bool(s, CollectAes, DefaultCollectAes),
            Int(s, MinSeverity, 1), Int(s, InitialWindowDays, 90), Bool(s, IncludeUnlicensed, false), false,
            access?.IsSet == true, secret?.IsSet == true, access?.VaultReference, secret?.VaultReference, v.LastSyncAtUtc,
            v.LastSyncStatus, v.LastSyncError);
    }

    private static string Flag(bool value) => value ? "true" : "false";

    public static bool Bool(IReadOnlyDictionary<string, string> s, string key, bool fallback) =>
        bool.TryParse(s.GetValueOrDefault(key), out var value) ? value : fallback;

    private static int Int(IReadOnlyDictionary<string, string> s, string key, int fallback) =>
        int.TryParse(s.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
}
