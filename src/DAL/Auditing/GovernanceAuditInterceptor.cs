using System.Collections.Concurrent;
using System.Globalization;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

namespace DAL.Auditing;

/// <summary>
/// Writes one <c>audit_logs</c> row per changed field on the risk-governance aggregate
/// (Track 8 milestone 8.4.1) and on hosts and their services (S38, T234).
///
/// This exists alongside — not instead of — the JSON <c>audit</c> table the context already writes.
/// That table answers forensic questions with a blob per save; it cannot answer "who lowered this
/// risk's impact from 4 to 2, and when" without parsing every row. This one can, with an index.
///
/// Two deliberate limits. The scope is an <see cref="AuditedTypes">allowlist</see>, because a global
/// trail over a vulnerability import would write millions of rows nobody reads. And the write is
/// best-effort: an auditing failure logs and lets the business save through, exactly as the existing
/// audit path does. An audit trail that can block a risk from being saved is a new outage source.
///
/// Hosts are in because "what changed on this host, and who or what changed it" is the question the
/// Hosts view's History tab answers, and the scanner, CMDB and posture imports that rewrite
/// criticality, owner, environment and risk score all save through here — so an import is
/// attributed without any import having to remember to log. Vulnerabilities stay out for the reason
/// above. Two host columns are ignored because every import pass stamps them whether or not anything
/// else changed: <see cref="Host.LastVerificationDate"/> and <see cref="Host.RiskScoreUpdatedAt"/>.
/// Recording them would bury the edits a person cares about under one row per host per scan; the
/// risk score itself is still recorded when it moves.
///
/// The entity map is in whole since S68 (T510): the hierarchy, the status and every property value, a person's included,
/// capped and with secret-like keys redacted by <see cref="EntityPropertyTrail"/>.
///
/// Seven types are in for their removal only (T658, T660–T662, <see cref="DeletionAuditedTypes"/>), and the rows a deletion
/// takes with it by database cascade are in through <see cref="CascadeDeletionTrail"/>.
/// </summary>
public class GovernanceAuditInterceptor : SaveChangesInterceptor
{
    /// <summary>
    /// One stateless instance for the process. A fresh instance per context would multiply EF's
    /// internal service-provider cache entries, which is a documented way to leak memory.
    /// </summary>
    public static readonly GovernanceAuditInterceptor Instance = new();

