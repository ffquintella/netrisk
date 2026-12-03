using System.Globalization;
using DAL.Entities;
using DAL.Enums;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.Tenable;

namespace ServerServices.Integrations.Adoption;

/// <summary>
/// The column mapping between <c>tenable_connections</c> and the generic store (connector spec S6 §3, §4, §8). Pure: it reads
/// and writes entities only, and a secret column is moved as the text it holds (ciphertext or vault reference), never read.
/// </summary>
public static class TenableAdoptionMapping
{
    /// <summary>The plugin's cursor encoding (S3 §4): an ISO-8601 UTC instant to the second.</summary>
    public const string CursorFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public const string AssetsCursor = "assets_cursor", FindingsCursor = "findings_cursor";

    private static readonly string[] ReadableCursors =
    [
        CursorFormat, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"
    ];

    /// <summary>Every declared non-secret field of the Tenable connector (S3 §1), from the typed columns.</summary>
    public static SortedDictionary<string, string> Settings(TenableConnection row) => new(StringComparer.Ordinal)
    {
        [TenableConnectorShim.Product] = row.Product.ToString(),
        [TenableConnectorShim.BaseUrl] = BaseUrl(row.BaseUrl),
        [TenableConnectorShim.SyncAssets] = Flag(row.SyncAssets),
        [TenableConnectorShim.SyncFindings] = Flag(row.SyncFindings),
        [TenableConnectorShim.MinSeverity] = row.MinSeverity.ToString(CultureInfo.InvariantCulture),
        [TenableConnectorShim.InitialWindowDays] = row.InitialWindowDays.ToString(CultureInfo.InvariantCulture),
        [TenableConnectorShim.CollectAcr] = Flag(row.CollectAcr),
        [TenableConnectorShim.CollectAes] = Flag(row.CollectAes),
        [TenableConnectorShim.IncludeUnlicensed] = Flag(row.IncludeUnlicensed)
    };

    /// <summary>The built-in cursors in the plugin's encoding; a cursor never set is absent, so the plugin starts from its default.</summary>
    public static SortedDictionary<string, string> Cursors(TenableConnection row)
    {
        var cursors = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (row.AssetsCursor is { } assets) cursors[AssetsCursor] = WriteCursor(assets);
        if (row.FindingsCursor is { } findings) cursors[FindingsCursor] = WriteCursor(findings);
        return cursors;
    }

    /// <summary>Truncated to the second, which only moves a cursor earlier: a window is re-read, never skipped.</summary>
    public static string WriteCursor(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString(CursorFormat, CultureInfo.InvariantCulture);

    /// <summary>Any ISO-8601 instant with a zone, as the plugin reads it; null when absent or unreadable.</summary>
    public static DateTime? ReadCursor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return DateTimeOffset.TryParseExact(text.Trim(), ReadableCursors, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var parsed)
            ? DateTime.SpecifyKind(parsed.UtcDateTime, DateTimeKind.Utc)
            : null;
    }

