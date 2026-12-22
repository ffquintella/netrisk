using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Findings;
using Serilog;
using ServerServices.Services;

namespace ServerServices.Findings;

/// <summary>Reads the API token policy (S77 D7) from <c>settings</c>.</summary>
public interface IApiTokenPolicySettings
{
    /// <summary>The current policy. Never throws: an unreadable store answers <see cref="ApiTokenPolicy.Default"/>.</summary>
    Task<ApiTokenPolicy> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// <see cref="IApiTokenPolicySettings"/> over the database, cached for <see cref="TimeToLive"/> because the token
/// handler reads it on every token request. A change made in the settings table applies within that time.
/// </summary>
public sealed class ApiTokenPolicySettings(IDalService dal, ILogger logger) : IApiTokenPolicySettings
{
    public static readonly TimeSpan TimeToLive = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private ApiTokenPolicy? _cached;
    private DateTime _loadedAtUtc;

    public async Task<ApiTokenPolicy> GetAsync(CancellationToken cancellationToken = default)
    {
        var cached = _cached;
        if (cached != null && DateTime.UtcNow - _loadedAtUtc < TimeToLive) return cached;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_cached != null && DateTime.UtcNow - _loadedAtUtc < TimeToLive) return _cached;

            ApiTokenPolicy policy;
            try
            {
                List<Setting> rows;
                await using (var db = dal.GetContext(withIdentity: false, bypassEntityScope: true))
                {
                    rows = await db.Settings.AsNoTracking()
                        .Where(s => ApiTokenPolicy.SettingNames.Contains(s.Name))
                        .ToListAsync(cancellationToken);
                }

                policy = ApiTokenPolicy.FromSettings(name => rows.FirstOrDefault(r => r.Name == name)?.Value);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep the last good policy if there is one; the defaults otherwise. Not cached, so the next call retries.
                logger.Warning("Could not read the API token policy settings, using {Source}: {Message}",
                    _cached != null ? "the last values read" : "the defaults", ex.Message);
                return _cached ?? ApiTokenPolicy.Default;
            }

            _cached = policy;
            _loadedAtUtc = DateTime.UtcNow;
            return policy;
        }
        finally
        {
            _gate.Release();
        }
    }
}
