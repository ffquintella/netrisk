using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Contracts.Data;
using Microsoft.AspNetCore.Http;
using Model.Findings;
using Model.Plugins;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Manifest;
using ServerServices.Security;
using ServerServices.Services;

namespace ServerServices.Plugins.Data;

/// <inheritdoc cref="IPluginDataReaderFactory"/>
/// <remarks>Covered by <c>PluginDataReaderFactoryTest</c>.</remarks>
public sealed class PluginDataReaderFactory : IPluginDataReaderFactory
{
    /// <summary>A shorter salt could be searched for, and with it the user behind a pseudonym.</summary>
    private const int MinSaltLength = 32;

    private readonly ILogger _logger;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IOutboundHttpClient _outbound;
    private readonly PluginDataServices _services;
    private readonly PluginDataLimits _limits;

    public PluginDataReaderFactory(ILogger logger, IDalService dalService, IHttpContextAccessor httpContextAccessor,
        IPluginApprovalService approvals, IPluginsService plugins, IFaceIDService faceId, IOutboundHttpClient outbound)
        : this(logger, dalService, httpContextAccessor, approvals, plugins, faceId, outbound, PluginDataLimits.Default)
    {
    }

    /// <summary>For a test that needs a budget it can reach.</summary>
    internal PluginDataReaderFactory(ILogger logger, IDalService dalService, IHttpContextAccessor httpContextAccessor,
        IPluginApprovalService approvals, IPluginsService plugins, IFaceIDService faceId, IOutboundHttpClient outbound,
        PluginDataLimits limits)
    {
        _logger = logger;
        _httpContextAccessor = httpContextAccessor;
        _outbound = outbound;
        _services = new PluginDataServices(dalService, approvals, plugins, faceId);
        _limits = limits;
    }

    public async Task<PluginQueryInvocation?> OpenAsync(PluginQueryTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        var http = _httpContextAccessor.HttpContext;
        if (PersonBehind(http?.User) is not { } person) return Refused(target, "the request is not a signed-in user's");

        // A legacy plugin has no installation row at all, so it stops here: no manifest, no reader (S79 D2.9).
        var installation = await _services.Approvals.GetActiveInstallationAsync(target.PluginKey);
        if (installation is null) return Refused(target, "the plugin has no active installation");
        if (!await _services.Plugins.PluginIsEnabledAsync(installation.PluginName)) return Refused(target, "the plugin is switched off");
        if (installation.CallerSalt.Length < MinSaltLength) return Refused(target, "the installation has no usable caller salt");

        var source = installation.Manifest.Windows.FirstOrDefault(w => w.Id == target.WindowId)?
            .Sources.FirstOrDefault(s => s.Id == target.SourceId);
        if (source is null) return Refused(target, "the approved manifest declares no such window and source");

        // Unrestricted is also what the DAL answers when it sees no caller at all, so it is believed only of a user whose own
        // claims say so.
        var scope = _services.Dal.GetCurrentEntityScope();
        if (scope.IsUnrestricted && !EntityScopeClaims.IsUnrestricted(person.User))
            return Refused(target, "the user's entity scope could not be established");

        var principal = new PluginDataPrincipal(person.User, person.UserId, scope);
        var declared = source.Reads.Select(PluginCapabilityRules.FamilyCapability).ToHashSet(StringComparer.Ordinal);
        var recorder = new PluginDataAccessRecorder(_logger, _services.Dal,
            new PluginDataAccessSubject(installation.InstallationId, installation.PluginKey, source.Id, person.UserId,
                AgentAttribution.AuditActor(http), Guid.NewGuid().ToString("N")), _limits.AuditTimeout);

        var grants = await _services.Approvals.GetGrantsInForceAsync(installation.InstallationId);
        var session = new PluginDataSession(_services, installation, declared, principal, recorder, _limits);
        return new PluginQueryInvocation(session,
            new PluginCaller { Culture = target.Culture, Pseudonym = Pseudonym(installation.CallerSalt, person.UserId) },
            grants?.ContainsKey(PluginCapabilityIds.NetOutbound) == true ? new PluginOutboundHttpClient(session, _outbound) : null);
    }

    /// <summary>
    /// A stable handle for one person in one plugin (S79 D3.5): keyed with the installation's salt, so it neither gives the
    /// user id back nor matches the handle another plugin gets.
    /// </summary>
    internal static string Pseudonym(string callerSalt, int userId) => Convert.ToHexStringLower(
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(callerSalt),
            Encoding.UTF8.GetBytes(userId.ToString(CultureInfo.InvariantCulture))).AsSpan(0, 16));

    /// <summary>
    /// The person signed in, or null. An API token acts for an integration and not for somebody looking at a window, and the
    /// host's own principal is unrestricted: neither may be what a plugin reads as.
    /// </summary>
    private static (ClaimsPrincipal User, int UserId)? PersonBehind(ClaimsPrincipal? user)
    {
        if (user?.Identity is not { IsAuthenticated: true }) return null;
        if (BackgroundServiceHttpContextAccessor.IsBackgroundPrincipal(user)) return null;
        if (user.Identities.Any(i => i.AuthenticationType == ApiTokenClaims.SchemeName)) return null;
        return int.TryParse(user.FindFirst(ClaimTypes.Sid)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var userId) &&
               userId > 0
            ? (user, userId)
            : null;
    }

    private PluginQueryInvocation? Refused(PluginQueryTarget target, string why)
    {
        _logger.Warning("plugin.data.refused ; plugin={Plugin} window={Window} source={Source}: {Reason}",
            target.PluginKey, target.WindowId, target.SourceId, why);
        return null;
    }
}
