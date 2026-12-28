using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using Model.AiGovernance;
using Model.DataCatalogue;
using Model.ThirdParties;

namespace GUIClient.Agents.ReadTools;

// M101 (T641, S80): the three registers — third parties, the data catalogue (records, legal requirements, impact reports)
// and AI models — each under its own read policy. An item is classified by its entity; a record it only points at (a
// processor, a third party, a requirement, a risk) is given by id and, when it carries an entity, dropped with it (T362).
public static partial class AgentWorkspaceReadTools
{
    private static IEnumerable<IAgentTool> ComplianceRegisters(AgentReadServices s, AgentWorkspaceServices w)
    {
        yield return ThirdParties(w);
        yield return ThirdParty(w);
        yield return DataRecords(w);
        yield return DataRecord(w);
        yield return LegalRequirements(w);
        yield return Dpias(w);
        yield return Dpia(w);
        yield return AiModels(w);
        yield return AiModel(s, w);
    }

    // ---- list_third_parties, get_third_party ---------------------------------------------------------------------------------

    // GET /ThirdParties (ReadPolicy = RequireThirdPartyRead).
    private static IAgentTool ThirdParties(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPage<AgentThirdPartySummary>>("list_third_parties",
            "The Third parties section: each supplier's name, status, entity id, owner id, whether it is a cloud or identity " +
            "provider, contract end, assurance state, how many critical processes depend on it and how many findings it " +
            "has. Optionally of one status; terminated ones only with include_terminated.",
            ThirdPartyRead,
            AgentSchema.Object(With(new[]
            {
                AgentSchema.Choice<ThirdPartyStatus>("status", "Only third parties in this status."),
                AgentSchema.Flag("include_terminated", "Include terminated third parties (default false).")
            }, AgentSchema.Paging())),
            async (call, args, ct) =>
            {
                var status = args.OptionalChoice<ThirdPartyStatus>("status");
                var includeTerminated = args.Flag("include_terminated", false);
                var (page, pageSize) = args.Paging();
                var all = await w.ThirdParties.GetThirdPartiesAsync(status, includeTerminated)
                          ?? throw AgentToolErrors.NoAnswerError();
                var visible = await call.Classification.KeepAsync(all, t => AgentItemLinks.ForEntity(t.EntityId), ct);
                return AgentPage<AgentThirdPartySummary>.Of(visible, page, pageSize, t => new AgentThirdPartySummary(t.Id,
                    AgentReadMap.Title(t.Name), t.Status, t.EntityId, t.OwnerId, t.IsCloudProvider, t.IsIdentityProvider,
                    t.ContractEnd, t.HecvatState, t.DependentCriticalProcessCount, t.FindingCount));
            });

    // GET /ThirdParties/{id} and, while a policy is active, GET /ThirdParties to classify a registered subprocessor
    // (RequireThirdPartyRead on both). The tax id is not returned; assessments and bills of materials are counted (S80 O5).
    private static IAgentTool ThirdParty(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentThirdParty>("get_third_party",
            "One third party: its identification (no tax id), contract terms (dates, SLA, RTO and RPO, vulnerability fix " +
            "days, right to audit), exit plan and data portability, the entities it is linked to by id and how, its " +
            "subprocessors (a registered one by third party id), where it keeps data, its assurance result, how many " +
            "assessments and bills of materials it has, the register's findings about it, and its version. For a user who may " +
            "delete third parties, also total_dependants (its links, assessments, bills of materials, subprocessors and data " +
            "locations), which delete_third_party takes as expected_dependant_count.",
            ThirdPartyRead,
            AgentSchema.Object(AgentSchema.Id("third_party_id", "The third party id.")),
            async (call, args, ct) =>
            {
                var id = args.Id("third_party_id");
                var t = await w.ThirdParties.GetThirdPartyAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(t.EntityId), cancellationToken: ct);
                var links = await call.Classification.KeepAsync(t.Links ?? new(), l => AgentItemLinks.ForEntity(l.EntityId), ct);
                var parties = await ThirdPartyLinksAsync(w, call);
                var subprocessors = await call.Classification.KeepAsync(t.Subprocessors ?? new(),
                    p => p.SubprocessorThirdPartyId is { } registered ? parties(registered) : AgentItemLinks.Nothing, ct);
                var hecvat = t.Hecvat ?? new HecvatResultDto { State = HecvatState.NotAssessed };
                return new AgentThirdParty(t.Id, AgentReadMap.Title(t.Name), AgentReadMap.Title(t.LegalName),
                    AgentReadMap.Title(t.Country), AgentReadMap.Text(t.Description), AgentReadMap.Title(t.Website), t.EntityId,
                    t.OwnerId, t.Status, t.IsCloudProvider, t.IsIdentityProvider, t.ProcessesPersonalData,
                    t.SubprocessorsDeclaredAt, AgentReadMap.Title(t.ContractReference), t.ContractStart, t.ContractEnd,
                    t.SlaAvailabilityPercent, t.ContractedRtoMinutes, t.ContractedRpoMinutes, t.VulnerabilityFixDays,
                    t.RightToAudit, AgentReadMap.Title(t.AuditClauseReference), AgentReadMap.Text(t.ExitPlan),
                    t.ExitPlanReviewedAt, t.ExitPlanTestedAt, AgentReadMap.Text(t.DataPortability), t.TerminatedAt,
                    t.CreatedAt, t.UpdatedAt,
                    AgentCappedList<AgentThirdPartyLink>.Of(links, l => new AgentThirdPartyLink(l.EntityId, l.Kind,
                        AgentReadMap.Title(l.Description), l.CreatedAt), RowsWithText),
                    AgentCappedList<AgentThirdPartySubprocessor>.Of(subprocessors, p => new AgentThirdPartySubprocessor(p.Id,
                        p.SubprocessorThirdPartyId is null ? AgentReadMap.Title(p.Name) : null, p.SubprocessorThirdPartyId,
                        AgentReadMap.Title(p.Service), AgentReadMap.Title(p.Country), p.ProcessesPersonalData), RowsWithText),
                    AgentCappedList<AgentThirdPartyDataLocation>.Of(t.DataLocations, l => new AgentThirdPartyDataLocation(l.Id,
                        AgentReadMap.Title(l.Country), AgentReadMap.Title(l.Region), l.Purpose), RowsWithText),
                    new AgentThirdPartyAssurance(hecvat.State, hecvat.ExpectedCount, hecvat.AnsweredCount,
                        hecvat.NotApplicableCount, hecvat.UnansweredCount, hecvat.Score, AgentReadMap.Text(hecvat.Explanation)),
                    (t.Assessments ?? new()).Count, (t.Sboms ?? new()).Count,
                    Findings((t.Findings ?? new()).Select(f => (f.Code, (string?)f.Message))),
                    AgentVersions.ThirdParty(t),
                    EditTools.AgentWritePermissions.ThirdPartyWrite.IsHeldBy(call.User)
                        ? links.Count + subprocessors.Count + (t.DataLocations ?? new()).Count + (t.Assessments ?? new()).Count +
                          (t.Sboms ?? new()).Count
                        : null);
            });

    // ---- list_data_records, get_data_record ----------------------------------------------------------------

    // GET /DataCatalogue/Records (ReadPolicy = RequireDataCatalogueRead).
    private static IAgentTool DataRecords(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPage<AgentDataRecordSummary>>("list_data_records",
            "The Data catalogue section: each data-holding entity (by entity id) with its name, whether it is catalogued, " +
            "the personal-data category, whether it involves minors, large volume or strategic research, how many purposes " +
            "and approved impact reports it has, and the register's finding codes. Optionally only those with findings.",
            DataCatalogueRead,
            AgentSchema.Object(With(new[]
            {
                AgentSchema.Flag("with_findings_only", "Only records the register has a finding about (default false).")
            }, AgentSchema.Paging())),
            async (call, args, ct) =>
            {
                var withFindingsOnly = args.Flag("with_findings_only", false);
                var (page, pageSize) = args.Paging();
                var all = await w.DataCatalogue.GetRecordsAsync(withFindingsOnly) ?? throw AgentToolErrors.NoAnswerError();
                var visible = await call.Classification.KeepAsync(all, r => AgentItemLinks.ForEntity(r.EntityId), ct);
                return AgentPage<AgentDataRecordSummary>.Of(visible, page, pageSize, r => new AgentDataRecordSummary(r.EntityId,
                    AgentReadMap.Title(r.Name), r.Catalogued, r.PersonalData, r.InvolvesMinors, r.LargeVolume,
                    r.StrategicResearch, r.PurposeCount, r.ApprovedDpiaCount, (r.FindingCodes ?? new()).Distinct().ToList()));
            });

    // GET /DataCatalogue/Records/{entityId} (ReadPolicy = RequireDataCatalogueRead); the entity is checked before the read.
    private static IAgentTool DataRecord(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentDataRecord>("get_data_record",
            "One data-catalogue record, by its entity id: the personal-data category and its qualifiers, data subjects and " +
            "categories, retention (period, trigger, basis, requirement id, review dates), international transfer and its " +
            "mechanism, notes, the purposes and their legal basis, where the data is kept, the processors (third party ids; " +
            "how many are hidden), transfer countries, the impact reports covering it (by id), findings, and its version.",
            DataCatalogueRead,
            AgentSchema.Object(AgentSchema.Id("entity_id", "The id of the entity whose record to read.")),
            async (call, args, ct) =>
            {
                var entityId = args.Id("entity_id");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), cancellationToken: ct);
                var r = await w.DataCatalogue.GetRecordAsync(entityId) ?? throw AgentToolErrors.NoAnswerError();
                return new AgentDataRecord(r.EntityId, AgentReadMap.Title(r.Name), r.Catalogued, r.PersonalData,
                    r.InvolvesMinors, r.LargeVolume, r.StrategicResearch, AgentReadMap.Text(r.DataSubjects),
                    AgentReadMap.Text(r.DataCategories), r.RetentionPeriodMonths, AgentReadMap.Title(r.RetentionTrigger),
                    AgentReadMap.Text(r.RetentionBasis), r.RetentionRequirement?.Id, r.RetentionReviewDueAt,
                    r.RetentionReviewedAt, r.InternationalTransfer, r.TransferMechanism, AgentReadMap.Text(r.Notes),
                    AgentCappedList<AgentDataPurpose>.Of(r.Purposes, p => new AgentDataPurpose(p.Id, AgentReadMap.Title(p.Purpose),
                        p.LegalBasis, AgentReadMap.Title(p.LegalBasisArticle), p.LegalRequirement?.Id,
                        AgentReadMap.Title(p.BasisReference)), RowsWithText),
                    AgentCappedList<AgentDataLocation>.Of(r.Locations, l => new AgentDataLocation(l.Id,
                        AgentReadMap.Title(l.Country), AgentReadMap.Title(l.Region), l.Purpose), RowsWithText),
                    AgentCappedList<AgentDataProcessor>.Of(r.Processors,
                        p => new AgentDataProcessor(p.ThirdPartyId, p.Status, p.ThroughGroup)),
                    r.HiddenProcessorCount,
                    AgentCappedList<string>.Of(r.TransferCountries, c => AgentReadMap.Title(c) ?? ""),
                    AgentCappedList<AgentDataRecordDpia>.Of(r.Dpias, d => new AgentDataRecordDpia(d.Id, d.Status,
                        d.ResidualRisk, d.ApprovedAt, d.NextReviewDueAt)),
                    Findings((r.Findings ?? new()).Select(f => (f.Code, (string?)f.Message))),
                    r.CreatedAt, r.UpdatedAt, AgentVersions.DataCatalogueRecord(r));
            });

    // ---- list_legal_requirements ---------------------------------------------------------------------------------------------

    // GET /DataCatalogue/Requirements (ReadPolicy = RequireDataCatalogueRead). A requirement belongs to no entity, so it is
    // not classified; the third party it names is given by id, and the server hides one the user may not see.
    private static IAgentTool LegalRequirements(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPage<AgentLegalRequirement>>("list_legal_requirements",
            "The Legal requirements section: each requirement's code, title, kind, description and reference, the third " +
            "party it binds (by id, or hidden), how many risks, purposes and retention rules cite it, and its version. For a user " +
            "who may delete requirements, also total_dependants (those three counts together), which delete_legal_requirement " +
            "takes as expected_dependant_count.",
            DataCatalogueRead,
            AgentSchema.Object(AgentSchema.Paging()),
            async (call, args, _) =>
            {
                var (page, pageSize) = args.Paging();
                var mayDelete = EditTools.AgentWritePermissions.DataCatalogueWrite.IsHeldBy(call.User);
                var all = await w.DataCatalogue.GetRequirementsAsync() ?? throw AgentToolErrors.NoAnswerError();
                return AgentPage<AgentLegalRequirement>.Of(all.OrderBy(r => r.Id), page, pageSize, r =>
                    new AgentLegalRequirement(r.Id, AgentReadMap.Title(r.Code), AgentReadMap.Title(r.Title), r.Kind,
                        AgentReadMap.Text(r.Description), AgentReadMap.Title(r.Reference),
                        r.ThirdPartyHidden ? null : r.ThirdPartyId, r.ThirdPartyHidden, r.RiskLinkCount, r.PurposeCount,
                        r.RetentionCount, r.CreatedAt, r.UpdatedAt, AgentVersions.LegalRequirement(r),
                        mayDelete ? r.RiskLinkCount + r.PurposeCount + r.RetentionCount : null));
            });

    // ---- list_dpias, get_dpia ------------------------------------------------------------------------------------------------

    // GET /DataCatalogue/Dpias (ReadPolicy = RequireDataCatalogueRead). An impact report belongs to no entity of its own.
    private static IAgentTool Dpias(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPage<AgentDpiaSummary>>("list_dpias",
            "The Impact reports (DPIA) section: each report's title, status, residual risk, when approved, next review due " +
            "and whether overdue, and how many data records and processes it covers. Optionally of one status.",
            DataCatalogueRead,
            AgentSchema.Object(With(new[] { AgentSchema.Choice<DpiaStatus>("status", "Only reports in this status.") },
                AgentSchema.Paging())),
            async (_, args, _) =>
            {
                var status = args.OptionalChoice<DpiaStatus>("status");
                var (page, pageSize) = args.Paging();
                var all = await w.DataCatalogue.GetDpiasAsync(status) ?? throw AgentToolErrors.NoAnswerError();
                return AgentPage<AgentDpiaSummary>.Of(all.OrderBy(d => d.Id), page, pageSize, d => new AgentDpiaSummary(d.Id,
                    AgentReadMap.Title(d.Title), d.Status, d.ResidualRisk, d.ApprovedAt, d.NextReviewDueAt, d.ReviewOverdue,
                    d.DataRecordCount, d.ProcessCount));
            });

    // GET /DataCatalogue/Dpias/{id} (ReadPolicy = RequireDataCatalogueRead): a covered entity that is withheld is dropped
    // and counted, as a response plan's linked items are; the approver is given by id.
    private static IAgentTool Dpia(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentDpia>("get_dpia",
            "One impact report (DPIA): title, status, summary, document reference, residual risk, when performed, next " +
            "review due and whether overdue, when and by whom (user id) approved, when, by whom and why retired, the data " +
            "records and processes it covers (by entity id), and its version. For a user who may retire impact reports, also " +
            "total_dependants (how many records and processes it covers), which retire_dpia takes as expected_dependant_count.",
            DataCatalogueRead,
            AgentSchema.Object(AgentSchema.Id("dpia_id", "The impact report id.")),
            async (call, args, ct) =>
            {
                var id = args.Id("dpia_id");
                var d = await w.DataCatalogue.GetDpiaAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                var links = await call.Classification.KeepAsync(d.Links ?? new(), l => AgentItemLinks.ForEntity(l.EntityId), ct);
                return new AgentDpia(d.Id, AgentReadMap.Title(d.Title), d.Status, AgentReadMap.Text(d.Summary),
                    AgentReadMap.Title(d.DocumentReference), d.ResidualRisk, d.PerformedAt, d.NextReviewDueAt, d.ReviewOverdue,
                    d.ApprovedAt, d.ApprovedById, d.RetiredAt, d.RetiredById, AgentReadMap.Text(d.RetireReason),
                    AgentCappedList<AgentDpiaLink>.Of(links, l => new AgentDpiaLink(l.EntityId, l.Kind)),
                    d.CreatedAt, d.UpdatedAt, AgentVersions.Dpia(d),
                    EditTools.AgentWritePermissions.DataCatalogueWrite.IsHeldBy(call.User) ? links.Count : null);
            });

    // ---- list_ai_models, get_ai_model ----------------------------------------------------------------------------------------

    // GET /AiModels (ReadPolicy = RequireAiGovernanceRead).
    private static IAgentTool AiModels(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPage<AgentAiModelSummary>>("list_ai_models",
            "The AI models section: each model's name, kind, source, model version, status, risk tier, entity id, owner id, " +
            "evaluation state, how many risks it is linked to and the register's finding codes. Optionally of one status " +
            "or only those with findings; retired ones only with include_retired.",
            AiModelRead,
            AgentSchema.Object(With(new[]
            {
                AgentSchema.Choice<AiModelStatus>("status", "Only models in this status."),
                AgentSchema.Flag("include_retired", "Include retired models (default false)."),
                AgentSchema.Flag("with_findings_only", "Only models the register has a finding about (default false).")
            }, AgentSchema.Paging())),
            async (call, args, ct) =>
            {
                var status = args.OptionalChoice<AiModelStatus>("status");
                var includeRetired = args.Flag("include_retired", false);
                var withFindingsOnly = args.Flag("with_findings_only", false);
                var (page, pageSize) = args.Paging();
                var all = await w.AiModels.GetModelsAsync(status, includeRetired, withFindingsOnly)
                          ?? throw AgentToolErrors.NoAnswerError();
                var visible = await call.Classification.KeepAsync(all, m => AgentItemLinks.ForEntity(m.EntityId), ct);
                return AgentPage<AgentAiModelSummary>.Of(visible, page, pageSize, m => new AgentAiModelSummary(m.Id,
                    AgentReadMap.Title(m.Name), m.Kind, m.Source, AgentReadMap.Title(m.Version), m.Status, m.RiskTier,
                    m.EntityId, m.OwnerId, m.EvaluationState, m.LinkedRiskCount, (m.FindingCodes ?? new()).Distinct().ToList()));
            });

    // GET /AiModels/{id} and /AiModels/{id}/Readings (ReadPolicy = RequireAiGovernanceRead). Its linked risks are classified
    // through GET /Risks while a policy is active, all withheld if that is refused; overrides are counted (S80 O5).
    private static IAgentTool AiModel(AgentReadServices s, AgentWorkspaceServices w) =>
        new AgentReadTool<AgentAiModel>("get_ai_model",
            "One AI model: name, purpose, kind, source and third party id, model version and since when, status, risk " +
            "tier, human oversight, owner and entity ids, maximum evaluation age, notes, retirement, the data it uses (by " +
            "entity id, with usage and personal-data category), its evaluation and each metric's state, the risks it is " +
            "linked to by id, how many overrides it has, findings, its version, and a page of its readings, newest first " +
            "(voided ones included). For a user who may retire AI models, also total_dependants (how many risks it is linked to, " +
            "those this user may not see included), which retire_ai_model takes as expected_dependant_count.",
            AiModelRead,
            AgentSchema.Object(AgentSchema.Id("model_id", "The AI model id."),
                AgentReadToolCatalog.NestedPage("reading_page", "readings"), AgentReadToolCatalog.ItemsPerPage),
            async (call, args, ct) =>
            {
                var id = args.Id("model_id");
                var readingPage = AgentReadToolCatalog.NestedPageOf(args, "reading_page");
                var perPage = AgentReadToolCatalog.ItemsPerPageOf(args);
                var m = await w.AiModels.GetModelAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(m.EntityId), cancellationToken: ct);
                var data = await call.Classification.KeepAsync(m.Data ?? new(), d => AgentItemLinks.ForEntity(d.EntityId), ct);
                var riskLinks = await RiskLinksOrNoneAsync(s, call);
                var risks = await call.Classification.KeepAsync(m.Risks ?? new(), r => riskLinks(r.RiskId), ct);
                var readings = await w.AiModels.GetReadingsAsync(id, null, includeVoided: true)
                               ?? throw AgentToolErrors.NoAnswerError();
                var evaluation = m.Evaluation ?? new AiModelEvaluationDto();
                return new AgentAiModel(m.Id, AgentReadMap.Title(m.Name), AgentReadMap.Text(m.Purpose), m.Kind, m.Source,
                    m.ThirdPartyHidden ? null : m.ThirdPartyId, m.ThirdPartyHidden, AgentReadMap.Title(m.Version),
                    m.VersionSince, m.Status, m.RiskTier, m.HumanOversight, m.OwnerId, m.EntityId, m.MaxEvaluationAgeDays,
                    m.DataDeclaredAt, AgentReadMap.Text(m.Notes), m.RetiredAt, m.RetiredById, AgentReadMap.Text(m.RetireReason),
                    AgentCappedList<AgentAiModelData>.Of(data, d => new AgentAiModelData(d.Id, d.EntityId, d.Usage,
                        d.Catalogued, d.PersonalData)),
                    new AgentAiModelEvaluation(evaluation.State, AgentReadMap.Title(evaluation.Version), evaluation.VersionSince,
                        (evaluation.RequiredMetrics ?? new()).Distinct().ToList(),
                        (evaluation.Metrics ?? new()).Take(RowsWithText).Select(s => new AgentAiModelMetricState(s.Metric,
                            s.Required, s.State, s.Value, s.ReadingId, s.MeasuredAt, s.AgeDays,
                            AgentReadMap.Title(s.LastEvaluatedVersion))).ToList()),
                    AgentCappedList<int>.Of(risks, r => r.RiskId), m.HiddenRiskCount, m.OverrideCount,
                    Findings((m.Findings ?? new()).Select(f => (f.Code, (string?)f.Message))),
                    AgentPage<AgentAiModelReading>.Of(
                        readings.Where(r => r.ModelId == id).OrderByDescending(r => r.MeasuredAt).ThenByDescending(r => r.Id),
                        readingPage, perPage, r => new AgentAiModelReading(r.Id, r.Metric, r.Value,
                            AgentReadMap.Title(r.ModelVersion), r.MeasuredAt, r.PeriodStart, r.PeriodEnd, r.SampleSize,
                            r.OverrideCount, AgentReadMap.Title(r.Method), AgentReadMap.Title(r.EvidenceReference),
                            r.RecordedById, r.CreatedAt, r.VoidedAt, r.VoidedById, AgentReadMap.Text(r.VoidReason))),
                    m.CreatedAt, m.UpdatedAt, AgentVersions.AiModel(m),
                    EditTools.AgentWritePermissions.AiModelWrite.IsHeldBy(call.User) ? risks.Count + m.HiddenRiskCount : null);
            });
}
