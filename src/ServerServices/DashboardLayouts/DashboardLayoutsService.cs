using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Layouts;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.DashboardLayouts;

/// <summary>
/// M71, T452 (S61 §7, §8.1, §10) — each user's dashboard layouts. The caller's id comes from the token (the controller
/// resolves it), and every query is keyed on it, so one user cannot read or write another's layout. The body is checked
/// by <see cref="DashboardLayoutValidator"/> and re-serialized before it is stored. Saves and resets are logged at
/// information level with the user id and the panel count — never the layout itself (S61 §10). T460 adds the
/// organisation default (S61 §6.5, §7.1.1), read by all and never naming a unit; the API guards its writes.
/// </summary>
public class DashboardLayoutsService(ILogger logger, IDalService dalService)
    : ServiceBase(logger, dalService), IDashboardLayoutsService
{
    private const string Table = "user_dashboard_layouts";

    public async Task<DashboardLayoutDto?> GetAsync(int callerId, string key, CancellationToken ct = default)
    {
        EnsureKnown(key);

        await using var dbContext = DalService.GetContext();
        var row = await dbContext.UserDashboardLayouts.AsNoTracking()
            .FirstOrDefaultAsync(l => l.UserId == callerId && l.DashboardKey == key, ct);

        if (row is null) return null;

        IReadOnlyList<DashboardPanelDto> panels;
        try
        {
            panels = DashboardLayoutValidator.FromStoredJson(row.Layout);
        }
        catch (DashboardLayoutRefusedException ex)
        {
            // Only a hand-edited row gets here. Answering it empty, with its real revision, lets the user overwrite or
            // reset it from the client; failing the read would leave them with no way to repair it.
            Logger.Error("Stored dashboard layout {Key} of user {User} is unreadable ({Code}); answered empty",
                key, callerId, ex.Code);
            panels = [];
        }

        return ToDto(row, panels);
    }

    public async Task<DashboardLayoutDto> SaveAsync(int callerId, string key, ReadOnlyMemory<byte> utf8Body,
        CancellationToken ct = default)
    {
        EnsureKnown(key);
        var layout = DashboardLayoutValidator.Validate(utf8Body);
        var stored = DashboardLayoutValidator.ToStoredJson(layout.Panels);

        await using var dbContext = DalService.GetContext();
        var row = await dbContext.UserDashboardLayouts
            .FirstOrDefaultAsync(l => l.UserId == callerId && l.DashboardKey == key, ct);

        var now = DateTime.UtcNow;
        var creating = row is null;
        if (row is null)
        {
            if (layout.Revision is not null)
                throw Stale(callerId, key, "the layout the client last read no longer exists");

            row = new UserDashboardLayout
            {
                UserId = callerId, DashboardKey = key, SchemaVersion = DashboardLayoutRules.SchemaVersion,
                Layout = stored, Revision = 1, CreatedAt = now
            };
            dbContext.UserDashboardLayouts.Add(row);
        }
        else
        {
            if (layout.Revision != row.Revision)
                throw Stale(callerId, key, layout.Revision is null
                    ? "a layout already exists"
                    : "the layout was saved in another session");

            row.SchemaVersion = DashboardLayoutRules.SchemaVersion;
            row.Layout = stored;
            row.Revision++;
            row.UpdatedAt = now;
        }

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Revision is the concurrency token: another session replaced or reset the layout after it was read here.
            throw Stale(callerId, key, "the layout was changed by a simultaneous save");
        }
        catch (DbUpdateException ex) when (creating && IsDuplicate(ex, NRDbContext.UserDashboardLayoutUniqueIndex))
        {
            // Two first saves at once: the unique index lets one through, and this is the other.
            throw Stale(callerId, key, "the layout was created by a simultaneous save");
        }

        Logger.Information("User:{User} saved dashboard layout {Key} at revision {Revision} with {Panels} panels",
            callerId, key, row.Revision, layout.Panels.Count);
        return ToDto(row, layout.Panels);
    }

    public async Task ResetAsync(int callerId, string key, CancellationToken ct = default)
    {
        EnsureKnown(key);

        await using var dbContext = DalService.GetContext();
        var row = await dbContext.UserDashboardLayouts
            .FirstOrDefaultAsync(l => l.UserId == callerId && l.DashboardKey == key, ct);

        if (row is null)
        {
            Logger.Information("User:{User} reset dashboard layout {Key}, which they did not have", callerId, key);
            return;
        }

        var removed = row.Layout;
        dbContext.UserDashboardLayouts.Remove(row);
        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Replaced or reset by another session meanwhile. A reset means "no layout of mine", not "remove the revision
            // I read", so it is retried once against the current row; that row being gone already is done.
            await using var retry = DalService.GetContext();
            var current = await retry.UserDashboardLayouts
                .FirstOrDefaultAsync(l => l.UserId == callerId && l.DashboardKey == key, ct);
            removed = current?.Layout;
            if (current is not null)
            {
                retry.UserDashboardLayouts.Remove(current);
                await retry.SaveChangesAsync(ct);
            }
        }

        Logger.Information("User:{User} reset dashboard layout {Key} ({Panels} panels removed)", callerId, key,
            removed is null ? 0 : CountPanels(removed));
    }

    // --- T460 (S61 §6.5, §7.1.1, §8.1): the organisation default -------------------------------------------------------

    public async Task<DashboardLayoutDto?> GetDefaultAsync(string key, CancellationToken ct = default)
    {
        EnsureKnown(key);

        await using var dbContext = DalService.GetContext();
        var row = await dbContext.DashboardDefaultLayouts.AsNoTracking()
            .FirstOrDefaultAsync(l => l.DashboardKey == key, ct);

        if (row is null) return null;

        IReadOnlyList<DashboardPanelDto> panels;
        try
        {
            panels = DashboardLayoutValidator.FromStoredJson(row.Layout);
        }
        catch (DashboardLayoutRefusedException ex)
        {
            // As for a user's layout: answered empty with its real revision, so an administrator can overwrite or remove it.
            Logger.Error("Stored organisation default dashboard layout {Key} is unreadable ({Code}); answered empty",
                key, ex.Code);
            panels = [];
        }

        // Every user reads the default, so a unit a hand-edited row names is withheld rather than handed on (S61 §6.5).
        panels = DashboardLayoutValidator.WithoutUnits(panels, out var redacted);
        if (redacted > 0)
            Logger.Error("Stored organisation default dashboard layout {Key} names a unit in {Panels} panels; withheld",
                key, redacted);

        return ToDto(row, panels);
    }

    public async Task<DashboardLayoutDto> SaveDefaultAsync(int callerId, string key, ReadOnlyMemory<byte> utf8Body,
        CancellationToken ct = default)
    {
        EnsureKnown(key);
        var layout = DashboardLayoutValidator.ValidateDefault(utf8Body);
        var stored = DashboardLayoutValidator.ToStoredJson(layout.Panels);

        await using var dbContext = DalService.GetContext();
        var row = await dbContext.DashboardDefaultLayouts.FirstOrDefaultAsync(l => l.DashboardKey == key, ct);

        var now = DateTime.UtcNow;
        var creating = row is null;
        if (row is null)
        {
            if (layout.Revision is not null)
                throw DefaultStale(callerId, key, "the default the client last read no longer exists");

            row = new DashboardDefaultLayout
            {
                DashboardKey = key, SchemaVersion = DashboardLayoutRules.SchemaVersion, Layout = stored, Revision = 1,
                UpdatedById = callerId, CreatedAt = now
            };
            dbContext.DashboardDefaultLayouts.Add(row);
        }
        else
        {
            if (layout.Revision != row.Revision)
                throw DefaultStale(callerId, key, layout.Revision is null
                    ? "a default already exists"
                    : "the default was saved in another session");

            row.SchemaVersion = DashboardLayoutRules.SchemaVersion;
            row.Layout = stored;
            row.Revision++;
            row.UpdatedById = callerId;
            row.UpdatedAt = now;
        }

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw DefaultStale(callerId, key, "the default was changed by a simultaneous save");
        }
        catch (DbUpdateException ex) when (creating && IsDuplicate(ex, NRDbContext.DashboardDefaultLayoutUniqueIndex))
        {
            throw DefaultStale(callerId, key, "the default was created by a simultaneous save");
        }

        Logger.Information(
            "User:{User} set the organisation default dashboard layout {Key} at revision {Revision} with {Panels} panels",
            callerId, key, row.Revision, layout.Panels.Count);
        return ToDto(row, layout.Panels);
    }

    public async Task ResetDefaultAsync(int callerId, string key, CancellationToken ct = default)
    {
        EnsureKnown(key);

        await using var dbContext = DalService.GetContext();
        var row = await dbContext.DashboardDefaultLayouts.FirstOrDefaultAsync(l => l.DashboardKey == key, ct);

        if (row is null)
        {
            Logger.Information("User:{User} removed the organisation default dashboard layout {Key}, which was not set",
                callerId, key);
            return;
        }

        var removed = row.Layout;
        dbContext.DashboardDefaultLayouts.Remove(row);
        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Replaced or removed by another session meanwhile: "no default" is still what was asked for.
            await using var retry = DalService.GetContext();
            var current = await retry.DashboardDefaultLayouts.FirstOrDefaultAsync(l => l.DashboardKey == key, ct);
            removed = current?.Layout;
            if (current is not null)
            {
                retry.DashboardDefaultLayouts.Remove(current);
                await retry.SaveChangesAsync(ct);
            }
        }

        Logger.Information("User:{User} removed the organisation default dashboard layout {Key} ({Panels} panels removed)",
            callerId, key, removed is null ? 0 : CountPanels(removed));
    }

    public async Task<DashboardDefaultLayoutReach> GetDefaultReachAsync(string key, CancellationToken ct = default)
    {
        EnsureKnown(key);

        await using var dbContext = DalService.GetContext();
        var users = await dbContext.Users.AsNoTracking()
            .CountAsync(u => u.Enabled == true &&
                             !dbContext.UserDashboardLayouts.Any(l => l.UserId == u.Value && l.DashboardKey == key), ct);
        return new DashboardDefaultLayoutReach(users);
    }

    private DashboardLayoutRefusedException DefaultStale(int callerId, string key, string reason)
    {
        Logger.Warning("User:{User} save of the organisation default dashboard layout {Key} refused as stale: {Reason}",
            callerId, key, reason);
        return new DashboardLayoutRefusedException(DashboardLayoutRules.LayoutStale,
            $"The organisation default dashboard layout is stale: {reason}. Reload it, or overwrite it with the current revision.");
    }

    private static void EnsureKnown(string key)
    {
        if (!DashboardLayoutRules.IsKnownKey(key)) throw new DataNotFoundException(Table, key ?? string.Empty);
    }

    private DashboardLayoutRefusedException Stale(int callerId, string key, string reason)
    {
        Logger.Warning("User:{User} save of dashboard layout {Key} refused as stale: {Reason}", callerId, key, reason);
        return new DashboardLayoutRefusedException(DashboardLayoutRules.LayoutStale,
            $"The dashboard layout is stale: {reason}. Reload it, or overwrite it with the current revision.");
    }

    /// <summary>MariaDB's duplicate-key error (1062) on <paramref name="index"/>, which it names in the message.</summary>
    private static bool IsDuplicate(DbUpdateException exception, string index)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains(index, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static int CountPanels(string stored)
    {
        try
        {
            return DashboardLayoutValidator.FromStoredJson(stored).Count;
        }
        catch (DashboardLayoutRefusedException)
        {
            return 0;
        }
    }

    private static DashboardLayoutDto ToDto(UserDashboardLayout row, IReadOnlyList<DashboardPanelDto> panels) =>
        new(row.DashboardKey, row.SchemaVersion, row.Revision,
            DateTime.SpecifyKind(row.UpdatedAt ?? row.CreatedAt, DateTimeKind.Utc), panels);

    private static DashboardLayoutDto ToDto(DashboardDefaultLayout row, IReadOnlyList<DashboardPanelDto> panels) =>
        new(row.DashboardKey, row.SchemaVersion, row.Revision,
            DateTime.SpecifyKind(row.UpdatedAt ?? row.CreatedAt, DateTimeKind.Utc), panels);
}
