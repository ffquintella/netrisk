using System.Security.Claims;
using Contracts.Data;
using DAL.Context;
using DAL.Enums;
using Model.Authentication;
using Model.Plugins;
using ServerServices.Interfaces;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Manifest;
using ServerServices.Security;
using ServerServices.Services;

namespace ServerServices.Plugins.Data;

/// <summary>The services one session decides with.</summary>
internal sealed record PluginDataServices(IDalService Dal, IPluginApprovalService Approvals, IPluginsService Plugins,
    IFaceIDService FaceId);

/// <summary>
/// The person a query runs for, taken once from the request that opened it. A plugin runs on whatever thread it likes, and
/// a thread without the request's context would resolve to no principal — which the DAL reads as unrestricted. So nothing
/// after this point asks the accessor who is calling.
/// </summary>
internal sealed record PluginDataPrincipal(ClaimsPrincipal User, int UserId, EntityScope Scope)
{
    /// <summary>The <c>Admin</c> role, as <c>PermissionAuthorizationHandler</c> asks it — not the role named Administrator.</summary>
    public bool IsAdministrator => User.HasClaim(ClaimTypes.Role, "Admin");

    public bool Holds(string permission) => IsAdministrator || User.HasClaim("Permission", permission);
}

/// <summary>What a call may do once every check passed: the grant's terms and what is left of the row budget.</summary>
internal sealed record PluginDataAuthority(PluginCapabilityParameters Grant, int RemainingRows);

/// <summary>
/// The state of one plugin query (S79 D3.1, D3.7): it decides every call, counts it against the budget and records it.
/// Calls run one at a time, so a plugin that starts many at once cannot outrun the count. Covered guard by guard by
/// <c>PluginDataReaderTest</c>, <c>PluginDataAccessAuditTest</c> and <c>PluginOutboundHttpTest</c>.
/// </summary>
internal sealed class PluginDataSession
{
    private static readonly IReadOnlyDictionary<string, ApplicationModule> Modules = new Dictionary<string, ApplicationModule>
    {
        [PluginCapabilityIds.RisksRead] = ApplicationModule.Risks,
        [PluginCapabilityIds.VulnerabilitiesRead] = ApplicationModule.Vulnerabilities,
        [PluginCapabilityIds.IncidentsRead] = ApplicationModule.Incidents,
        [PluginCapabilityIds.HostsRead] = ApplicationModule.Hosts
    };

    private readonly PluginDataServices _services;
    private readonly PluginActiveInstallation _installation;
    private readonly IReadOnlySet<string> _declared;
    private readonly PluginDataPrincipal _principal;
    private readonly PluginDataAccessRecorder _recorder;
    private readonly PluginDataLimits _limits;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _time;

    private int _calls;
    private int _rows;
    private bool _spent;
    private int _closed;
    private int _late;

    /// <param name="declared">The capabilities behind the families the source being run declares in <c>reads</c>.</param>
    public PluginDataSession(PluginDataServices services, PluginActiveInstallation installation, IReadOnlySet<string> declared,
        PluginDataPrincipal principal, PluginDataAccessRecorder recorder, PluginDataLimits limits)
    {
        _services = services;
        _installation = installation;
        _declared = declared;
        _principal = principal;
        _recorder = recorder;
        _limits = limits;
        _time = new CancellationTokenSource(limits.Duration);
        Cancellation = _time.Token;
    }

    public CancellationToken Cancellation { get; }

    public PluginDataPrincipal Principal => _principal;

    public PluginDataLimits Limits => _limits;

