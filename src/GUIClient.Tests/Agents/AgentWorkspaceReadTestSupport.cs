using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.AiGovernance;
using Model.DataCatalogue;
using Model.DecisionCycle;
using Model.Monitoring;
using Model.RiskFlags;
using Model.TailRisk;
using Model.ThirdParties;
using Model.TreatmentEconomics;
using NSubstitute;
using static GUIClient.Tests.Agents.AgentReadFixtures;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M101 (T640, T641): one record of every Risk Governance section, id 1, on entity 1 and risk 1. Text the tools pass on
/// carries a vault reference, an injection or more than the clip limit; text they must drop (a person's or a pointed-at
/// record's name, a tax id, a vote, an archive review, an assessment) carries <see cref="NotForAgents"/>.
/// </summary>
internal sealed class AgentWorkspaceFixtures
{
    public const string NotForAgents = "not-for-agents-literal";

    public ITreatmentEconomicsService TreatmentEconomics { get; } = Substitute.For<ITreatmentEconomicsService>();
    public ITailRiskService TailRisk { get; } = Substitute.For<ITailRiskService>();
    public IMonitoringService Monitoring { get; } = Substitute.For<IMonitoringService>();
    public IDecisionCycleService DecisionCycle { get; } = Substitute.For<IDecisionCycleService>();
    public IThirdPartiesService ThirdParties { get; } = Substitute.For<IThirdPartiesService>();
    public IDataCatalogueService DataCatalogue { get; } = Substitute.For<IDataCatalogueService>();
    public IAiGovernanceService AiModels { get; } = Substitute.For<IAiGovernanceService>();

    public AgentWorkspaceServices Services() =>
        new(TreatmentEconomics, TailRisk, Monitoring, DecisionCycle, ThirdParties, DataCatalogue, AiModels);

    private static T First<T>() where T : struct, Enum => Enum.GetValues<T>().First();

    private static readonly DateTime At = new(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);