    /// <summary>The two key columns as the secret rows they become, keyed by the plugin's field keys, as stored.</summary>
    public static SortedDictionary<string, string> Secrets(TenableConnection row)
    {
        var secrets = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(row.EncryptedAccessKey)) secrets[TenableConnectorShim.AccessKey] = row.EncryptedAccessKey;
        if (!string.IsNullOrEmpty(row.EncryptedSecretKey)) secrets[TenableConnectorShim.SecretKey] = row.EncryptedSecretKey;
        return secrets;
    }

    /// <summary>The generic row's columns from the built-in row, leaving id, kind, plugin, versions and secrets to the caller.</summary>
    public static void CopyToGeneric(TenableConnection from, IntegrationConnection to)
    {
        to.Name = from.Name;
        to.EntityId = from.EntityId;
        to.Enabled = from.Enabled;
        to.SyncIntervalHours = from.SyncIntervalHours;
        to.SettingsJson = ConnectorDeclaration.Serialize(Settings(from));
        to.CursorsJson = ConnectorDeclaration.Serialize(Cursors(from));
        to.NextDueAt = from.NextDueAt;
        to.LastSyncAt = from.LastSyncAt;
        to.LastSyncStatus = from.LastSyncStatus;
        to.LastSyncError = from.LastSyncError;
    }

    /// <summary>
    /// The generic state back onto the built-in row (S6 §8 rollback). A setting that is absent or unparseable keeps the
    /// built-in value, so nothing is reset to a default; an absent or unreadable cursor becomes null (re-read, never skip).
    /// Returns false when the settings text could not be read at all.
    /// </summary>
    public static bool CopyToBuiltin(IntegrationConnection from, IReadOnlyDictionary<string, string> secrets, TenableConnection to)
    {
        to.Name = from.Name;
        to.EntityId = from.EntityId;
        to.Enabled = from.Enabled;
        to.SyncIntervalHours = from.SyncIntervalHours;
        to.NextDueAt = from.NextDueAt;
        to.LastSyncAt = from.LastSyncAt;
        to.LastSyncStatus = from.LastSyncStatus;
        to.LastSyncError = from.LastSyncError;
        to.EncryptedAccessKey = secrets.GetValueOrDefault(TenableConnectorShim.AccessKey);
        to.EncryptedSecretKey = secrets.GetValueOrDefault(TenableConnectorShim.SecretKey);

        var cursors = ConnectorDeclaration.ParseSettings(from.CursorsJson) ?? new Dictionary<string, string>();
        to.AssetsCursor = ReadCursor(cursors.GetValueOrDefault(AssetsCursor));
        to.FindingsCursor = ReadCursor(cursors.GetValueOrDefault(FindingsCursor));

        if (ConnectorDeclaration.ParseSettings(from.SettingsJson) is not { } s) return false;

        if (s.TryGetValue(TenableConnectorShim.Product, out var product) &&
            Enum.TryParse<TenableProduct>(product, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
            to.Product = parsed;
        if (s.TryGetValue(TenableConnectorShim.BaseUrl, out var url) && !string.IsNullOrWhiteSpace(url)) to.BaseUrl = url.Trim();
        to.SyncAssets = Bool(s, TenableConnectorShim.SyncAssets, to.SyncAssets);
        to.SyncFindings = Bool(s, TenableConnectorShim.SyncFindings, to.SyncFindings);
        to.CollectAcr = Bool(s, TenableConnectorShim.CollectAcr, to.CollectAcr);
        to.CollectAes = Bool(s, TenableConnectorShim.CollectAes, to.CollectAes);
        to.IncludeUnlicensed = Bool(s, TenableConnectorShim.IncludeUnlicensed, to.IncludeUnlicensed);
        to.MinSeverity = Int(s, TenableConnectorShim.MinSeverity, to.MinSeverity);
        to.InitialWindowDays = Int(s, TenableConnectorShim.InitialWindowDays, to.InitialWindowDays);
        return true;
    }

    /// <summary>An equivalent spelling of the fixed root is stored as the declared value, as the /Tenable shim sends it.</summary>
    private static string BaseUrl(string? stored)
    {
        var url = stored?.Trim() ?? "";
        return url.Length == 0 || string.Equals(url.TrimEnd('/'), TenableClient.VulnerabilityManagementUrl,
            StringComparison.OrdinalIgnoreCase)
            ? TenableClient.VulnerabilityManagementUrl
            : url;
    }

    private static string Flag(bool value) => value ? "true" : "false";

    private static bool Bool(IReadOnlyDictionary<string, string> s, string key, bool fallback) =>
        s.TryGetValue(key, out var raw) && bool.TryParse(raw, out var value) ? value : fallback;

    private static int Int(IReadOnlyDictionary<string, string> s, string key, int fallback) =>
        s.TryGetValue(key, out var raw) &&
        int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
}