    /// <summary>
    /// The governance aggregate, by CLR type name. Everything an auditor samples when testing
    /// ISO 27001 6.1.3 / SOC 2 CC3.x: the risk, its scores, its treatment, its approvals, the
    /// exceptions granted against it, the appetite those exceptions were measured against, and the
    /// business review decisions.
    /// </summary>
    public static readonly HashSet<string> AuditedTypes = new(StringComparer.Ordinal)
    {
        nameof(Risk),
        nameof(RiskScoring),
        nameof(Mitigation),
        nameof(MitigationTask),
        nameof(MgmtReview),
        nameof(RiskAcceptance),
        nameof(RiskAppetite),

        // M72 (S55 D5, T465): the closure of a risk — who closed it, why and when — and its removal, which is the reopening.
        // The author and the date are stamped by the server (RisksController.CloseRisk), so the row is evidence.
        nameof(Closure),
        nameof(RiskReviewCampaignItem),
        nameof(EntityRiskReviewer),
        nameof(Host),
        nameof(HostsService),

        // Stage 9.1 (S41 §4.3): who linked a risk to which objective, process, service, data or
        // asset, and every promotion or demotion between Declared and Legacy. Recorded here; the
        // per-risk trail does not display it yet (S41 §3, negative scope).
        nameof(RiskChainLink),

        // Stage 9.3 (S43 §4.4): the continuity objectives that set process criticality and the flag 4
        // basis, the dependencies the cascade reads, and the restoration-test evidence — including its
        // voiding.
        nameof(BusinessImpactAnalysis),
        nameof(BiaDependency),
        nameof(RestorationTest),

        // Stage 9.4 (S45 §4.6): the ATT&CK techniques of a risk scenario, like its chain links. The
        // finding-side associations, the KEV catalogue and the EPSS readings are not audited: Vulnerability
        // is not either, and a 1 500-row catalogue would bury the trail.
        nameof(RiskAttackTechnique),

        // Stage 9.5 (S46 §4.10): every declaration, withdrawal and derived change of a mandatory flag —
        // including a derived flag reverting when its basis is lost, which must never be silent — and every
        // Phase 4 decision, the automatic Gate A ones included.
        nameof(RiskFlag),
        nameof(RiskDecision),

        // Stage 9.6 (S47 §4.10): the treatment option and monetary cost Gate C computes against, the
        // dependencies Gate D schedules by, and the target level — who set each, and every change.
        nameof(MitigationEconomics),
        nameof(MitigationDependency),
        nameof(RiskTarget),

        // Stage 9.7 (S48 §4.9): the inputs people declare — the loss components, the correlations between
        // scenarios and the monetary tolerances of the appetite. The computed tail statistics are not audited:
        // they are recomputed nightly and would bury the trail; the change that matters, flag 8, is a RiskFlag.
        nameof(RiskLossComponent),
        nameof(RiskCorrelation),
        nameof(RiskAppetiteTailLimit),

        // Stage 9.8 (S49 §4.11): the indicator and its tolerance — who relaxed it —, every reading and every voiding,
        // who linked and unlinked an indicator from a risk (unlinking removes a gate), who declared each reassessment
        // event, and each trigger that put a risk back in front of somebody.
        nameof(Kri),
        nameof(KriReading),
        nameof(KriRisk),
        nameof(ReassessmentEvent),
        nameof(RiskReassessmentTrigger),

        // Stage 9.9 (S50 §4.8): who archived a risk and why, the conditions that reopen it, every quarterly review and
        // every reopening — by whom or by which event; who matched an incident to which risks (the backtest is the
        // evidence the "unforeseen" rate is computed from); and the committee — its required approvals, who sits on it,
        // every decision submitted to it and every vote.
        nameof(RiskArchive),
        nameof(RiskArchiveCondition),
        nameof(RiskArchiveReview),
        nameof(IncidentBacktest),
        nameof(IncidentBacktestRisk),
        nameof(RiskCommittee),
        nameof(RiskCommitteeMember),
        nameof(RiskCommitteeDecision),
        nameof(RiskCommitteeVote),

        // M75 (S65 D2, D5, D7): who appointed or ended a committee's secretary, every meeting requested, scheduled, held or
        // cancelled, and every minutes and resolution registered — each row naming the acting capacity it was done under.
        nameof(RiskCommitteeSecretary),
        nameof(RiskCommitteeMeeting),
        nameof(RiskCommitteeMinutes),
        nameof(RiskCommitteeResolution),

        // Stage 9.10 (S51 §4.10): the supplier record — its contract, SLA, contracted RTO/RPO, right to audit and exit
        // plan —, what it supplies or processes, its sub-processors and data locations, every HECVAT recorded, replaced
        // (through the assessment's answers_updated_at) or voided, and every SBOM imported or removed. Not the answers
        // nor the SBOM components: up to two thousand and ten thousand rows per upload would bury the trail (S51 D12).
        nameof(ThirdParty),
        nameof(ThirdPartyLink),
        nameof(ThirdPartySubprocessor),
        nameof(ThirdPartyDataLocation),
        nameof(ThirdPartyAssessment),
        nameof(ThirdPartySbom),

        // Stage 9.11 (S52 §4.10): the catalogue of each data record — its personal-data category, every purpose with its
        // legal basis, retention, location and transfer —, every legal requirement and who linked one to a risk, and every
        // RIPD with what it covers, its approval and its retirement. The catalogue describes kinds of data, so no row here
        // carries a data subject's value.
        nameof(LegalRequirement),
        nameof(DataCatalogueEntry),
        nameof(DataCataloguePurpose),
        nameof(DataCatalogueLocation),
        nameof(Dpia),
        nameof(DpiaLink),
        nameof(RiskLegalRequirement),

        // Stage 9.12 (S53 §4.8): the model inventory — purpose, vendor, version, status, risk tier, oversight, owner, and every
        // retirement —, the data each model uses, every metric reading and every voiding, every human override with its author
        // and reason, and who linked a model to a risk (the link derives flag 11).
        nameof(AiModel),
        nameof(AiModelDataLink),
        nameof(AiModelMetricReading),
        nameof(AiModelOverride),
        nameof(AiModelRisk),

        // T241 (S39 D-17, S40 §7.5): the entity map. A change of parent moves access (T292) and the risk index's inputs.
        // The properties are EAV rows, so each is its own record: a value change is an Update row naming old and new, a
        // value set or cleared a Create or Delete row. S68 (T510): every property, a person's included, through
        // EntityPropertyTrail (capped, secret-like keys redacted); see EntityPropertyRowsFor.
        nameof(Entity),
        nameof(EntitiesProperty),

        // M53, T243 (S39 §12.5, §13.1; S40 §7.5): every transition and every field of an index profile — the weights the
        // committee approved, by whom, under which reference and grant. Not the snapshot or object rows: insert-only,
        // tens of thousands a day, they would bury the trail.
        nameof(RiskIndexProfile),

        // M55, T263 (S40 §7.5): a vendor → entity rule moves attribution and, with it, who sees a host; every host it
        // restamps is recorded through Host above.
        nameof(VendorEntityMapping),

        // M56, T265 (S40 §7.5): the default entity and the sync options of a Tenable connection move attribution and
        // sources; the keys and the sync state are in IgnoredFields, so a credential never reaches the trail.
        nameof(TenableConnection),

        // M58, T283 (S39 D-22, §9.5): the product inputs that move the index. The SLA policy sets every finding's due date
        // (GOV.T). The two cadence tables are keyless in the schema and the model, so EF never tracks a write to them and
        // these two entries record nothing today; they are here so that a key and a write path, if ever added, are
        // audited from the first save. IndexInputsAuditTest pins both halves.
        nameof(SlaConfiguration),
        nameof(ReviewLevel),
        nameof(RiskLevel),

        // M58, T279 (S39 D-15, §12): the incident — its status, category, kind, severity, targets and resolution date move
        // the index's AME category. Its history is read through /Incidents/{id}/History, under the incident permission.
        // The free-text reporter name is in IgnoredFields: a person's name in an append-only table (LGPD art. 6, III).
        nameof(Incident),

        // M58, T291 (S39 I8, CMDB-REL): which applications a host runs moves the full-mode attribution and criticality
        // inheritance; who linked or unlinked one is recorded. Its last-seen stamp is churn, in IgnoredFields.
        nameof(HostApplicationLink),

        // T7 (connector spec S6 §6): a connector connection, as for Tenable above. ConfigVersion records that an operator
        // wrote its settings or a secret, never the value. IntegrationConnectionSecret is deliberately absent, so its value
        // column can never reach the trail; the cursors and the sync state are in IgnoredFields.
        nameof(IntegrationConnection)
    };