    public AgentWorkspaceFixtures()
    {
        // The two computed portfolios answer for what was sent, and one more item the tool must not pass on.
        TreatmentEconomics.SelectPortfolioAsync(Arg.Any<PortfolioSelectionRequest>()).Returns(c =>
        {
            var request = c.Arg<PortfolioSelectionRequest>();
            return Task.FromResult(new PortfolioSelectionDto
            {
                GeneratedAt = At, Budget = request.Budget ?? 0, StartDate = new DateOnly(2026, 11, 2),
                Items = (request.MitigationIds ?? new()).Append(999).Select(id => new PortfolioItemDto
                {
                    MitigationId = id, RiskId = id, RiskSubject = NotForAgents, Reasons = new() { "Fits " + Vault, Long },
                    GateC = new GateCResultDto()
                }).ToList()
            });
        });
        TailRisk.AggregatePortfolioAsync(Arg.Any<PortfolioTailRequest>()).Returns(c =>
        {
            var request = c.Arg<PortfolioTailRequest>();
            var ids = (request.RiskIds ?? new()).Append(999).ToList();
            return Task.FromResult(new PortfolioTailDto
            {
                GeneratedAt = At, Basis = request.Basis ?? PortfolioBasis.Residual, Seed = request.Seed ?? 0,
                Members = ids.Select(id => new PortfolioMemberDto { RiskId = id, Subject = NotForAgents }).ToList(),
                NotQuantified = ids.Select(id => new PortfolioExcludedRiskDto { RiskId = id, Subject = NotForAgents }).ToList(),
                Appetite = new TailAppetiteEvaluation { Explanation = "Within appetite " + Vault }
            });
        });
        TailRisk.GetCorrelationsAsync(Arg.Any<int?>()).Returns(_ => Task.FromResult(new List<RiskCorrelationDto>
        {
            new() { Id = 1, RiskAId = 1, RiskBId = 2, Coefficient = 0.4m, Rationale = "Same supplier " + Vault, CreatedAt = At }
        }));

        Monitoring.GetMetricsAsync().Returns(_ => Task.FromResult(new MethodologyMetricsDto
        {
            ComputedAt = At, Metrics = new() { new() { Code = "M1", Name = "Coverage " + Injection, Detail = Long } },
            Kris = new KriHealthDto { Active = 1, Breached = 1 }
        }));
        Monitoring.GetKrisAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<KriDto> { Kri(new KriDto()) }));
        Monitoring.GetKriAsync(1).Returns(_ =>
        {
            var kri = (KriDetailDto)Kri(new KriDetailDto());
            kri.Readings = new()
            {
                new() { Id = 1, KriId = 1, Value = 12, ObservedAt = At, Note = "Measured " + Vault, VoidReason = Injection },
                new() { Id = 2, KriId = 1, Value = 9, ObservedAt = At.AddDays(-30) }
            };
            kri.Risks = new() { new() { RiskId = 1, Subject = NotForAgents, Status = "New", LinkedAt = At, LinkedById = 4 } };
            return Task.FromResult(kri);
        });
        Monitoring.GetEventsAsync(Arg.Any<ReassessmentTriggerType?>(), Arg.Any<int?>()).Returns(_ =>
            Task.FromResult(new List<ReassessmentEventDto>
            {
                new()
                {
                    Id = 1, TriggerType = First<ReassessmentTriggerType>(), Title = "Supplier change " + Injection,
                    Description = Long, OccurredAt = At, KriId = 1, DeclaredById = 4, Triggers = new() { Trigger() }
                }
            }));
        Monitoring.GetTriggersAsync(Arg.Any<int?>(), Arg.Any<bool>())
            .Returns(_ => Task.FromResult(new List<ReassessmentTriggerDto> { Trigger() }));

        DecisionCycle.GetArchivesAsync(Arg.Any<bool>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<RiskArchiveDto> { Archive() }));
        DecisionCycle.GetRiskArchivesAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new List<RiskArchiveDto> { Archive() }));
        DecisionCycle.GetBacktestingReportAsync(Arg.Any<DateTime?>(), Arg.Any<DateTime?>(), Arg.Any<int?>()).Returns(_ =>
            Task.FromResult(new BacktestReportDto { From = At.AddYears(-1), To = At, Incidents = 1, Items = new() { Backtest() } }));
        DecisionCycle.GetIncidentBacktestAsync(1).Returns(_ => Task.FromResult(Backtest()));
        DecisionCycle.GetCommitteesAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<RiskCommitteeDto> { Committee() }));
        DecisionCycle.GetCommitteeAsync(1).Returns(_ => Task.FromResult(Committee()));
        DecisionCycle.GetCommitteeDecisionsAsync(Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>()).Returns(_ =>
            Task.FromResult(new List<RiskCommitteeDecisionDto>
            {
                new()
                {
                    Id = 1, CommitteeId = 1, CommitteeName = NotForAgents, RiskId = 1, RiskSubject = NotForAgents,
                    BusinessJustification = "Accepted because " + Vault, CompensatingControls = Long, OpenedAt = At,
                    OpenedById = 4, Approvals = 1, EligibleVoters = 2,
                    Votes = new() { new() { VoterId = 5, VoterName = NotForAgents, Comment = NotForAgents, CastAt = At } }
                }
            }));

        ThirdParties.GetThirdPartiesAsync(Arg.Any<ThirdPartyStatus?>(), Arg.Any<bool>()).Returns(_ =>
            Task.FromResult(new List<ThirdPartySummaryDto>
            {
                new() { Id = 1, Name = "Supplier A " + Injection, EntityId = 1, OwnerId = 4, FindingCount = 1 }
            }));
        ThirdParties.GetThirdPartyAsync(1).Returns(_ => Task.FromResult(ThirdParty()));
        ThirdParties.GetConcentrationAsync().Returns(_ => Task.FromResult(new ThirdPartyConcentrationReportDto
        {
            ComputedAt = At, CriticalProcessCount = 1,
            Suppliers = new()
            {
                Dimension = ConcentrationDimension.Supplier, ProviderCount = 1, MostConcentratedThirdPartyId = 1,
                Entries = new()
                {
                    new()
                    {
                        ThirdPartyId = 1, Name = "Supplier A", DependentCriticalProcessCount = 1,
                        CriticalProcesses = new() { new() { EntityId = 1, Name = NotForAgents } }
                    }
                }
            }
        }));

        DataCatalogue.GetRecordsAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<DataRecordSummaryDto>
        {
            new() { EntityId = 1, Name = "Payroll data " + Injection, Catalogued = true, PersonalData = PersonalDataCategory.Personal }
        }));
        DataCatalogue.GetRecordAsync(1).Returns(_ => Task.FromResult(new DataRecordDto
        {
            EntityId = 1, Name = "Payroll data", Catalogued = true, DataSubjects = "Employees " + Vault, Notes = Long,
            RetentionRequirement = new() { Id = 1, Code = "R-1", Title = NotForAgents },
            Purposes = new() { new() { Id = 1, Purpose = "Pay salaries " + Injection, LegalRequirement = new() { Id = 1, Title = NotForAgents } } },
            Processors = new() { new() { ThirdPartyId = 1, Name = NotForAgents } },
            Dpias = new() { new() { Id = 1, Title = NotForAgents } },
            TransferCountries = new() { "PT" },
            Findings = new() { new() { Code = First<DataCatalogueFindingCode>(), Message = "Retention unset " + Vault } }
        }));
        DataCatalogue.GetRequirementsAsync().Returns(_ => Task.FromResult(new List<LegalRequirementDto>
        {
            new()
            {
                Id = 1, Code = "R-1", Title = "Keep payroll records " + Injection, Description = Vault, ThirdPartyId = 1,
                ThirdPartyName = NotForAgents, CreatedAt = At
            }
        }));
        DataCatalogue.GetDpiasAsync(Arg.Any<DpiaStatus?>()).Returns(_ => Task.FromResult(new List<DpiaSummaryDto>
        {
            new() { Id = 1, Title = "Payroll DPIA " + Injection, DataRecordCount = 1 }
        }));
        DataCatalogue.GetDpiaAsync(1).Returns(_ => Task.FromResult(new DpiaDto
        {
            Id = 1, Title = "Payroll DPIA", Summary = Long, DocumentReference = Vault, ApprovedById = 4,
            ApprovedByName = NotForAgents, CreatedAt = At, Links = new() { new() { EntityId = 1, EntityName = NotForAgents } }
        }));

        AiModels.GetModelsAsync(Arg.Any<AiModelStatus?>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns(_ =>
            Task.FromResult(new List<AiModelSummaryDto>
            {
                new() { Id = 1, Name = "Fraud scorer " + Injection, Version = "1.0", EntityId = 1, OwnerId = 4, LinkedRiskCount = 1 }
            }));
        AiModels.GetModelAsync(1).Returns(_ => Task.FromResult(new AiModelDto
        {
            Id = 1, Name = "Fraud scorer", Purpose = "Scores " + Vault, Notes = Long, Version = "1.0", ThirdPartyId = 1,
            ThirdPartyName = NotForAgents, EntityId = 1, OwnerId = 4, OverrideCount = 2, CreatedAt = At,
            Data = new() { new() { Id = 1, EntityId = 1, Name = NotForAgents } },
            Risks = new() { new() { RiskId = 1, Subject = NotForAgents, Note = NotForAgents } },
            Evaluation = new() { Version = "1.0", Metrics = new() { new() { Metric = First<AiModelMetric>(), Required = true } } },
            Findings = new() { new() { Code = First<AiModelFindingCode>(), Message = "Not evaluated " + Injection } }
        }));
        AiModels.GetReadingsAsync(1, Arg.Any<AiModelMetric?>(), Arg.Any<bool>()).Returns(_ =>
            Task.FromResult(new List<AiModelReadingDto>
            {
                new() { Id = 1, ModelId = 1, Value = 0.9m, ModelVersion = "1.0", MeasuredAt = At, Method = Vault, VoidReason = Injection },
                new() { Id = 2, ModelId = 1, Value = 0.8m, ModelVersion = "1.0", MeasuredAt = At.AddDays(-7) }
            }));
        AiModels.GetOverridesAsync(Arg.Any<int>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<AiModelOverrideDto>
        {
            new() { Id = 1, ModelId = 1, Reason = NotForAgents, HumanDecision = NotForAgents, ModelOutput = NotForAgents }
        }));
    }

    private static KriDto Kri(KriDto kri)
    {
        kri.Id = 1;
        kri.Name = "Phishing click rate " + Injection;
        kri.Source = "Mail gateway " + Vault;
        kri.Unit = "%";
        kri.ToleranceThreshold = 10;
        kri.ToleranceRationale = Long;
        kri.MaxReadingAgeDays = 31;
        kri.OwnerId = 4;
        kri.EntityId = 1;
        kri.CreatedAt = At;
        kri.LinkedRisks = 1;
        kri.Status = new KriStatusDto { State = KriState.Breached, LatestValue = 12, EvaluatedAt = At, Explanation = Long };
        return kri;
    }

    private static ReassessmentTriggerDto Trigger() => new()
    {
        Id = 1, EventId = 1, TriggerType = First<ReassessmentTriggerType>(), EventTitle = NotForAgents, RiskId = 1,
        RiskSubject = NotForAgents, RaisedAt = At
    };

    private static RiskArchiveDto Archive() => new()
    {
        Id = 1, RiskId = 1, RiskSubject = NotForAgents, Justification = "Out of scope " + Vault, PreviousStatus = "New",
        ArchivedAt = At, ArchivedById = 4, NextReviewDueAt = At.AddMonths(6), ReopenReason = Injection,
        Conditions = new() { new() { TriggerType = First<ReassessmentTriggerType>(), Description = Long } },
        Reviews = new() { new() { Id = 1, Note = NotForAgents, ReviewedAt = At, ReviewedById = 5 } }
    };

    private static BacktestIncidentDto Backtest() => new()
    {
        IncidentId = 1, IncidentName = NotForAgents, Kind = First<IncidentKind>(), EntityId = 1, OccurredAt = At,
        Note = "Foreseen " + Vault, AssessedById = 4,
        Risks = new() { new() { RiskId = 1, Subject = NotForAgents, RegisteredAt = At.AddYears(-1), DismissalReasons = new() { "Accepted " + Injection } } }
    };

    private static RiskCommitteeDto Committee() => new()
    {
        Id = 1, Name = "Risk committee " + Injection, Mandate = Long, EntityId = 1, RequiredApprovals = 1, CreatedAt = At,
        Members = new() { new() { UserId = 4, Name = NotForAgents, AddedAt = At, AddedById = 5 } }
    };

    private static ThirdPartyDto ThirdParty() => new()
    {
        Id = 1, Name = "Supplier A " + Injection, LegalName = "Supplier A Ltd", TaxId = NotForAgents, EntityId = 1,
        OwnerId = 4, OwnerName = NotForAgents, ExitPlan = Long, ContractReference = Vault, CreatedAt = At,
        Links = new() { new() { EntityId = 1, EntityName = NotForAgents, Kind = First<ThirdPartyLinkKind>(), Description = Injection, CreatedAt = At } },
        Subprocessors = new()
        {
            new() { Id = 1, Name = "Hosting provider", Service = "Hosting" },
            new() { Id = 2, Name = NotForAgents, SubprocessorThirdPartyId = 1 }
        },
        DataLocations = new() { new() { Id = 1, Country = "BR" } },
        Hecvat = new HecvatResultDto { State = HecvatState.NotAssessed, Explanation = "Not assessed " + Vault },
        Assessments = new() { new() { Id = 1, Notes = NotForAgents, EvidenceReference = NotForAgents } },
        Sboms = new() { new() { Id = 1, DocumentSha256 = NotForAgents } },
        Findings = new() { new() { Code = First<ThirdPartyFindingCode>(), Message = "No exit plan test " + Vault } }
    };

    /// <summary>The flag reads the Top risks and Flagged risks sections make, over risk 1 on entity 1.</summary>
    public static void AddRiskFlagReads(IRiskFlagsService flags)
    {
        flags.GetCatalogueAsync().Returns(_ => Task.FromResult(RiskFlagCatalogue.Flags.ToList()));
        flags.GetTopRisksAsync(Arg.Any<int>()).Returns(c => Task.FromResult(new TopRisksDto
        {
            GeneratedAt = At, Limit = c.Arg<int>(), OpenRisks = 1,
            Items = new()
            {
                new()
                {
                    Rank = 1, RiskId = 1, ReferenceId = "R-1", Subject = "Ransomware " + Injection, Status = "New", EntityId = 1,
                    OwnerId = 4, OwnerName = NotForAgents, GateA = true, Flags = new() { RiskFlagCode.KnownExploitation },
                    GateAConditions = new() { RiskFlagCode.KnownExploitation }
                }
            }
        }));
        flags.GetFlaggedAsync(Arg.Any<RiskFlagCode?>(), Arg.Any<bool?>()).Returns(_ => Task.FromResult(new List<FlaggedRiskDto>
        {
            new()
            {
                RiskId = 1, ReferenceId = "R-1", Subject = "Ransomware " + Injection, Status = "New", EntityId = 1,
                Flags = new() { RiskFlagCode.KnownExploitation }, GateA = true
            }
        }));
    }
}