    private bool IsClosed => Volatile.Read(ref _closed) == 1;

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        _time.Cancel();
        _time.Dispose();
    }

    /// <summary>
    /// One data read. <paramref name="read"/> runs only when every check passed, and what it returns reaches the plugin only
    /// when the access row is committed.
    /// </summary>
    public async Task<T> ReadAsync<T>(string capability, PluginDataAccessOperation operation,
        Func<PluginDataAuthority, CancellationToken, Task<(T Result, int Rows)>> read, CancellationToken ct)
    {
        await EnterAsync(capability, operation);
        try
        {
            await SpendCallAsync(capability, operation, null);
            using var time = CancellationTokenSource.CreateLinkedTokenSource(Cancellation, ct);

            T result;
            int rows;
            try
            {
                var grant = await AuthoriseAsync(capability, operation, null);
                (result, rows) = await read(new PluginDataAuthority(grant, _limits.Rows - _rows), time.Token);
                time.Token.ThrowIfCancellationRequested();
            }
            catch (PluginDataException)
            {
                throw;
            }
            catch (OperationCanceledException) when (IsClosed)
            {
                await _recorder.TryRecordAsync(capability, operation, PluginDataAccessOutcome.Failed, 0);
                throw Late();
            }
            catch (OperationCanceledException) when (Cancellation.IsCancellationRequested)
            {
                throw await OverBudgetAsync(capability, operation, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await _recorder.TryRecordAsync(capability, operation, PluginDataAccessOutcome.Failed, 0);
                throw;
            }
            catch (Exception ex)
            {
                _recorder.Failed(ex, capability);
                await _recorder.TryRecordAsync(capability, operation, PluginDataAccessOutcome.Failed, 0);
                throw new PluginDataUnavailableException(capability);
            }

            _rows += rows;
            if (!await _recorder.TryRecordAsync(capability, operation, PluginDataAccessOutcome.Allowed, rows))
                throw new PluginDataUnavailableException(capability);

            // The query may have returned while this was reading: what was read then has nobody to go to.
            if (IsClosed) throw Late();
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// One outbound request. The row is committed <b>before</b> the request leaves, because a request cannot be taken back:
    /// <c>Allowed</c> means the host let it go, not that the other side answered.
    /// </summary>
    /// <param name="targetHost">The host to record, or null when the URL names none that can be recorded.</param>
    /// <param name="permits">Whether the grant's terms allow this request.</param>
    public async Task<T> SendAsync<T>(string? targetHost, Func<PluginCapabilityParameters, bool> permits,
        Func<CancellationToken, Task<T>> send, CancellationToken ct)
    {
        const string capability = PluginCapabilityIds.NetOutbound;
        const PluginDataAccessOperation operation = PluginDataAccessOperation.OutboundHttp;

        await EnterAsync(capability, operation);
        try
        {
            await SpendCallAsync(capability, operation, targetHost);
            PluginCapabilityParameters grant;
            try
            {
                grant = await AuthoriseAsync(capability, operation, targetHost);
            }
            catch (Exception ex) when (ex is not PluginDataException)
            {
                _recorder.Failed(ex, capability);
                await _recorder.TryRecordAsync(capability, operation, PluginDataAccessOutcome.Failed, 0, targetHost);
                throw new PluginDataUnavailableException(capability);
            }

            if (!permits(grant))
            {
                await _recorder.TryRecordAsync(capability, operation, PluginDataAccessOutcome.DeniedGrant, 0, targetHost);
                throw new PluginCapabilityDeniedException(capability);
            }

            if (!await _recorder.TryRecordAsync(capability, operation, PluginDataAccessOutcome.Allowed, 0, targetHost))
                throw new PluginDataUnavailableException(capability);

            T response;
            using var time = CancellationTokenSource.CreateLinkedTokenSource(Cancellation, ct);
            try
            {
                response = await send(time.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _recorder.Failed(ex, capability);
                throw new PluginDataUnavailableException(capability);
            }
            catch (OperationCanceledException) when (Cancellation.IsCancellationRequested)
            {
                response = default!; // decided below: the query is closed or out of time, and nothing is handed out
            }

            // The outbound client may also report a cancelled request as an answer; the query is over either way.
            if (IsClosed) throw Late();
            if (!Cancellation.IsCancellationRequested) return response;

            _spent = true; // this request already has its row
            throw new PluginBudgetExceededException(capability);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Whether this plugin could read <paramref name="capability"/>'s records for this user now. The same rule as a read, and
    /// no row: it answers a question about the caller, not about a record.
    /// </summary>
    public async Task<bool> CanReadAsync(string capability) =>
        (await EvaluateAsync(capability, await GrantsAsync())).Outcome == PluginDataAccessOutcome.Allowed;

    /// <summary>
    /// The entities a read may reach: the user's scope, narrowed to the entities the administrator granted and what is below
    /// them. An empty restriction reaches nothing.
    /// </summary>
    public EntityScope ScopeUnder(PluginCapabilityParameters grant)
    {
        if (grant.EntityIds is not { } entityIds) return _principal.Scope;

        var granted = _services.Dal.GetEntityTree().ScopeFor(entityIds);
        return _principal.Scope.IsUnrestricted
            ? granted
            : EntityScope.ForEntities(_principal.Scope.EntityIds.Intersect(granted.EntityIds));
    }

    /// <summary>A context that sees only what <paramref name="grant"/> and the user's scope let it, and is never saved.</summary>
    public AuditableContext OpenUnder(PluginCapabilityParameters grant) => _services.Dal.GetContextFor(ScopeUnder(grant));

    /// <summary>
    /// Waits for its turn. Not cancellable: what runs before it is bounded by the query's time, and a call given up here
    /// would be one that left no row.
    /// </summary>
    private async Task EnterAsync(string capability, PluginDataAccessOperation operation)
    {
        if (IsClosed) await RefuseLateAsync(capability, operation);
        await _gate.WaitAsync(CancellationToken.None);
        if (!IsClosed) return;

        _gate.Release();
        await RefuseLateAsync(capability, operation);
    }

    /// <summary>
    /// The first late call is recorded and warned about; the ones after it are refused without a row, because the table can
    /// never be trimmed and nothing else limits a plugin that keeps calling.
    /// </summary>
    private async Task RefuseLateAsync(string capability, PluginDataAccessOperation operation)
    {
        if (Interlocked.Exchange(ref _late, 1) == 0)
        {
            _recorder.WarnLate(capability);
            await _recorder.TryRecordAsync(capability, operation, PluginDataAccessOutcome.Failed, 0);
        }

        throw Late();
    }

    /// <summary>Counts the call, or ends the query: the call over the budget is recorded, the ones after it are not.</summary>
    private async Task SpendCallAsync(string capability, PluginDataAccessOperation operation, string? targetHost)
    {
        if (_spent) throw new PluginBudgetExceededException(capability);

        var overRows = PluginCapabilityIds.IsRecordRead(capability) && _rows >= _limits.Rows;
        if (_calls >= _limits.Calls || overRows || Cancellation.IsCancellationRequested)
            throw await OverBudgetAsync(capability, operation, targetHost);

        _calls++;
    }

    private async Task<PluginBudgetExceededException> OverBudgetAsync(string capability, PluginDataAccessOperation operation,
        string? targetHost)
    {
        _spent = true;
        await _recorder.TryRecordAsync(capability, operation, PluginDataAccessOutcome.BudgetExceeded, 0, targetHost);
        return new PluginBudgetExceededException(capability);
    }

    /// <summary>The grant a call runs under; a refusal is recorded and thrown.</summary>
    private async Task<PluginCapabilityParameters> AuthoriseAsync(string capability, PluginDataAccessOperation operation,
        string? targetHost)
    {
        var (outcome, grant) = await EvaluateAsync(capability, await GrantsAsync());
        if (outcome == PluginDataAccessOutcome.Allowed) return grant!;

        await _recorder.TryRecordAsync(capability, operation, outcome, 0, targetHost);
        throw outcome == PluginDataAccessOutcome.DeniedGrant
            ? new PluginCapabilityDeniedException(capability)
            : new PluginPermissionDeniedException(capability);
    }

    /// <summary>
    /// The grants in force now, read again on every call so that a revocation, a rejection or the switch takes effect in a
    /// query that is already running. Null when the plugin may do nothing at all.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, PluginCapabilityParameters>?> GrantsAsync() =>
        await _services.Plugins.PluginIsEnabledAsync(_installation.PluginName)
            ? await _services.Approvals.GetGrantsInForceAsync(_installation.InstallationId)
            : null;

    /// <summary>The authority rule of S79 D3.1, in the order a refusal is reported: the plugin first, then the user.</summary>
    private async Task<(PluginDataAccessOutcome Outcome, PluginCapabilityParameters? Grant)> EvaluateAsync(string capability,
        IReadOnlyDictionary<string, PluginCapabilityParameters>? grants)
    {
        if (grants is null || !grants.TryGetValue(capability, out var grant)) return (PluginDataAccessOutcome.DeniedGrant, null);

        // A source reads only the families it declared; an outbound request is not a family, its hosts are the limit.
        if (capability != PluginCapabilityIds.NetOutbound && !_declared.Contains(capability))
            return (PluginDataAccessOutcome.DeniedGrant, null);

        if (!PluginCapabilityIds.IsRecordRead(capability)) return (PluginDataAccessOutcome.Allowed, grant);

        if (!_principal.Holds(ModulePermissions.For(Modules[capability]))) return (PluginDataAccessOutcome.DeniedPermission, null);

        if (capability == PluginCapabilityIds.IncidentsRead &&
            !await FaceIdTransactionCheck.IsSatisfiedAsync(_principal.User, _services.FaceId))
            return (PluginDataAccessOutcome.DeniedFaceId, null);

        return (PluginDataAccessOutcome.Allowed, grant);
    }

    private static ObjectDisposedException Late() =>
        new(nameof(IPluginDataReader), "The plugin query this reader was opened for has returned.");
}
