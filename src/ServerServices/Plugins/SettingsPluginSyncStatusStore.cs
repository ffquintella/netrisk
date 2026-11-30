using System.Text.Json;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Plugins;
using ServerServices.Interfaces;
using ServerServices.Services;
using Tools.Security;

namespace ServerServices.Plugins;

/// <summary>
/// The status rows of S57 Q6 in <c>settings</c> (<c>value</c> is mediumtext, so no schema change). Over the data access
/// rather than <see cref="ISettingsService"/>, which cannot list the rows by prefix for the status endpoint (T401).
/// </summary>
public sealed class SettingsPluginSyncStatusStore(IDalService dal) : IPluginSyncStatusStore
{
    public const string KeyPrefix = "plugins_sync_status_";

    /// <summary><c>settings.name</c> is varchar(100).</summary>
    public const int MaxHostIdLength = 100 - 20;

    /// <summary>The settings key for <paramref name="hostId"/>.</summary>
    /// <exception cref="ArgumentException">The host id is not a safe segment of at most <see cref="MaxHostIdLength"/>.</exception>
    public static string KeyFor(string hostId)
    {
        if (!IsValidHostId(hostId))
            throw new ArgumentException("A plugin sync host id uses letters, digits, dashes, underscores and dots only.",
                nameof(hostId));

        return KeyPrefix + hostId;
    }

    public static bool IsValidHostId(string? hostId) =>
        SafePathTool.IsSafeSegment(hostId) && hostId!.Length <= MaxHostIdLength;

    public async Task WriteAsync(PluginSyncStatus status, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(status);
        var key = KeyFor(status.HostId);
        var json = JsonSerializer.Serialize(status);

        await using var db = dal.GetContext(withIdentity: false);
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Name == key, ct);
        if (row is null) db.Settings.Add(new Setting { Name = key, Value = json });
        else row.Value = json;
        await db.SaveChangesAsync(ct);
    }

    public async Task<PluginSyncStatus?> ReadAsync(string hostId, CancellationToken ct = default)
    {
        var key = KeyFor(hostId);
        await using var db = dal.GetContext(withIdentity: false);
        var value = await db.Settings.AsNoTracking().Where(s => s.Name == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return Parse(value);
    }

    public async Task<List<PluginSyncStatus>> ListAsync(CancellationToken ct = default)
    {
        await using var db = dal.GetContext(withIdentity: false);
        var rows = await db.Settings.AsNoTracking().Where(s => s.Name.StartsWith(KeyPrefix)).ToListAsync(ct);

        // LIKE treats '_' as a wildcard, so the prefix is checked again, exactly.
        return rows.Where(r => r.Name.StartsWith(KeyPrefix, StringComparison.Ordinal))
            .Select(r => Parse(r.Value))
            .OfType<PluginSyncStatus>()
            .OrderBy(s => s.HostId, StringComparer.Ordinal)
            .ToList();
    }

    private static PluginSyncStatus? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        try
        {
            return JsonSerializer.Deserialize<PluginSyncStatus>(value);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
