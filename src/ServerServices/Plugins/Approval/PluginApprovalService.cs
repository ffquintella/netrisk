using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Plugins;
using ServerServices.Auth;
using ServerServices.Plugins.Manifest;
using ServerServices.Services;
using Tools;
using Tools.Security;
using ILogger = Serilog.ILogger;

namespace ServerServices.Plugins.Approval;

/// <inheritdoc cref="IPluginApprovalService"/>
/// <remarks>
/// Covered guard by guard by <c>PluginApprovalServiceTest</c> (T605), and the security-key step by
/// <c>PluginApprovalStepUpTest</c> (T620).
/// </remarks>
/// <param name="stepUp">Asks the administrator's security key. A host without it (the job host, the console) approves nothing.</param>
public class PluginApprovalService(ILogger logger, IDalService dalService, ISecurityKeyStepUpService? stepUp = null)
    : ServiceBase(logger, dalService), IPluginApprovalService
{
    private static readonly PluginInstallationState[] ActiveStates =
        [PluginInstallationState.Approved, PluginInstallationState.PartiallyApproved];

    private static readonly PluginInstallationState[] LiveStates =
    [
        PluginInstallationState.PendingApproval, PluginInstallationState.Approved, PluginInstallationState.PartiallyApproved,
        PluginInstallationState.BindingBroken, PluginInstallationState.Revoked
    ];

    /// <summary>One capability of a request, compared with the active installation's grant (D2.5).</summary>
    private sealed record CapabilityDelta(PluginManifestCapability Requested, PluginCapabilityDelta Delta,
        PluginCapabilityGrant? Previous, PluginCapabilityDecision CarriedDecision, PluginCapabilityParameters? CarriedParameters);

    // The approval tables are organisation-wide and the load gate runs with no principal, so no entity scope applies.
    private AuditableContext Open(PluginApprovalActor? actor = null)
    {
        var context = DalService.GetContext(withIdentity: false, bypassEntityScope: true);
        if (actor?.UserId is { } userId)
        {
            context.UserId = userId;
            context.AuditActor = actor.Name;
        }

        return context;
    }

    public async Task<PluginRegistration> RegisterAsync(PluginPackageCandidate candidate, PluginApprovalActor actor)
    {
        await using var db = Open(actor);
        var manifest = candidate.Manifest;
        var now = DateTime.UtcNow;

        var existing = await db.PluginInstallations.Include(i => i.Grants)
            .FirstOrDefaultAsync(i => i.PluginKey == manifest.Id && i.PackageSha256 == candidate.PackageSha256);
        if (existing is not null)
        {
            await ReopenAsync(db, existing, candidate, actor, now);
            return new PluginRegistration(await ViewAsync(db, existing), ActiveStates.Contains(existing.State));
        }

        var active = await ActiveAsync(db, manifest.Id);
        var deltas = Deltas(manifest, IsDowngrade(manifest.Version, active) ? null : active);
        var installation = new PluginInstallation
        {
            PluginKey = manifest.Id, PluginName = manifest.Name, PluginVersion = manifest.Version,
            Publisher = manifest.Publisher, ManifestSchema = manifest.Schema, ManifestSha256 = candidate.ManifestSha256,
            PackageSha256 = candidate.PackageSha256, ManifestJson = candidate.ManifestJson,
            SignatureThumbprint = candidate.SignatureThumbprint, SignatureTrusted = candidate.SignatureTrusted,
            InstallDirectory = candidate.InstallDirectory, State = PluginInstallationState.PendingApproval,
            CallerSalt = active?.CallerSalt ?? RandomGenerator.RandomToken(32), CreatedAt = now
        };

        foreach (var delta in deltas)
            installation.Grants.Add(new PluginCapabilityGrant
            {
                Capability = delta.Requested.Id, Required = delta.Requested.Required,
                RequestedParameters = delta.Requested.Parameters is null ? null : PluginCapabilityRules.Canonical(delta.Requested.Parameters),
                Decision = PluginCapabilityDecision.Pending, CarriedOverFromId = delta.Previous?.Id, CreatedAt = now
            });

        db.PluginInstallations.Add(installation);
        db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.Registered, actor, now));

        var carry = active is not null && CanCarryOver(candidate, active, deltas);
        if (carry)
        {
            foreach (var (grant, delta) in installation.Grants.Zip(deltas))
            {
                Decide(grant, delta.CarriedDecision, delta.CarriedParameters, actor, now);
                db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.CarriedOver, actor, now, grant.Capability,
                    grant.GrantedParameters));
            }

            installation.State = StateFromGrants(installation.Grants);
            installation.DecidedById = actor.UserId;
            installation.DecidedAt = now;
            Supersede(db, active!, actor, now);
        }

        await SaveGuardedAsync(db);
        Logger.Information("Plugin {Key} {Version} registered as {State}", installation.PluginKey, installation.PluginVersion,
            installation.State);
        return new PluginRegistration(await ViewAsync(db, installation), carry);
    }

    /// <summary>
    /// A package already known: its directory is refreshed; a re-upload of a rejected, revoked, superseded or uninstalled
    /// package is a new request for review, and a re-upload of a broken binding's own package restores it.
    /// Only an administrator's upload does any of that: the load pass finding the package on disk again changes nothing,
    /// or a revoked plugin would come back as a pending request on every start and a broken binding would heal itself.
    /// </summary>
    private async Task ReopenAsync(AuditableContext db, PluginInstallation existing, PluginPackageCandidate candidate,
        PluginApprovalActor actor, DateTime now)
    {
        if (actor.UserId is null) return;

        if (!string.Equals(existing.InstallDirectory, candidate.InstallDirectory, StringComparison.Ordinal))
        {
            existing.InstallDirectory = candidate.InstallDirectory;
            existing.UpdatedAt = now;
        }

        // A broken binding comes back on its own only while no other version is active: two approved versions of one
        // plugin would both load. Otherwise the re-upload is a new request, and approving it supersedes the other.
        var anotherActive = existing.State == PluginInstallationState.BindingBroken &&
                            await ActiveAsync(db, existing.PluginKey, existing.Id) is not null;

        switch (existing.State)
        {
            case PluginInstallationState.PendingApproval or PluginInstallationState.Approved or PluginInstallationState.PartiallyApproved:
                break;
            case PluginInstallationState.BindingBroken when !anotherActive &&
                                                           ThumbprintMatches(existing.SignatureThumbprint, candidate.SignatureThumbprint):
                existing.State = StateFromGrants(existing.Grants);
                db.PluginGrantEvents.Add(Event(existing, PluginGrantEventKind.BindingRestored, actor, now));
                break;
            default:
                existing.State = PluginInstallationState.PendingApproval;
                existing.UnsignedAcknowledged = false;
                existing.DecidedById = null;
                existing.DecidedAt = null;
                foreach (var grant in existing.Grants)
                {
                    grant.Decision = PluginCapabilityDecision.Pending;
                    grant.GrantedParameters = null;
                    grant.DecidedById = null;
                    grant.DecidedAt = null;
                    grant.UpdatedAt = now;
                }

                db.PluginGrantEvents.Add(Event(existing, PluginGrantEventKind.Registered, actor, now));
                break;
        }

        await SaveGuardedAsync(db);
    }

    /// <summary>
    /// D2.5: no new or widened capability, not a downgrade, and signed by a trusted publisher that is not a different one.
    /// An unsigned upgrade is always reviewed: the unsigned acknowledgement is per package and only an administrator gives it.
    /// </summary>
    private static bool CanCarryOver(PluginPackageCandidate candidate, PluginInstallation active, IReadOnlyList<CapabilityDelta> deltas) =>
        !IsDowngrade(candidate.Manifest.Version, active) &&
        candidate.SignatureTrusted &&
        (active.SignatureThumbprint is null || ThumbprintMatches(active.SignatureThumbprint, candidate.SignatureThumbprint)) &&
        deltas.All(d => d.Delta == PluginCapabilityDelta.Unchanged) &&
        !deltas.Any(d => d.Requested is { Known: false, Required: true });

    private static List<CapabilityDelta> Deltas(PluginManifest manifest, PluginInstallation? active)
    {
        var deltas = new List<CapabilityDelta>();
        foreach (var requested in manifest.Capabilities)
        {
            var previous = active?.Grants.FirstOrDefault(g => g.Capability == requested.Id);
            if (active is null)
            {
                deltas.Add(new CapabilityDelta(requested, PluginCapabilityDelta.FirstReview, null, PluginCapabilityDecision.Pending, null));
                continue;
            }

            if (previous is null)
            {
                deltas.Add(new CapabilityDelta(requested, PluginCapabilityDelta.New, null, PluginCapabilityDecision.Pending, null));
                continue;
            }

            var request = requested.Parameters ?? new PluginCapabilityParameters();
            if (!requested.Known)
            {
                deltas.Add(new CapabilityDelta(requested, PluginCapabilityDelta.Unchanged, previous, PluginCapabilityDecision.Denied, null));
                continue;
            }

            if (previous.Decision == PluginCapabilityDecision.Granted)
            {
                var granted = PluginCapabilityRules.FromCanonical(previous.GrantedParameters) ?? new PluginCapabilityParameters();
                var widened = PluginCapabilityRules.WideningReason(requested.Id, granted, Without(request)) is not null;
                deltas.Add(widened
                    ? new CapabilityDelta(requested, PluginCapabilityDelta.Widened, previous, PluginCapabilityDecision.Pending, null)
                    : new CapabilityDelta(requested, PluginCapabilityDelta.Unchanged, previous, PluginCapabilityDecision.Granted,
                        PluginCapabilityRules.Intersect(requested.Id, granted, request)));
                continue;
            }

            // Denied or revoked before: the same or a narrower request keeps that answer; anything wider is asked again.
            var before = PluginCapabilityRules.FromCanonical(previous.RequestedParameters) ?? new PluginCapabilityParameters();
            deltas.Add(PluginCapabilityRules.WideningReason(requested.Id, before, request) is null
                ? new CapabilityDelta(requested, PluginCapabilityDelta.Unchanged, previous, PluginCapabilityDecision.Denied, null)
                : new CapabilityDelta(requested, PluginCapabilityDelta.Widened, previous, PluginCapabilityDecision.Pending, null));
        }

        return deltas;
    }

    /// <summary>A request compared with a grant: an entity restriction belongs to the grant, never to the request.</summary>
    private static PluginCapabilityParameters Without(PluginCapabilityParameters request)
    {
        var copy = PluginCapabilityRules.Clone(request);
        copy.EntityIds = null;
        return copy;
    }

    public async Task<IReadOnlyList<PluginApprovalRequestView>> GetPendingAsync()
    {
        await using var db = Open();
        var pending = await db.PluginInstallations.Include(i => i.Grants)
            .Where(i => i.State == PluginInstallationState.PendingApproval).OrderBy(i => i.CreatedAt).ToListAsync();

        var views = new List<PluginApprovalRequestView>();
        foreach (var installation in pending) views.Add(await ViewAsync(db, installation));
        return views;
    }

    public async Task<PluginApprovalRequestView> GetRequestAsync(int installationId)
    {
        await using var db = Open();
        return await ViewAsync(db, await FindAsync(db, installationId));
    }

    /// <summary>A decision that passed every check: what it will write, and whether that approves or rejects.</summary>
    private sealed record DecisionReview(PluginInstallation Installation, PluginInstallation? Active,
        IReadOnlyList<PlannedDecision> Plan, bool Rejected, bool HighRisk);

    /// <summary>D2.4 steps 1 to 3, shared by the challenge and the decision so both refuse the same things.</summary>
    private static async Task<DecisionReview> ReviewAsync(AuditableContext db, int installationId, PluginApprovalDecision decision)
    {
        var installation = await FindAsync(db, installationId);
        RequireState(installation, PluginApprovalRefusedException.NotPending, PluginInstallationState.PendingApproval);
        if (!DigestEquals(installation.ManifestSha256, decision.ManifestSha256))
            throw Refused(PluginApprovalRefusedException.ManifestDigestMismatch,
                "The package changed since the approval request was shown. Open the request again and review it.");

        var manifest = ManifestOf(installation);
        var active = await ActiveAsync(db, installation.PluginKey, installation.Id);
        var deltas = Deltas(manifest, IsDowngrade(manifest.Version, active) ? null : active);
        if (deltas.Any(d => d.Requested is { Known: false, Required: true }))
            throw Refused(PluginApprovalRefusedException.CannotBeApproved,
                "The plugin requires a capability this NetRisk does not support, so it cannot be approved. Reject it.");

        var plan = Plan(installation, deltas, decision);
        var granted = plan.Where(p => p.Decision == PluginCapabilityDecision.Granted).Select(p => p.Grant.Capability).ToList();
        var rejected = plan.Any(p => p.Grant.Required && p.Decision != PluginCapabilityDecision.Granted);
        var highRisk = granted.Any(PluginCapabilityIds.IsDataRead) && granted.Contains(PluginCapabilityIds.NetOutbound);

        if (!rejected && !installation.SignatureTrusted && !decision.AcknowledgeUnsigned)
            throw Refused(PluginApprovalRefusedException.UnsignedAcknowledgementRequired,
                "The package is not signed by a trusted publisher. Acknowledge that before approving it.");
        if (!rejected && highRisk && !decision.AcknowledgeHighRisk)
            throw Refused(PluginApprovalRefusedException.HighRiskAcknowledgementRequired,
                "The plugin would read data and call an outside service. Acknowledge that combination before approving it.");

        return new DecisionReview(installation, active, plan, rejected, highRisk);
    }

    public async Task<PluginApprovalProofChallenge> BeginDecisionProofAsync(int installationId, PluginApprovalDecision decision,
        PluginApprovalActor actor)
    {
        await using var db = Open(actor);
        var review = await ReviewAsync(db, installationId, decision);
        if (review.Rejected) return new PluginApprovalProofChallenge { Required = false };

        var (service, party) = StepUpFor(actor);
        var challenge = await service.BeginAsync(party, ActionOf(review, decision)) ?? throw NoSecurityKey();
        return new PluginApprovalProofChallenge
        {
            Required = true, ProofId = challenge.ProofId, OptionsJson = challenge.OptionsJson,
            ExpiresInSeconds = challenge.ExpiresInSeconds
        };
    }

    private (ISecurityKeyStepUpService Service, StepUpParty Party) StepUpFor(PluginApprovalActor actor) =>
        stepUp is not null && actor.UserId is { } userId
            ? (stepUp, new StepUpParty(userId, actor.Name, actor.SessionJti, actor.ClientAddress))
            : throw Refused(PluginApprovalRefusedException.SecurityKeyProofRequired,
                "Approving a plugin needs an administrator's security key, which cannot be asked for here.");

    /// <summary>
    /// T620: this administrator's own key answered this decision's challenge, just now and for the first time. Every path
    /// that makes a grant wider ends here; <c>RegisterAsync</c> only carries over what was already approved (D2.5).
    /// </summary>
    private async Task RequireProofAsync(DecisionReview review, PluginApprovalDecision decision, PluginApprovalActor actor)
    {
        var (service, party) = StepUpFor(actor);
        switch (await service.RedeemAsync(party, ActionOf(review, decision), decision.Proof?.Id, decision.Proof?.Assertion))
        {
            case StepUpOutcome.Accepted:
                return;
            case StepUpOutcome.NoSecurityKey:
                throw NoSecurityKey();
            case StepUpOutcome.ProofMissing:
                throw Refused(PluginApprovalRefusedException.SecurityKeyProofRequired,
                    "Approving a plugin needs your security key. Update the NetRisk client if it did not ask for it.");
            default:
                throw Refused(PluginApprovalRefusedException.SecurityKeyProofRefused,
                    "The security-key confirmation was not accepted, so nothing was approved. Approve again and use your key.");
        }
    }

    private static PluginApprovalRefusedException NoSecurityKey() => Refused(PluginApprovalRefusedException.SecurityKeyRequired,
        "Approving a plugin needs a security key, and your account has none. Register one first, or reject the plugin.");

    /// <summary>
    /// What a proof is bound to (T620): the package, the installation it replaces, and each capability as it will be
    /// written, with its parameters. Anything that would write something else is another decision.
    /// </summary>
    private static StepUpAction ActionOf(DecisionReview review, PluginApprovalDecision decision)
    {
        var installation = review.Installation;
        var content = JsonSerializer.Serialize(new object?[]
        {
            "plugin-approval", installation.Id, installation.PackageSha256, installation.ManifestSha256, review.Active?.Id,
            decision.AcknowledgeUnsigned, decision.AcknowledgeHighRisk, decision.EnableNow,
            review.Plan.OrderBy(p => p.Grant.Capability, StringComparer.Ordinal).Select(p => new object?[]
            {
                p.Grant.Capability, (int)p.Decision, PluginCapabilityRules.Canonical(p.Parameters), p.CarriedOver
            }).ToArray()
        });
        return new StepUpAction($"plugin installation {installation.Id}", HashTool.CreateSha256(content));
    }

    public async Task<PluginApprovalOutcome> DecideAsync(int installationId, PluginApprovalDecision decision, PluginApprovalActor actor)
    {
        await using var db = Open(actor);
        var review = await ReviewAsync(db, installationId, decision);
        var (installation, _, plan, rejected, highRisk) = review;
        // Last of the guards, so a proof is spent only on a decision that would otherwise be taken.
        if (!rejected) await RequireProofAsync(review, decision, actor);

        var now = DateTime.UtcNow;
        foreach (var step in plan)
        {
            Decide(step.Grant, step.Decision, step.Parameters, actor, now);
            if (!step.CarriedOver) step.Grant.CarriedOverFromId = null;
            var kind = step.CarriedOver ? PluginGrantEventKind.CarriedOver
                : step.Decision == PluginCapabilityDecision.Granted ? PluginGrantEventKind.Granted : PluginGrantEventKind.Denied;
            db.PluginGrantEvents.Add(Event(installation, kind, actor, now, step.Grant.Capability, step.Grant.GrantedParameters));
        }

        installation.DecidedById = actor.UserId;
        installation.DecidedAt = now;
        installation.UpdatedAt = now;
        var remove = new List<string>();

        if (rejected)
        {
            installation.State = PluginInstallationState.Rejected;
            db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.Rejected, actor, now));
            remove.Add(installation.InstallDirectory);
        }
        else
        {
            installation.State = StateFromGrants(installation.Grants);
            installation.UnsignedAcknowledged = !installation.SignatureTrusted;
            if (installation.UnsignedAcknowledged)
                db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.UnsignedAcknowledged, actor, now));
            if (highRisk)
                db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.HighRiskAcknowledged, actor, now));
            // A package that asks for nothing has no capability to record a decision about: the approval is its own event.
            if (plan.Count == 0)
                db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.Granted, actor, now));

            foreach (var other in await db.PluginInstallations
                         .Where(i => i.PluginKey == installation.PluginKey && i.Id != installation.Id && ActiveStates.Contains(i.State))
                         .ToListAsync())
            {
                Supersede(db, other, actor, now);
                remove.Add(other.InstallDirectory);
            }
        }

        await SaveGuardedAsync(db);
        Logger.Information("Plugin {Key} {Version} decided: {State} by {Actor}", installation.PluginKey,
            installation.PluginVersion, installation.State, actor.Name);
        return Outcome(installation, remove, disable: false,
            rejected ? "The plugin was rejected: a required capability was denied." : "The plugin was approved.",
            rejected ? null : installation.InstallDirectory);
    }

    private sealed record PlannedDecision(PluginCapabilityGrant Grant, PluginCapabilityDecision Decision,
        PluginCapabilityParameters? Parameters, bool CarriedOver);

    /// <summary>D2.4 step 2, validated whole before anything changes: one decision per open question, narrowing only.</summary>
    private static List<PlannedDecision> Plan(PluginInstallation installation, IReadOnlyList<CapabilityDelta> deltas,
        PluginApprovalDecision decision)
    {
        var inputs = new Dictionary<string, PluginCapabilityDecisionInput>(StringComparer.Ordinal);
        foreach (var input in decision.Decisions)
        {
            if (!inputs.TryAdd(input.Capability ?? string.Empty, input))
                throw Refused(PluginApprovalRefusedException.DuplicateDecision, $"'{input.Capability}' is decided twice.");
            if (installation.Grants.All(g => g.Capability != input.Capability))
                throw Refused(PluginApprovalRefusedException.UnrequestedCapability, $"The plugin does not request '{input.Capability}'.");
        }

        var plan = new List<PlannedDecision>();
        foreach (var delta in deltas)
        {
            var grant = installation.Grants.Single(g => g.Capability == delta.Requested.Id);
            inputs.TryGetValue(grant.Capability, out var input);

            if (!delta.Requested.Known)
            {
                if (input is { Grant: true })
                    throw Refused(PluginApprovalRefusedException.UnsupportedCapability,
                        $"'{grant.Capability}' is not supported by this NetRisk and can only be denied.");
                plan.Add(new PlannedDecision(grant, PluginCapabilityDecision.Denied, null, false));
                continue;
            }

            if (input is null)
            {
                if (delta.Delta != PluginCapabilityDelta.Unchanged)
                    throw Refused(PluginApprovalRefusedException.MissingDecision, $"'{grant.Capability}' needs a decision.");
                plan.Add(new PlannedDecision(grant, delta.CarriedDecision, delta.CarriedParameters, true));
                continue;
            }

            if (!input.Grant)
            {
                plan.Add(new PlannedDecision(grant, PluginCapabilityDecision.Denied, null, false));
                continue;
            }

            var requested = delta.Requested.Parameters ?? new PluginCapabilityParameters();
            var parameters = PluginCapabilityRules.Complete(grant.Capability, requested, input.Parameters);
            if (PluginCapabilityRules.WideningReason(grant.Capability, requested, parameters) is { } reason)
                throw Refused(PluginApprovalRefusedException.Widens, $"'{grant.Capability}' cannot be granted that way: {reason}.");
            plan.Add(new PlannedDecision(grant, PluginCapabilityDecision.Granted, parameters, false));
        }

        return plan;
    }

    public async Task<PluginApprovalOutcome> RejectAsync(int installationId, PluginApprovalActor actor)
    {
        await using var db = Open(actor);
        var installation = await FindAsync(db, installationId);
        RequireState(installation, PluginApprovalRefusedException.NotPending, PluginInstallationState.PendingApproval);

        var now = DateTime.UtcNow;
        installation.State = PluginInstallationState.Rejected;
        installation.DecidedById = actor.UserId;
        installation.DecidedAt = now;
        installation.UpdatedAt = now;
        db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.Rejected, actor, now));
        await SaveGuardedAsync(db);

        return Outcome(installation, [installation.InstallDirectory], disable: false, "The plugin was rejected.");
    }

    public async Task<PluginApprovalOutcome> RevokeAsync(int installationId, string capability, PluginApprovalActor actor)
    {
        await using var db = Open(actor);
        var installation = await FindAsync(db, installationId);
        RequireState(installation, PluginApprovalRefusedException.NotActive, ActiveStates);

        var all = string.Equals(capability, PluginRevokeRequest.All, StringComparison.Ordinal);
        var targets = installation.Grants
            .Where(g => g.Decision == PluginCapabilityDecision.Granted && (all || g.Capability == capability)).ToList();
        if (!all && targets.Count == 0)
            throw Refused(PluginApprovalRefusedException.NotGranted, $"'{capability}' is not granted to this plugin.");

        var now = DateTime.UtcNow;
        foreach (var grant in targets)
        {
            Decide(grant, PluginCapabilityDecision.Revoked, null, actor, now);
            db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.Revoked, actor, now, grant.Capability));
        }

        var revokesPlugin = all || targets.Any(g => g.Required);
        installation.State = revokesPlugin ? PluginInstallationState.Revoked : StateFromGrants(installation.Grants);
        installation.UpdatedAt = now;
        if (revokesPlugin) db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.Revoked, actor, now));
        await SaveGuardedAsync(db);

        return Outcome(installation, [], disable: revokesPlugin,
            revokesPlugin ? "The plugin was revoked and switched off." : $"'{capability}' was revoked.");
    }

    public async Task<PluginGrantEventPage> GetHistoryAsync(string pluginKey, int page, int pageSize)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        await using var db = Open();
        var query = db.PluginGrantEvents.AsNoTracking().Where(e => e.PluginKey == pluginKey);
        var items = await query.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(e => new PluginGrantEventView
            {
                Id = e.Id, InstallationId = e.PluginInstallationId, PluginKey = e.PluginKey,
                PluginVersion = e.PluginInstallation.PluginVersion, Event = e.Event, Capability = e.Capability,
                Parameters = e.Parameters, Actor = e.Actor, CreatedAt = e.CreatedAt
            }).ToListAsync();

        return new PluginGrantEventPage { Items = items, Page = page, PageSize = pageSize, Total = await query.CountAsync() };
    }

    public async Task<PluginDataAccessPage> GetAccessLogAsync(string pluginKey, int page, int pageSize)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        await using var db = Open();
        var query = db.PluginDataAccessEvents.AsNoTracking().Where(e => e.PluginInstallation.PluginKey == pluginKey);
        var items = await query.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(e => new PluginDataAccessEventView
            {
                Id = e.Id, InstallationId = e.PluginInstallationId, PluginVersion = e.PluginInstallation.PluginVersion,
                UserId = e.UserId, UserName = e.User == null ? null : e.User.Name, Capability = e.Capability,
                Operation = e.Operation, SourceId = e.SourceId, RowCount = e.RowCount, Outcome = e.Outcome,
                TargetHost = e.TargetHost, CorrelationId = e.CorrelationId, CreatedAt = e.CreatedAt
            }).ToListAsync();

        return new PluginDataAccessPage { Items = items, Page = page, PageSize = pageSize, Total = await query.CountAsync() };
    }

    public async Task<PluginActiveInstallation?> GetActiveInstallationAsync(string pluginKey)
    {
        await using var db = Open();
        var active = await db.PluginInstallations.AsNoTracking()
            .Where(i => i.PluginKey == pluginKey && ActiveStates.Contains(i.State)).OrderByDescending(i => i.Id).FirstOrDefaultAsync();
        return active is null ? null : ActiveInstallation(active);
    }

    public async Task<IReadOnlyList<PluginActiveInstallation>> GetActiveInstallationsAsync()
    {
        await using var db = Open();
        var active = await db.PluginInstallations.AsNoTracking().Where(i => ActiveStates.Contains(i.State)).ToListAsync();

        var installations = new List<PluginActiveInstallation>();
        foreach (var installation in active.GroupBy(i => i.PluginKey, StringComparer.Ordinal).Select(g => g.MaxBy(i => i.Id)!)
                     .OrderBy(i => i.PluginName, StringComparer.Ordinal).ThenBy(i => i.Id))
        {
            try
            {
                installations.Add(ActiveInstallation(installation));
            }
            catch (InvalidOperationException ex)
            {
                Logger.Error(ex, "Plugin installation {InstallationId} is left out: its stored manifest does not read", installation.Id);
            }
        }

        return installations;
    }

    private static PluginActiveInstallation ActiveInstallation(PluginInstallation active) => new()
    {
        InstallationId = active.Id, PluginKey = active.PluginKey, PluginName = active.PluginName,
        CallerSalt = active.CallerSalt, Manifest = ManifestOf(active)
    };

    public async Task<IReadOnlyDictionary<string, PluginCapabilityParameters>?> GetGrantsInForceAsync(int installationId)
    {
        await using var db = Open();
        var installation = await db.PluginInstallations.AsNoTracking()
            .Where(i => i.Id == installationId && ActiveStates.Contains(i.State))
            .Select(i => new
            {
                Grants = i.Grants.Where(g => g.Decision == PluginCapabilityDecision.Granted)
                    .Select(g => new { g.Capability, g.GrantedParameters }).ToList()
            }).FirstOrDefaultAsync();
        if (installation is null) return null;

        var inForce = new Dictionary<string, PluginCapabilityParameters>(StringComparer.Ordinal);
        foreach (var grant in installation.Grants)
        {
            try
            {
                if (PluginCapabilityRules.FromCanonical(grant.GrantedParameters) is { } parameters)
                    inForce[grant.Capability] = parameters;
                else
                    Logger.Error("Plugin installation {InstallationId}: the grant of {Capability} has no parameters; it grants nothing",
                        installationId, grant.Capability);
            }
            catch (JsonException ex)
            {
                Logger.Error(ex, "Plugin installation {InstallationId}: the grant of {Capability} does not read; it grants nothing",
                    installationId, grant.Capability);
            }
        }

        return inForce;
    }

    public async Task<PluginBinding?> GetActiveBindingAsync(string pluginKey)
    {
        await using var db = Open();
        var active = await db.PluginInstallations.AsNoTracking()
            .Where(i => i.PluginKey == pluginKey && ActiveStates.Contains(i.State)).OrderByDescending(i => i.Id).FirstOrDefaultAsync();
        return active is null ? null : Binding(active);
    }

    public async Task<PluginBinding?> GetBindingAsync(int installationId)
    {
        await using var db = Open();
        var installation = await db.PluginInstallations.AsNoTracking().FirstOrDefaultAsync(i => i.Id == installationId);
        return installation is null ? null : Binding(installation);
    }

    public async Task<PluginBinding?> GetBindingByDirectoryAsync(string directoryName)
    {
        await using var db = Open();
        var recorded = await db.PluginInstallations.AsNoTracking()
            .Where(i => i.InstallDirectory == directoryName && LiveStates.Contains(i.State))
            .OrderByDescending(i => i.Id).FirstOrDefaultAsync();
        return recorded is null ? null : Binding(recorded);
    }

    public async Task MarkBindingBrokenAsync(int installationId, string what)
    {
        await using var db = Open();
        var installation = await db.PluginInstallations.FirstOrDefaultAsync(i => i.Id == installationId);
        if (installation is null || !ActiveStates.Contains(installation.State)) return;

        var now = DateTime.UtcNow;
        installation.State = PluginInstallationState.BindingBroken;
        installation.UpdatedAt = now;
        db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.BindingBroken, PluginApprovalActor.System, now,
            parameters: JsonSerializer.Serialize(new Dictionary<string, string> { ["differs"] = what })));
        await db.SaveChangesAsync();
    }

    public async Task<PluginApprovalOutcome> RestoreBindingAsync(int installationId, PluginBindingObservation observed,
        PluginApprovalActor actor)
    {
        await using var db = Open(actor);
        var installation = await FindAsync(db, installationId);
        RequireState(installation, PluginApprovalRefusedException.NotBroken, PluginInstallationState.BindingBroken);
        if (await ActiveAsync(db, installation.PluginKey, installation.Id) is not null)
            throw Refused(PluginApprovalRefusedException.AnotherVersionActive,
                "Another version of this plugin is approved. Upload this version again to have it reviewed in its place.");

        var differs = Differs(installation, observed);
        if (differs is not null)
            throw Refused(PluginApprovalRefusedException.BindingMismatch,
                $"The files still differ from the approved package ({differs}). Upload the package again.");

        var now = DateTime.UtcNow;
        installation.State = StateFromGrants(installation.Grants);
        installation.UpdatedAt = now;
        db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.BindingRestored, actor, now));
        await SaveGuardedAsync(db);
        return Outcome(installation, [], disable: false, "The files match the approval again.");
    }

    /// <summary>Which recorded value the files no longer match, or null. Compared in constant time.</summary>
    public static string? Differs(PluginInstallation installation, PluginBindingObservation observed) =>
        Differs(installation.ManifestSha256, installation.PackageSha256, installation.SignatureThumbprint, observed);

    /// <inheritdoc cref="Differs(PluginInstallation, PluginBindingObservation)"/>
    public static string? Differs(PluginBinding binding, PluginBindingObservation observed) =>
        Differs(binding.ManifestSha256, binding.PackageSha256, binding.SignatureThumbprint, observed);

    private static string? Differs(string manifestSha256, string packageSha256, string? thumbprint,
        PluginBindingObservation observed)
    {
        if (!DigestEquals(manifestSha256, observed.ManifestSha256)) return "manifest_sha256";
        if (!DigestEquals(packageSha256, observed.PackageSha256)) return "package_sha256";
        return ThumbprintMatches(thumbprint, observed.SignatureThumbprint) ? null : "signature_thumbprint";
    }

    public async Task<string?> GetEnableRefusalAsync(string pluginName)
    {
        await using var db = Open();
        var states = await db.PluginInstallations.AsNoTracking().Where(i => i.PluginName == pluginName)
            .Select(i => i.State).ToListAsync();
        if (states.Count == 0 || states.Any(s => ActiveStates.Contains(s))) return null;
        return $"Plugin {pluginName} has a manifest and no approved installation. Approve it before switching it on.";
    }

    public async Task RecordSwitchAsync(string pluginName, bool enabled, PluginApprovalActor actor)
    {
        await using var db = Open(actor);
        var active = await db.PluginInstallations
            .Where(i => i.PluginName == pluginName && ActiveStates.Contains(i.State)).OrderByDescending(i => i.Id).FirstOrDefaultAsync();
        if (active is null) return;

        db.PluginGrantEvents.Add(Event(active, enabled ? PluginGrantEventKind.Enabled : PluginGrantEventKind.Disabled, actor,
            DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    public async Task MarkUninstalledAsync(string pluginName, PluginApprovalActor actor)
    {
        await using var db = Open(actor);
        var live = await db.PluginInstallations.Where(i => i.PluginName == pluginName && LiveStates.Contains(i.State)).ToListAsync();
        if (live.Count == 0) return;

        var now = DateTime.UtcNow;
        foreach (var installation in live)
        {
            installation.State = PluginInstallationState.Uninstalled;
            installation.UpdatedAt = now;
            db.PluginGrantEvents.Add(Event(installation, PluginGrantEventKind.Uninstalled, actor, now));
        }

        await SaveGuardedAsync(db);
    }

    /// <summary>
    /// D2.5: a lower version than the active one is never carried over; it is reviewed in full. So is a version that
    /// cannot be ordered against the active one (a row written before the manifest required dotted numbers).
    /// </summary>
    private static bool IsDowngrade(string version, PluginInstallation? active) =>
        active is not null && (!PluginVersionOrder.TryCompare(version, active.PluginVersion, out var order) || order < 0);

    /// <summary>
    /// <c>state</c> is the installation's concurrency token: two administrators acting on one request at once cannot
    /// both pass <see cref="RequireState"/>; the second save matches no row and is refused whole.
    /// </summary>
    private static async Task SaveGuardedAsync(AuditableContext db)
    {
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Refused(PluginApprovalRefusedException.ChangedConcurrently,
                "Another administrator changed this plugin installation at the same time. Open it again.");
        }
    }

    private static async Task<PluginInstallation?> ActiveAsync(AuditableContext db, string pluginKey, int? except = null) =>
        await db.PluginInstallations.Include(i => i.Grants)
            .Where(i => i.PluginKey == pluginKey && ActiveStates.Contains(i.State) && i.Id != except)
            .OrderByDescending(i => i.Id).FirstOrDefaultAsync();

    private static async Task<PluginInstallation> FindAsync(AuditableContext db, int installationId) =>
        await db.PluginInstallations.Include(i => i.Grants).FirstOrDefaultAsync(i => i.Id == installationId)
        ?? throw Refused(PluginApprovalRefusedException.NotFound, $"There is no plugin installation {installationId}.");

    private static void RequireState(PluginInstallation installation, string code, params PluginInstallationState[] states)
    {
        if (!states.Contains(installation.State))
            throw Refused(code, $"The installation is {installation.State}, so that is not possible.");
    }

    private static void Supersede(AuditableContext db, PluginInstallation old, PluginApprovalActor actor, DateTime now)
    {
        old.State = PluginInstallationState.Superseded;
        old.UpdatedAt = now;
        db.PluginGrantEvents.Add(Event(old, PluginGrantEventKind.Superseded, actor, now));
    }

    private static void Decide(PluginCapabilityGrant grant, PluginCapabilityDecision decision,
        PluginCapabilityParameters? parameters, PluginApprovalActor actor, DateTime now)
    {
        grant.Decision = decision;
        grant.GrantedParameters = decision == PluginCapabilityDecision.Granted ? PluginCapabilityRules.Canonical(parameters) : null;
        grant.DecidedById = actor.UserId;
        grant.DecidedAt = now;
        grant.UpdatedAt = now;
    }

    /// <summary>Approved when every capability is granted exactly as requested; anything denied or narrowed is partial.</summary>
    private static PluginInstallationState StateFromGrants(IEnumerable<PluginCapabilityGrant> grants) =>
        grants.All(g => g.Decision == PluginCapabilityDecision.Granted &&
                        g.GrantedParameters == PluginCapabilityRules.Canonical(
                            PluginCapabilityRules.FromCanonical(g.RequestedParameters)))
            ? PluginInstallationState.Approved
            : PluginInstallationState.PartiallyApproved;

    private static PluginGrantEvent Event(PluginInstallation installation, PluginGrantEventKind kind, PluginApprovalActor actor,
        DateTime now, string? capability = null, string? parameters = null) => new()
    {
        PluginInstallation = installation, PluginInstallationId = installation.Id, PluginKey = installation.PluginKey,
        Event = kind, Capability = capability, Parameters = parameters, ActorId = actor.UserId,
        Actor = actor.Name.Length > 64 ? actor.Name[..64] : actor.Name, CreatedAt = now
    };

    private static PluginBinding Binding(PluginInstallation installation) => new(installation.Id, installation.PluginKey,
        installation.PluginName, installation.PluginVersion, installation.ManifestSha256, installation.PackageSha256,
        installation.SignatureThumbprint, installation.InstallDirectory);

    private static PluginApprovalOutcome Outcome(PluginInstallation installation, IReadOnlyList<string> remove, bool disable,
        string message, string? activated = null) => new(
        new PluginApprovalResult
        {
            InstallationId = installation.Id, PluginKey = installation.PluginKey, State = installation.State, Message = message
        }, installation.PluginName, remove, disable, activated);

    private static PluginApprovalRefusedException Refused(string code, string message) => new(code, message);

    private static bool DigestEquals(string recorded, string? observed) =>
        observed is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(recorded.ToUpperInvariant()), Encoding.ASCII.GetBytes(observed.ToUpperInvariant()));

    private static bool ThumbprintMatches(string? recorded, string? observed) =>
        recorded is null ? observed is null : DigestEquals(recorded, observed);

    /// <summary>The manifest as reviewed, re-read from the stored text (the same bytes the digest was taken over).</summary>
    private static PluginManifest ManifestOf(PluginInstallation installation)
    {
        var read = PluginManifestReader.Parse(Encoding.UTF8.GetBytes(installation.ManifestJson), new Version(int.MaxValue, 0));
        return read.Manifest ?? throw new InvalidOperationException(
            $"The stored manifest of plugin installation {installation.Id} no longer reads: {read.Error}");
    }

    private async Task<PluginApprovalRequestView> ViewAsync(AuditableContext db, PluginInstallation installation)
    {
        var manifest = ManifestOf(installation);
        var pending = installation.State == PluginInstallationState.PendingApproval;
        var active = pending ? await ActiveAsync(db, installation.PluginKey, installation.Id) : null;
        var downgrade = IsDowngrade(installation.PluginVersion, active);
        var deltas = Deltas(manifest, downgrade ? null : active);

        var view = new PluginApprovalRequestView
        {
            InstallationId = installation.Id, PluginKey = installation.PluginKey, PluginName = installation.PluginName,
            PluginVersion = installation.PluginVersion, DeclaredPublisher = installation.Publisher,
            Signer = new PluginSignerView
            {
                Signed = installation.SignatureThumbprint is not null, Trusted = installation.SignatureTrusted,
                Thumbprint = installation.SignatureThumbprint
            },
            PackageSha256 = installation.PackageSha256, ManifestSha256 = installation.ManifestSha256,
            ManifestSchema = installation.ManifestSchema, Description = manifest.Description?.Text, State = installation.State,
            UpgradeFromVersion = active?.PluginVersion,
            IsDowngrade = downgrade,
            RequiresUnsignedAcknowledgement = !installation.SignatureTrusted,
            CanBeApproved = pending && !deltas.Any(d => d.Requested is { Known: false, Required: true }),
            CreatedAt = installation.CreatedAt,
            Windows = manifest.Windows.Select(w => new PluginWindowReadsView
            {
                WindowId = w.Id, Title = w.Title.Text, Reads = w.Sources.SelectMany(s => s.Reads).Distinct().ToList()
            }).ToList()
        };

        foreach (var delta in deltas)
        {
            var grant = installation.Grants.FirstOrDefault(g => g.Capability == delta.Requested.Id);
            view.Capabilities.Add(new PluginCapabilityRequestView
            {
                Capability = delta.Requested.Id, Known = delta.Requested.Known, Required = delta.Requested.Required,
                Requested = delta.Requested.Parameters,
                Granted = pending ? delta.CarriedParameters : PluginCapabilityRules.FromCanonical(grant?.GrantedParameters),
                Delta = delta.Delta,
                NeedsDecision = pending && delta.Requested.Known && delta.Delta != PluginCapabilityDelta.Unchanged,
                Decision = pending ? delta.CarriedDecision : grant?.Decision ?? PluginCapabilityDecision.Pending,
                PublisherWhy = delta.Requested.Why?.Text
            });
        }

        if (active is not null)
            foreach (var dropped in active.Grants.Where(g => manifest.Capability(g.Capability) is null))
                view.Capabilities.Add(new PluginCapabilityRequestView
                {
                    Capability = dropped.Capability, Known = PluginCapabilityIds.IsKnown(dropped.Capability),
                    Delta = PluginCapabilityDelta.NoLongerRequested, Decision = PluginCapabilityDecision.Denied
                });

        return view;
    }
}
