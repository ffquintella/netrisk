using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Filtering;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Findings;

/// <summary>
/// Saved views of the findings list (M81, T528, S69). The rules: a caller reads their own views and the shared ones;
/// edits and deletes only their own (another user's view is 404 when the caller cannot see it, 403 when it is shared);
/// a shared result needs <see cref="FindingFilterViewRules.SharePermission"/>; at most one default per owner, the
/// previous one cleared in the same save; the filter must be one the list endpoint accepts.
/// </summary>
public class FindingFilterViewsService(
    ILogger logger,
    IDalService dalService,
    IEntityFilterMapperProvider filterMappers)
    : ServiceBase(logger, dalService), IFindingFilterViewsService
{
    private const string Table = "vulnerability_filter_views";

    public async Task<List<FindingFilterViewDto>> GetVisibleAsync(int callerId, CancellationToken ct = default)
    {
        await using var dbContext = DalService.GetContext();

        var rows = await dbContext.VulnerabilityFilterViews.AsNoTracking()
            .Where(v => v.OwnerId == callerId || v.IsShared)
            .OrderBy(v => v.Name).ThenBy(v => v.Id)
            .ToListAsync(ct);

        return rows.ConvertAll(v => ToDto(v, callerId));
    }

    public async Task<FindingFilterViewDto> CreateAsync(int callerId, bool callerMayShare,
        FindingFilterViewRequest request, CancellationToken ct = default)
    {
        var view = Validated(request);
        if (view.IsShared && !callerMayShare)
            throw new PermissionInvalidException(FindingFilterViewRules.SharePermission, callerId,
                "create a shared findings view");

        await using var dbContext = DalService.GetContext();
        EnsureListAccepts(dbContext, view.Filter);

        if (await dbContext.VulnerabilityFilterViews.CountAsync(v => v.OwnerId == callerId, ct)
            >= FindingFilterViewRules.MaxViewsPerOwner)
            throw new InvalidParameterException("views",
                $"A user may keep at most {FindingFilterViewRules.MaxViewsPerOwner} saved views; delete one first.");

        var row = new VulnerabilityFilterView
        {
            Name = view.Name, Filter = view.Filter, SearchText = view.SearchText, IsShared = view.IsShared,
            IsDefault = view.IsDefault, OwnerId = callerId, CreatedAt = DateTime.UtcNow
        };

        if (row.IsDefault) await ClearOtherDefaultsAsync(dbContext, callerId, null, ct);
        dbContext.VulnerabilityFilterViews.Add(row);
        await dbContext.SaveChangesAsync(ct);

        Logger.Information("User:{User} saved findings view {View} (shared: {Shared}, default: {Default})",
            callerId, row.Id, row.IsShared, row.IsDefault);
        return ToDto(row, callerId);
    }

    public async Task<FindingFilterViewDto> UpdateAsync(int callerId, bool callerMayShare, int id,
        FindingFilterViewRequest request, CancellationToken ct = default)
    {
        var view = Validated(request);

        await using var dbContext = DalService.GetContext();
        var row = await OwnedAsync(dbContext, callerId, id, "edit", ct);

        // Any result that stays or becomes shared changes what every reader sees; making a shared view personal does not.
        if (view.IsShared && !callerMayShare)
            throw new PermissionInvalidException(FindingFilterViewRules.SharePermission, callerId,
                "edit a shared findings view");

        EnsureListAccepts(dbContext, view.Filter);

        var now = DateTime.UtcNow;
        if (view.IsDefault) await ClearOtherDefaultsAsync(dbContext, callerId, row.Id, ct);

        row.Name = view.Name;
        row.Filter = view.Filter;
        row.SearchText = view.SearchText;
        row.IsShared = view.IsShared;
        row.IsDefault = view.IsDefault;
        row.UpdatedAt = now;
        await dbContext.SaveChangesAsync(ct);

        Logger.Information("User:{User} updated findings view {View} (shared: {Shared}, default: {Default})",
            callerId, row.Id, row.IsShared, row.IsDefault);
        return ToDto(row, callerId);
    }

    public async Task DeleteAsync(int callerId, int id, CancellationToken ct = default)
    {
        await using var dbContext = DalService.GetContext();
        var row = await OwnedAsync(dbContext, callerId, id, "delete", ct);

        dbContext.VulnerabilityFilterViews.Remove(row);
        await dbContext.SaveChangesAsync(ct);

        Logger.Information("User:{User} deleted findings view {View}", callerId, id);
    }

    /// <summary>
    /// The caller's own view, tracked. A view they cannot see is not found — as if it did not exist, so ids cannot be
    /// probed; a shared view of another user is visible, so refusing it is a 403, not a pretence that it is missing.
    /// </summary>
    private static async Task<VulnerabilityFilterView> OwnedAsync(AuditableContext dbContext, int callerId, int id,
        string operation, CancellationToken ct)
    {
        var row = await dbContext.VulnerabilityFilterViews.FirstOrDefaultAsync(v => v.Id == id, ct);

        if (row is null || (row.OwnerId != callerId && !row.IsShared))
            throw new DataNotFoundException(Table, id.ToString());

        if (row.OwnerId != callerId)
            throw new PermissionInvalidException("owner", callerId, $"{operation} another user's shared findings view");

        return row;
    }

    /// <summary>Clears the owner's other defaults in the change tracker, so the caller's one SaveChanges commits both.</summary>
    private static async Task ClearOtherDefaultsAsync(AuditableContext dbContext, int ownerId, int? exceptId,
        CancellationToken ct)
    {
        var defaults = await dbContext.VulnerabilityFilterViews
            .Where(v => v.OwnerId == ownerId && v.IsDefault && (exceptId == null || v.Id != exceptId))
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        foreach (var other in defaults)
        {
            other.IsDefault = false;
            other.UpdatedAt = now;
        }
    }

    /// <summary>
    /// Builds the list's own predicate from the filter, so a view never stores one the list would refuse — nor one the
    /// list would silently narrow: a clause with no Sieve operator (<c>title=foo</c>) is dropped by the translator, so the
    /// view would open filtering less than its text says. That is refused here (400) rather than stored.
    /// </summary>
    private void EnsureListAccepts(AuditableContext dbContext, string filter)
    {
        if (filter.Length == 0) return;

        if (SieveSyntaxTranslator.FirstClauseWithoutOperator(filter) is { } dropped)
            throw new InvalidParameterException("filter",
                $"'{dropped}' has no filter operator (==, !=, @=, _=, >=, …) and would be ignored; correct or remove it.");

        _ = dbContext.Vulnerabilities.AsNoTracking().ApplySieveFilter(filter, filterMappers.For<Vulnerability>());
    }

    private sealed record ValidView(string Name, string Filter, string? SearchText, bool IsShared, bool IsDefault);

    private static ValidView Validated(FindingFilterViewRequest? request)
    {
        if (request is null) throw new InvalidParameterException("body", "The view is missing.");

        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) throw new InvalidParameterException("name", "A view needs a name.");
        if (name.Length > FindingFilterViewRules.MaxNameLength)
            throw new InvalidParameterException("name",
                $"The name is longer than {FindingFilterViewRules.MaxNameLength} characters.");

        var filter = request.Filter?.Trim() ?? string.Empty;
        if (filter.Length > FindingFilterViewRules.MaxFilterLength)
            throw new InvalidParameterException("filter",
                $"The filter is longer than {FindingFilterViewRules.MaxFilterLength} characters.");

        var search = string.IsNullOrWhiteSpace(request.SearchText) ? null : request.SearchText.Trim();
        if (search is { Length: > FindingFilterViewRules.MaxSearchTextLength })
            throw new InvalidParameterException("searchText",
                $"The search text is longer than {FindingFilterViewRules.MaxSearchTextLength} characters.");

        if (name.Any(char.IsControl) || filter.Any(char.IsControl) || (search?.Any(char.IsControl) ?? false))
            throw new InvalidParameterException("view", "A view's name, filter and search text take no control characters.");

        return new ValidView(name, filter, search, request.IsShared, request.IsDefault);
    }

    private static FindingFilterViewDto ToDto(VulnerabilityFilterView view, int callerId) => new()
    {
        Id = view.Id,
        Name = view.Name,
        Filter = view.Filter,
        SearchText = view.SearchText,
        IsShared = view.IsShared,
        // The flag is the owner's choice; another user reading a shared view must not open it as their own default.
        IsDefault = view.IsDefault && view.OwnerId == callerId,
        IsOwner = view.OwnerId == callerId,
        OwnerId = view.OwnerId,
        CreatedAt = view.CreatedAt,
        UpdatedAt = view.UpdatedAt
    };
}