/// <summary>M101: every Risk Governance list as long as it gets and every string over its clip limit.</summary>
internal static class AgentWorkspaceWorstCase
{
    private static string Text => AgentReadWorstCase.Text;
    private static List<T> Many<T>(Func<int, T> make) => Enumerable.Range(1, AgentReadWorstCase.Items).Select(make).ToList();
    private static T Fill<T>(T item) where T : class => AgentReadWorstCase.Fill(item);
    private static List<string> Texts() => Many(_ => Text);

    public static void AddRiskFlagReads(IRiskFlagsService flags)
    {
        flags.GetCatalogueAsync().Returns(_ => Task.FromResult(RiskFlagCatalogue.Flags.ToList()));
        flags.GetTopRisksAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new TopRisksDto
        {
            Items = Many(i => Fill(new TopRiskDto
            {
                RiskId = i, Flags = Enum.GetValues<RiskFlagCode>().ToList(), GateAConditions = Enum.GetValues<RiskFlagCode>().ToList(),
                Trend = new RiskTrendDto(), NextDecision = new NextDecisionDto()
            }))
        }));
        flags.GetFlaggedAsync(Arg.Any<RiskFlagCode?>(), Arg.Any<bool?>()).Returns(_ => Task.FromResult(Many(i =>
            Fill(new FlaggedRiskDto { RiskId = i, Flags = Enum.GetValues<RiskFlagCode>().ToList() }))));
    }

    public static AgentWorkspaceServices Services()
    {
        var economics = Substitute.For<ITreatmentEconomicsService>();
        economics.SelectPortfolioAsync(Arg.Any<PortfolioSelectionRequest>()).Returns(c => Task.FromResult(new PortfolioSelectionDto
        {
            Items = (c.Arg<PortfolioSelectionRequest>().MitigationIds ?? new()).Select(id => Fill(new PortfolioItemDto
            {
                MitigationId = id, RiskId = id, Reasons = Texts(), PrerequisiteMitigationIds = Many(p => p),
                GateC = new GateCResultDto()
            })).ToList()
        }));
        var tail = Substitute.For<ITailRiskService>();
        tail.AggregatePortfolioAsync(Arg.Any<PortfolioTailRequest>()).Returns(c =>
        {
            var ids = c.Arg<PortfolioTailRequest>().RiskIds ?? new();
            return Task.FromResult(new PortfolioTailDto
            {
                Members = ids.Select(id => Fill(new PortfolioMemberDto { RiskId = id })).ToList(),
                NotQuantified = ids.Select(id => Fill(new PortfolioExcludedRiskDto { RiskId = id })).ToList(),
                Appetite = Fill(new TailAppetiteEvaluation())
            });
        });
        tail.GetCorrelationsAsync(Arg.Any<int?>()).Returns(_ => Task.FromResult(Many(i => Fill(new RiskCorrelationDto
            { Id = i, RiskAId = i, RiskBId = i + 1 }))));

        var monitoring = Substitute.For<IMonitoringService>();
        monitoring.GetMetricsAsync().Returns(_ => Task.FromResult(new MethodologyMetricsDto
        {
            Metrics = Many(_ => Fill(new MethodologyMetricDto()))
        }));
        monitoring.GetKrisAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(Many(i => Fill(new KriDto
            { Id = i, Status = Fill(new KriStatusDto()) }))));
        monitoring.GetKriAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Fill(new KriDetailDto
        {
            Id = c.Arg<int>(), Status = Fill(new KriStatusDto()),
            Readings = Many(i => Fill(new KriReadingDto { Id = i })), Risks = Many(i => Fill(new KriLinkedRiskDto { RiskId = i }))
        })));
        monitoring.GetEventsAsync(Arg.Any<ReassessmentTriggerType?>(), Arg.Any<int?>()).Returns(_ => Task.FromResult(Many(i =>
            Fill(new ReassessmentEventDto { Id = i, KriId = i, Triggers = Many(t => Fill(new ReassessmentTriggerDto { Id = t, RiskId = t })) }))));
        monitoring.GetTriggersAsync(Arg.Any<int?>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(Many(i =>
            Fill(new ReassessmentTriggerDto { Id = i, RiskId = i }))));

        var cycle = Substitute.For<IDecisionCycleService>();
        RiskArchiveDto Archive(int i) => Fill(new RiskArchiveDto
        {
            Id = i, RiskId = i, Conditions = Many(_ => Fill(new RiskArchiveConditionDto())),
            Reviews = Many(r => Fill(new RiskArchiveReviewDto { Id = r }))
        });
        cycle.GetArchivesAsync(Arg.Any<bool>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(Many(Archive)));
        cycle.GetRiskArchivesAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(Many(Archive)));
        BacktestIncidentDto Backtest(int i) => Fill(new BacktestIncidentDto
        {
            IncidentId = i, EntityId = i, Risks = Many(r => Fill(new BacktestRiskDto { RiskId = r, DismissalReasons = Texts() }))
        });
        cycle.GetBacktestingReportAsync(Arg.Any<DateTime?>(), Arg.Any<DateTime?>(), Arg.Any<int?>())
            .Returns(_ => Task.FromResult(new BacktestReportDto { Items = Many(Backtest) }));
        cycle.GetIncidentBacktestAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Backtest(c.Arg<int>())));
        RiskCommitteeDto Committee(int i) => Fill(new RiskCommitteeDto
        {
            Id = i, Members = Many(m => Fill(new RiskCommitteeMemberDto { UserId = m }))
        });
        cycle.GetCommitteesAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(Many(Committee)));
        cycle.GetCommitteeAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Committee(c.Arg<int>())));
        cycle.GetCommitteeDecisionsAsync(Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>()).Returns(c => Task.FromResult(Many(i =>
            Fill(new RiskCommitteeDecisionDto
            {
                Id = i, CommitteeId = c.ArgAt<int?>(0) ?? 1, RiskId = i, Votes = Many(_ => Fill(new RiskCommitteeVoteDto()))
            }))));

        var parties = Substitute.For<IThirdPartiesService>();
        parties.GetThirdPartiesAsync(Arg.Any<ThirdPartyStatus?>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(Many(i =>
            Fill(new ThirdPartySummaryDto { Id = i, EntityId = i }))));
        parties.GetThirdPartyAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Fill(new ThirdPartyDto
        {
            Id = c.Arg<int>(), Links = Many(i => Fill(new ThirdPartyLinkDto { EntityId = i })),
            Subprocessors = Many(i => Fill(new ThirdPartySubprocessorDto { Id = i })),
            DataLocations = Many(i => Fill(new ThirdPartyDataLocationDto { Id = i })), Hecvat = Fill(new HecvatResultDto()),
            Assessments = Many(i => Fill(new ThirdPartyAssessmentDto { Id = i })), Sboms = Many(i => Fill(new ThirdPartySbomDto { Id = i })),
            Findings = Many(_ => Fill(new ThirdPartyFindingDto()))
        })));
        ConcentrationDimensionDto Dimension() => new()
        {
            Entries = Many(i => Fill(new ConcentrationEntryDto
            {
                ThirdPartyId = i, CriticalProcesses = Many(p => Fill(new CriticalProcessRefDto { EntityId = p }))
            }))
        };
        parties.GetConcentrationAsync().Returns(_ => Task.FromResult(new ThirdPartyConcentrationReportDto
        {
            Suppliers = Dimension(), Cloud = Dimension(), Identity = Dimension()
        }));

        var catalogue = Substitute.For<IDataCatalogueService>();
        catalogue.GetRecordsAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(Many(i => Fill(new DataRecordSummaryDto
            { EntityId = i, FindingCodes = Enum.GetValues<DataCatalogueFindingCode>().ToList() }))));
        catalogue.GetRecordAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Fill(new DataRecordDto
        {
            EntityId = c.Arg<int>(), RetentionRequirement = Fill(new LegalRequirementRefDto { Id = 1 }),
            Purposes = Many(i => Fill(new DataCataloguePurposeDto { Id = i, LegalRequirement = Fill(new LegalRequirementRefDto { Id = i }) })),
            Locations = Many(i => Fill(new DataCatalogueLocationDto { Id = i })),
            Processors = Many(i => Fill(new DataRecordProcessorDto { ThirdPartyId = i })), TransferCountries = Texts(),
            Dpias = Many(i => Fill(new DataRecordDpiaDto { Id = i })), Findings = Many(_ => Fill(new DataCatalogueFindingDto()))
        })));
        catalogue.GetRequirementsAsync().Returns(_ => Task.FromResult(Many(i => Fill(new LegalRequirementDto { Id = i, ThirdPartyId = i }))));
        catalogue.GetDpiasAsync(Arg.Any<DpiaStatus?>()).Returns(_ => Task.FromResult(Many(i => Fill(new DpiaSummaryDto { Id = i }))));
        catalogue.GetDpiaAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Fill(new DpiaDto
        {
            Id = c.Arg<int>(), Links = Many(i => Fill(new DpiaLinkDto { EntityId = i }))
        })));

        var models = Substitute.For<IAiGovernanceService>();
        models.GetModelsAsync(Arg.Any<AiModelStatus?>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(Many(i =>
            Fill(new AiModelSummaryDto { Id = i, FindingCodes = Enum.GetValues<AiModelFindingCode>().ToList() }))));
        models.GetModelAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Fill(new AiModelDto
        {
            Id = c.Arg<int>(), Data = Many(i => Fill(new AiModelDataLinkDto { Id = i, EntityId = i })),
            Evaluation = Fill(new AiModelEvaluationDto
            {
                RequiredMetrics = Enum.GetValues<AiModelMetric>().ToList(), Metrics = Many(_ => Fill(new AiModelMetricStateDto()))
            }),
            Risks = Many(i => Fill(new AiModelRiskDto { RiskId = i })), Findings = Many(_ => Fill(new AiModelFindingDto()))
        })));
        models.GetReadingsAsync(Arg.Any<int>(), Arg.Any<AiModelMetric?>(), Arg.Any<bool>()).Returns(c => Task.FromResult(Many(i =>
            Fill(new AiModelReadingDto { Id = i, ModelId = c.ArgAt<int>(0) }))));

        return new AgentWorkspaceServices(economics, tail, monitoring, cycle, parties, catalogue, models);
    }
}