    /// <summary>
    /// T658: the types recorded here only when one is deleted, with the columns that say what was deleted. A finding, an
    /// assessment, a run, a response plan and its tasks are changed too often (or, for findings, imported by the thousand)
    /// for a row per field, but their deletion is final and reached only the JSON <c>audit</c> table: 90 days, a user id, and
    /// no word of the agent that did it. Not a full dump: descriptions, comments, notes and people stay out, since a
    /// deletion must not leave five years of them behind (LGPD art. 6, III). Read by no route yet: the per-record trail
    /// serves <see cref="AuditedTypes"/> under the risk permission, which is not the one that reads these.
    /// T660–T662 (S80, M108): a file (a process's document, an answer's evidence, any other attachment) and an action (an
    /// incident's timeline entry) as well: what it hung off, when, by whom, its type and size; never the content, never the file's
    /// name or an entry's text, either of which can carry personal data.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> DeletionAuditedTypes =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [nameof(Vulnerability)] =
            [
                nameof(Vulnerability.Id), nameof(Vulnerability.Title), nameof(Vulnerability.Severity),
                nameof(Vulnerability.Status), nameof(Vulnerability.HostId), nameof(Vulnerability.EntityId),
                nameof(Vulnerability.ImportSource), nameof(Vulnerability.FirstDetection)
            ],
            [nameof(Assessment)] =
            [
                nameof(Assessment.Id), nameof(Assessment.Name), nameof(Assessment.EntityId), nameof(Assessment.Created)
            ],
            [nameof(AssessmentRun)] =
            [
                nameof(AssessmentRun.Id), nameof(AssessmentRun.AssessmentId), nameof(AssessmentRun.EntityId),
                nameof(AssessmentRun.HostId), nameof(AssessmentRun.Status), nameof(AssessmentRun.RunDate),
                nameof(AssessmentRun.SubmittedAt), nameof(AssessmentRun.Score)
            ],
            [nameof(IncidentResponsePlan)] =
            [
                nameof(IncidentResponsePlan.Id), nameof(IncidentResponsePlan.Name), nameof(IncidentResponsePlan.Status),
                nameof(IncidentResponsePlan.HasBeenApproved), nameof(IncidentResponsePlan.ApprovalDate),
                nameof(IncidentResponsePlan.CreationDate)
            ],
            [nameof(IncidentResponsePlanTask)] =
            [
                nameof(IncidentResponsePlanTask.Id), nameof(IncidentResponsePlanTask.PlanId),
                nameof(IncidentResponsePlanTask.Name), nameof(IncidentResponsePlanTask.TaskType),
                nameof(IncidentResponsePlanTask.ExecutionOrder)
            ],
            [nameof(NrFile)] =
            [
                nameof(NrFile.Id), nameof(NrFile.Type), nameof(NrFile.Size), nameof(NrFile.Timestamp), nameof(NrFile.User),
                nameof(NrFile.ViewType), nameof(NrFile.EntityId), nameof(NrFile.DocumentedEntityId),
                nameof(NrFile.AssessmentRunAnswerId), nameof(NrFile.RiskId), nameof(NrFile.MitigationId),
                nameof(NrFile.IncidentId), nameof(NrFile.IncidentResponsePlanId), nameof(NrFile.RiskAcceptanceId)
            ],
            [nameof(NrAction)] =
            [
                nameof(NrAction.Id), nameof(NrAction.ObjectType), nameof(NrAction.IncidentId), nameof(NrAction.DateTime),
                nameof(NrAction.UserId)
            ]
        };

    /// <summary>Whether deleting a row of this type leaves a delete row.</summary>
    internal static bool RecordsDeletionOf(string type) => AuditedTypes.Contains(type) || DeletionAuditedTypes.ContainsKey(type);

    /// <summary>
    /// The <c>entities_properties</c> columns an Update row never names (S68, T510): <c>OldValue</c> is the row's own copy
    /// of the previous value and <c>Name</c> a label the client builds from the entity's name, so a row for either would
    /// store the same value, a person's included, a second time. The Value row already names old and new.
    /// </summary>
    private static readonly HashSet<string> EntityPropertyBookkeeping = new(StringComparer.Ordinal)
    {
        nameof(EntitiesProperty.OldValue),
        nameof(EntitiesProperty.Name)
    };

    /// <summary>
    /// The rows written with a provider temporary key in one save, per context, re-keyed once the save has the real id
    /// (S68, T511): see <see cref="BackFillTemporaryKeysAsync"/>. Weak, so a context that never saves again holds nothing.
    /// </summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DbContext, List<(AuditLog Row, EntityEntry Entry)>> TemporaryKeyed = new();

    /// <summary>
    /// The <c>settings</c> rows audited, by key (S43 §4.4, D18). <see cref="Setting"/> is deliberately
    /// <b>not</b> in <see cref="AuditedTypes"/>: that table also holds the backup password, and auditing
    /// the type would copy it into <c>audit_logs</c>. Only the keys listed here are recorded — the
    /// product parameters that change a governance result. T283 extends this list rather than adding a
    /// second mechanism.
    /// </summary>
    public static readonly HashSet<string> AuditedSettingNames = new(StringComparer.Ordinal)
    {
        ContinuitySettingKeys.RestorationTestValidityDays,
        ContinuitySettingKeys.UnverifiedThreatWeight,

        // Stage 9.7 (S48 §4.8): the two thresholds that derive flag 8.
        TailRiskSettingKeys.TailFlagMaxAnnualProbability,
        TailRiskSettingKeys.TailFlagCatastrophicLoss,

        // M53, T243 (S40 §11.4, §6.4): which roles approve an index profile, and whether the index is still in shadow.
        RiskIndexSettingKeys.ApproverRoles,
        RiskIndexSettingKeys.Publication,

        // M58, T283 (S39 D-22, §9.5): the cadence basis, the quantitative bands and the residual strategy.
        GovernanceSettingKeys.NextReviewDateUses,
        GovernanceSettingKeys.QuantitativeBandThresholds,
        GovernanceSettingKeys.RiskWorkflowResidualStrategy,

        // T666 (S7 §3.4.3): who silenced or narrowed the remediation-deadline alert, and when.
        SlaAlertSettingKeys.MinimumSeverity
    };

    /// <summary>
    /// <c>settings</c> rows audited by key prefix: the same allowlist as <see cref="AuditedSettingNames"/>, for a family of
    /// keys with one row per connector kind. T36 (connector spec S6 §8, O6.3): who moved a kind's engine switch, and when.
    /// </summary>
    public static readonly IReadOnlyList<string> AuditedSettingPrefixes = [ConnectorEngineSettingKeys.Prefix];

    /// <summary>Whether a <c>settings</c> row is recorded: a listed key, or a key under a listed prefix.</summary>
    public static bool IsAuditedSetting(string? name) =>
        name is not null && (AuditedSettingNames.Contains(name) ||
                             AuditedSettingPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)));

    /// <summary>
    /// Fields never worth a row: the primary key (already the row's subject) and the churn columns
    /// every save touches. A trail whose signal is buried under `last_update` changes is not read.
    /// Matched by property name across every audited type; no two audited types share one of these
    /// names with a different meaning.
    /// </summary>
    private static readonly HashSet<string> IgnoredFields = new(StringComparer.Ordinal)
    {
        nameof(Risk.LastUpdate),
        nameof(RiskScoring.ResidualUpdatedAt),
        nameof(RiskScoring.QuantComputedAt),
        nameof(Host.LastVerificationDate),
        nameof(Host.RiskScoreUpdatedAt),
        // M58, T281 (S39 D-18): stamped by every scan import, like the verification date.
        nameof(Host.LastAssessedAt),
        // M58, T291: restamped by every import that confirms the value; the value and its writer are still recorded.
        nameof(Host.InternetFacingSeenAt),
        nameof(HostApplicationLink.LastSeenAt),
        "UpdatedAt",

        // The entity map's own churn stamp, written on every save of the form (T241); who saved is the row's actor.
        nameof(Entity.Updated),

        // An index profile's attached preview (large, regenerable from its parameters' hash) and its draft concurrency
        // token (S40 §7.5). No other audited type has a property of either name.
        nameof(RiskIndexProfile.SensitivityReport),
        nameof(RiskIndexProfile.Revision),

        // A Tenable connection's credentials (S40 §7.5, §11.6) and its per-run sync state. IntegrationConnection reuses the
        // four sync-state names on purpose (connector spec S6 §2, §6); no other audited type has a property of these names.
        nameof(TenableConnection.EncryptedAccessKey),
        nameof(TenableConnection.EncryptedSecretKey),
        nameof(TenableConnection.FindingsCursor),
        nameof(TenableConnection.AssetsCursor),
        nameof(TenableConnection.NextDueAt),
        nameof(TenableConnection.LastSyncAt),
        nameof(TenableConnection.LastSyncStatus),
        nameof(TenableConnection.LastSyncError),

        // T7 (connector spec S6 §6): a connector connection's cursors move on every sync: run state, not configuration.
        nameof(IntegrationConnection.CursorsJson),

        // An incident's external reporter, typed as a name (T279): personal data the trail has no purpose for. The system
        // user who reported it (ReportedById) is still recorded. No other audited type has a property of this name.
        nameof(Incident.ReportedBy)
    };

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        Collect(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Collect(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        BackFillTemporaryKeysAsync(eventData.Context, sync: true, CancellationToken.None).GetAwaiter().GetResult();
        return base.SavedChanges(eventData, result);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        await BackFillTemporaryKeysAsync(eventData.Context, sync: false, cancellationToken);
        return await base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        if (eventData.Context is { } context) TemporaryKeyed.Remove(context);
        base.SaveChangesFailed(eventData);
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context) TemporaryKeyed.Remove(context);
        return base.SaveChangesFailedAsync(eventData, cancellationToken);
    }

    private static void Collect(DbContext? context)
    {
        if (context is null) return;

        // A save that failed or was abandoned left nothing to re-key.
        TemporaryKeyed.Remove(context);
        var cascaded = CascadeDeletionTrail.Take(context);

        try
        {
            // The background principal's Sid is not a user row on every install, and audit_logs.user_id is a foreign key:
            // a job's save recorded it died on fk_audit_logs_user_id. AuditUserId leaves that principal out (T520: by its
            // identity, not its number) and the actor column names who it was instead.
            var userId = context is AuditableContext auditable ? auditable.AuditUserId : null;
            var actor = context is AuditableContext ac ? ac.AuditActor : AuditableContext.SystemActor;

            // A caller that records the save elsewhere supplies the id (T264: the risk-context batch's batch_id); else the
            // ambient scope of the request (S68, T512); else one per save.
            var correlationId = context is AuditableContext { AuditCorrelationId: { Length: > 0 } supplied }
                ? Truncate(supplied, 64)!
                : AuditCorrelation.CurrentId is { Length: > 0 } ambient
                    ? Truncate(ambient, 64)!
                    : Guid.NewGuid().ToString("N")[..32];
            var occurredAt = DateTime.UtcNow;

            var rows = new List<AuditLog>();
            var temporaryKeyed = new List<(AuditLog Row, EntityEntry Entry)>();

            var entries = context.ChangeTracker.Entries().ToList();

            foreach (var entry in entries)
            {
                if (entry.Entity is AuditLog) continue;
                if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                    continue;

                if (entry.Entity is Setting setting)
                {
                    if (IsAuditedSetting(setting.Name))
                        rows.AddRange(SettingRowsFor(entry, setting, userId, actor, correlationId, occurredAt));
                    continue;
                }

                var type = entry.Entity.GetType().Name;
                if (!(entry.State == EntityState.Deleted ? RecordsDeletionOf(type) : AuditedTypes.Contains(type))) continue;

                var written = entry.Entity is EntitiesProperty
                    ? EntityPropertyRowsFor(entry, userId, actor, correlationId, occurredAt).ToList()
                    : RowsFor(entry, userId, actor, correlationId, occurredAt).ToList();
                rows.AddRange(written);

                // S68 (T511): the entity map's create rows are re-keyed after the save when the provider allocates the id.
                if (entry.State == EntityState.Added && entry.Entity is Entity or EntitiesProperty && HasTemporaryKey(entry))
                    temporaryKeyed.AddRange(written.Select(row => (row, entry)));
            }

            // T658: what the database removes with a deleted row. One the save also deletes itself is already above.
            var deleted = rows.Where(r => r.Action == AuditLogAction.Delete).Select(r => (r.EntityType, r.EntityId)).ToHashSet();
            rows.AddRange(cascaded.Where(c => deleted.Add((c.EntityType, c.EntityId)))
                .Select(c => New(c.EntityType, c.EntityId, string.Empty, c.Values, null, AuditLogAction.Delete, userId, actor,
                    correlationId, occurredAt)));

            // Added after the loop: adding to a DbSet mutates the change tracker, and mutating it
            // while enumerating is how this kind of interceptor usually breaks.
            foreach (var row in rows) context.Add(row);

            if (temporaryKeyed.Count > 0) TemporaryKeyed.AddOrUpdate(context, temporaryKeyed);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error writing the governance audit trail");
        }
    }

    /// <summary>
    /// One <c>entities_properties</c> row's trail (S68, T510): a create or delete row whose value is
    /// <see cref="EntityPropertyTrail.Dump"/>, or one Update row per changed column other than the
    /// <see cref="EntityPropertyBookkeeping"/> ones. Values go through <see cref="EntityPropertyTrail.Recordable"/>, keyed
    /// by the current or the original key, whichever is secret-like, so renaming a key cannot expose a redacted value.
    /// </summary>
    private static IEnumerable<AuditLog> EntityPropertyRowsFor(EntityEntry entry, int? userId, string actor,
        string correlationId, DateTime occurredAt)
    {
        var key = KeyOf(entry);
        string? Original(string name) => entry.Property(name).OriginalValue?.ToString();
        string? Current(string name) => entry.Property(name).CurrentValue?.ToString();
        int EntityOf(bool original) => (original ? entry.Property(nameof(EntitiesProperty.Entity)).OriginalValue
            : entry.Property(nameof(EntitiesProperty.Entity)).CurrentValue) as int? ?? 0;

        switch (entry.State)
        {
            // The field names the owning entity (T519), so the entity's history reads these rows through an index.
            case EntityState.Added:
                yield return New(nameof(EntitiesProperty), key, EntityPropertyTrail.OwnerField(EntityOf(false)), null,
                    EntityPropertyTrail.Dump(EntityOf(false), key, Current(nameof(EntitiesProperty.Type)),
                        Current(nameof(EntitiesProperty.Value))),
                    AuditLogAction.Create, userId, actor, correlationId, occurredAt);
                break;

            case EntityState.Deleted:
                yield return New(nameof(EntitiesProperty), key, EntityPropertyTrail.OwnerField(EntityOf(true)),
                    EntityPropertyTrail.Dump(EntityOf(true), key, Original(nameof(EntitiesProperty.Type)),
                        Original(nameof(EntitiesProperty.Value))),
                    null, AuditLogAction.Delete, userId, actor, correlationId, occurredAt);
                break;

            case EntityState.Modified:
                var originalKey = Original(nameof(EntitiesProperty.Type));
                var currentKey = Current(nameof(EntitiesProperty.Type));
                var valueKey = EntityPropertyTrail.IsRedactedKey(originalKey) ? originalKey : currentKey;

                foreach (var property in entry.Properties)
                {
                    if (!property.IsModified || property.Metadata.IsPrimaryKey()) continue;
                    var name = property.Metadata.Name;
                    if (EntityPropertyBookkeeping.Contains(name)) continue;

                    var oldValue = Stringify(property.OriginalValue);
                    var newValue = Stringify(property.CurrentValue);
                    if (oldValue == newValue) continue;

                    if (name == nameof(EntitiesProperty.Value))
                    {
                        oldValue = EntityPropertyTrail.Recordable(valueKey, oldValue);
                        newValue = EntityPropertyTrail.Recordable(valueKey, newValue);
                    }

                    yield return New(nameof(EntitiesProperty), key, name, oldValue, newValue, AuditLogAction.Update,
                        userId, actor, correlationId, occurredAt);
                }

                break;
        }
    }

    /// <summary>
    /// Whether the provider has not allocated the row's key yet (an identity insert, on a relational provider) — or, for a
    /// property row, its owning entity's: a property saved with its new entity names a placeholder owner until then.
    /// </summary>
    private static bool HasTemporaryKey(EntityEntry entry) =>
        entry.Properties.FirstOrDefault(p => p.Metadata.IsPrimaryKey()) is { IsTemporary: true } ||
        entry.Entity is EntitiesProperty && entry.Property(nameof(EntitiesProperty.Entity)).IsTemporary;

    /// <summary>
    /// Re-keys the create rows the save just wrote with a temporary key (S68, T511, T519): MariaDB allocates an entity's id
    /// on insert, so its create row named a negative placeholder (and a property's owner field a placeholder owner), and
    /// the entity's history could never find its creation.
    /// One UPDATE per row after the commit, straight to SQL so neither this interceptor nor the context's JSON audit sees
    /// it; best-effort like the rest of the trail — a failure logs and leaves the placeholder, as before.
    /// </summary>
    private static async Task BackFillTemporaryKeysAsync(DbContext? context, bool sync, CancellationToken ct)
    {
        if (context is null || !TemporaryKeyed.TryGetValue(context, out var pending)) return;
        TemporaryKeyed.Remove(context);
        if (!context.Database.IsRelational()) return;

        foreach (var (row, entry) in pending)
        {
            try
            {
                var id = KeyOf(entry);
                if (id <= 0 || row.Id <= 0) continue;

                var property = entry.Entity as EntitiesProperty;
                if (property is not null && property.Entity <= 0) continue;
                var dump = property is not null
                    ? EntityPropertyTrail.Dump(property.Entity, id, property.Type, property.Value)
                    : Describe(entry);
                var field = property is not null ? EntityPropertyTrail.OwnerField(property.Entity) : row.Field;

                var target = context.Set<AuditLog>().Where(a => a.Id == row.Id);
                if (sync)
                    target.ExecuteUpdate(s => s.SetProperty(a => a.EntityId, id).SetProperty(a => a.Field, field)
                        .SetProperty(a => a.NewValue, dump));
                else
                    await target.ExecuteUpdateAsync(s => s.SetProperty(a => a.EntityId, id).SetProperty(a => a.Field, field)
                        .SetProperty(a => a.NewValue, dump), ct);

                // The tracked copy follows without being marked modified, so a later save does not write it again.
                var tracked = context.Entry(row);
                if (tracked.State != EntityState.Detached) tracked.State = EntityState.Detached;
                row.EntityId = id;
                row.Field = field;
                row.NewValue = dump;
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Error re-keying the audit row {Row} of a new {Type}", row.Id, row.EntityType);
            }
        }
    }

    private static IEnumerable<AuditLog> RowsFor(EntityEntry entry, int? userId, string actor,
        string correlationId, DateTime occurredAt)
    {
        var type = entry.Entity.GetType().Name;
        var key = KeyOf(entry);

        switch (entry.State)
        {
            case EntityState.Added:
                // One summary row rather than one per property: on a create every field "changed",
                // and thirty rows saying so make the trail harder to read, not more complete. The
                // fields themselves are the record that was created.
                yield return New(type, key, string.Empty, null, Describe(entry), AuditLogAction.Create,
                    userId, actor, correlationId, occurredAt);
                break;

            case EntityState.Deleted:
                yield return New(type, key, string.Empty, Describe(entry), null, AuditLogAction.Delete,
                    userId, actor, correlationId, occurredAt);
                break;

            case EntityState.Modified:
                foreach (var property in entry.Properties)
                {
                    if (!property.IsModified) continue;
                    if (property.Metadata.IsPrimaryKey()) continue;
                    if (IgnoredFields.Contains(property.Metadata.Name)) continue;

                    var oldValue = Stringify(property.OriginalValue);
                    var newValue = Stringify(property.CurrentValue);
                    if (oldValue == newValue) continue;

                    yield return New(type, key, property.Metadata.Name, oldValue, newValue,
                        AuditLogAction.Update, userId, actor, correlationId, occurredAt);
                }

                break;
        }
    }

    /// <summary>
    /// A setting's key is its name, not an integer, so the row names the parameter in
    /// <see cref="AuditLog.Field"/> and leaves <see cref="AuditLog.EntityId"/> at 0 (S43 §4.4).
    /// </summary>
    private static IEnumerable<AuditLog> SettingRowsFor(EntityEntry entry, Setting setting, int? userId,
        string actor, string correlationId, DateTime occurredAt)
    {
        var value = entry.Property(nameof(Setting.Value));

        switch (entry.State)
        {
            case EntityState.Added:
                yield return New(nameof(Setting), 0, setting.Name, null, setting.Value, AuditLogAction.Create,
                    userId, actor, correlationId, occurredAt);
                break;

            case EntityState.Deleted:
                yield return New(nameof(Setting), 0, setting.Name, value.OriginalValue as string, null,
                    AuditLogAction.Delete, userId, actor, correlationId, occurredAt);
                break;

            case EntityState.Modified:
                var oldValue = value.OriginalValue as string;
                if (string.Equals(oldValue, setting.Value, StringComparison.Ordinal)) break;

                yield return New(nameof(Setting), 0, setting.Name, oldValue, setting.Value, AuditLogAction.Update,
                    userId, actor, correlationId, occurredAt);
                break;
        }
    }

    private static AuditLog New(string type, int key, string field, string? oldValue, string? newValue,
        AuditLogAction action, int? userId, string actor, string correlationId, DateTime occurredAt) => new()
    {
        EntityType = type,
        EntityId = key,
        Field = Truncate(field, 128) ?? string.Empty,
        OldValue = oldValue,
        NewValue = newValue,
        Action = action,
        UserId = userId,
        Actor = Truncate(actor, 64) ?? AuditableContext.SystemActor,
        OccurredAt = occurredAt,
        CorrelationId = correlationId
    };

    /// <summary>
    /// The single integer key of the audited row, or 0 when it is not yet assigned (an insert whose
    /// identity the database allocates). 0 is honest: the correlation id and the create row's value
    /// dump identify it, and back-filling would mean saving twice.
    /// </summary>
    private static int KeyOf(EntityEntry entry)
    {
        var keyProperty = entry.Properties.FirstOrDefault(p => p.Metadata.IsPrimaryKey());
        if (keyProperty?.CurrentValue is int id) return id;
        return 0;
    }

    /// <summary>A compact <c>field=value</c> dump for a create or delete, capped so one wide row
    /// cannot exceed a TEXT column.</summary>
    private static string Describe(EntityEntry entry) => Describe(entry.Metadata.ClrType.Name, entry.Properties.Select(p =>
        (p.Metadata.Name, entry.State == EntityState.Deleted ? p.OriginalValue : p.CurrentValue)));

    /// <summary>The same dump for a row that is not tracked (<see cref="CascadeDeletionTrail"/>): its mapped properties.</summary>
    internal static string Describe(IEntityType type, object entity) => Describe(type.ClrType.Name, type.GetProperties()
        .Where(p => p.PropertyInfo is not null).Select(p => (p.Name, p.PropertyInfo!.GetValue(entity))));

    private static string Describe(string type, IEnumerable<(string Name, object? Value)> values)
    {
        var parts = values
            .Where(v => !IgnoredFields.Contains(v.Name))
            .Where(v => !DeletionAuditedTypes.TryGetValue(type, out var kept) || kept.Contains(v.Name))
            .Select(v => $"{v.Name}={Stringify(v.Value)}");

        return Truncate(string.Join("; ", parts), 60000)!;
    }

    private static string? Stringify(object? value) => value switch
    {
        null => null,
        DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("O", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        byte[] bytes => $"<{bytes.Length} bytes>",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => Truncate(value.ToString(), 60000)
    };

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}
