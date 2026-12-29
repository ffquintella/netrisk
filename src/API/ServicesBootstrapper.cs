using System.Text.Json.Serialization;
using API.Security;
using API.Tools;
using Microsoft.AspNetCore.Authorization;
//using Microsoft.Extensions.DependencyInjection.Extensions;
using Model.Configuration;
using ServerServices.Interfaces;
using ServerServices.Interfaces.Importers;
using ServerServices.Services;
using ServerServices.Services.Importers;
using ServerServices.Findings;
using ServerServices.Importers;
using ServerServices.Importers.Dedup;
using ServerServices.Governance;
using ServerServices.Filtering;
using ServerServices.Integrations;
using SharedServices.Interfaces;
using SharedServices.Services;
using Mapster;

using ServerServices.RiskIndex;

namespace API;

public static class ServicesBootstrapper
{
    public static void RegisterServices(IServiceCollection services, IConfiguration config)
    {
        AddGeneralServices(services, config);
        RegisterDependencyInjectionClasses(services, config);
        ConfigureServices(services, config);
    }

    private static void AddGeneralServices(IServiceCollection services,  IConfiguration config)
    {
        // Add services to the container.
        //services.AddControllers();
        services.AddControllers().AddJsonOptions(x =>
            x.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles);

        // Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
        //services.AddEndpointsApiExplorer();
        //services.AddSwaggerGen();
        


        // Removed AutoMapper registration

       
        services.AddFluentEmail(config["email:from"]!)
            .AddRazorRenderer()
            .AddSmtpSender(config["email:smtp:server"]!, Int32.Parse(config["email:smtp:port"]!));
        //services.AddMemoryCache();
        services.AddMemoryCache(options =>
        {
            // Overall 1024 size (no unit)
            options.SizeLimit = 1024;
        });
        //services.AddResponseCaching();

        // Track 7 milestone 7.3.2 — a per-source request budget on the credential endpoints.
        AuthRateLimiting.Register(services, config);
    }

    private static void RegisterDependencyInjectionClasses(IServiceCollection services, IConfiguration config)
    {
        if(config == null) throw new Exception("Error loading configuration");
        
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        
        services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        
        services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        // T684 (S82 D3): a refused entity configuration stops the start, before the hosted services registered after it.
        services.AddHostedService<API.Tools.EntitiesConfigurationStartupCheck>();
        services.AddHostedService<SelfTest>();

        services.AddSingleton<IClientRegistrationService, ClientRegistrationService>();
        services.AddSingleton<IAuthorizationHandler, ValidUserRequirementHandler>();
        services.AddSingleton<IAuthorizationHandler, UserInRoleRequirementHandler>();
        services.AddSingleton<IEnvironmentService, EnvironmentService>();

        // Track 7 milestone 7.3.2 — brute-force throttling, and finding NR-2026-008b's fix: the
        // in-process tracker is still the fast path (it is a singleton by necessity, since the
        // counters are its state) but a persisted counter now sits behind it, so the budget is shared
        // across API instances instead of multiplied by them.
        services.AddPersistedLoginThrottling();
        // M70, T432 (S60): the account checks of every sign-in path — Basic, JWT and the key sign-in — in one gate.
        services.AddSingleton<ServerServices.Security.ISignInGate, ServerServices.Security.SignInGate>();
        // M70, T432/T436 (S60): pending key sign-ins, their codes and enrolment tickets are process memory (singletons);
        // the logic over them is per use. The policy check refuses to start on an inconsistent allow-list (T442).
        services.AddSingleton<ServerServices.Auth.KeySignInStore>();
        services.AddTransient<ServerServices.Auth.IKeySignInService, ServerServices.Auth.KeySignInService>();
        services.AddSingleton<ServerServices.Auth.EnrolmentTicketStore>();
        services.AddTransient<ServerServices.Auth.IEnrolmentTicketService, ServerServices.Auth.EnrolmentTicketService>();
        services.AddHostedService<API.Tools.SecurityKeyStartupCheck>();
        services.AddHostedService<API.Tools.EnrolmentTicketJanitor>();
        services.AddSingleton<IAssessmentsService, AssessmentsService>();
        // T620 (S79 Q3): approving a plugin asks the administrator's security key. Only the API registers the step, so the
        // approval service of any other host approves nothing. Pending proofs are process memory, like the tickets above.
        services.AddSingleton<ServerServices.Auth.SecurityKeyStepUpStore>();
        services.AddTransient<ServerServices.Auth.ISecurityKeyStepUpService, ServerServices.Auth.SecurityKeyStepUpService>();
        // S79 D2 (T605/T606): install-time approval of manifest plugins; the API is the only host that writes it.
        services.AddSingleton<ServerServices.Plugins.Approval.IPluginApprovalService,
            ServerServices.Plugins.Approval.PluginApprovalService>();
        // S79 D3 (T609-T613): opens a plugin's reader for the person of the current request. Only the API registers it: a
        // host without a person has nobody to read for. Transient, like the FaceID service it asks.
        services.AddTransient<ServerServices.Plugins.Data.IPluginDataReaderFactory,
            ServerServices.Plugins.Data.PluginDataReaderFactory>();
        // S79 D4 (T615, T616): the windows a person is offered and the queries behind them; one limiter for the process.
        services.AddSingleton<ServerServices.Plugins.Extensions.PluginQueryRateLimiter>();
        services.AddTransient<ServerServices.Plugins.Extensions.IPluginExtensionService,
            ServerServices.Plugins.Extensions.PluginExtensionService>();
        services.AddSingleton<IPluginsService, PluginsService>();
        // T395/T396 (S57): one catalogue per process, over the singleton IPluginsService whose load passes invalidate it.
        services.AddSingleton<IPluginSyncCatalog, ServerServices.Plugins.PluginSyncCatalog>();
        services.AddSingleton<PluginSyncClientAddressPolicy>();
        // T401, T402 (S57): the receivers' status rows, and the credential provisioner (a singleton: it logs some
        // conditions once per process). Its hosted check runs after the master-key start-up resolve.
        services.AddTransient<IPluginSyncStatusStore, ServerServices.Plugins.SettingsPluginSyncStatusStore>();
        services.AddSingleton<IPluginSyncCredentialService, ServerServices.Plugins.PluginSyncCredentialService>();
        services.AddHostedService<MasterKeyStartupCheck>();
        services.AddHostedService<PluginSyncCredentialHostedService>();
        services.AddSingleton<JobManager>();
        // The same instance behind the interface: a second JobManager would keep its own list of
        // running jobs, and cancellation would find the wrong one.
        services.AddSingleton<IJobManager>(sp => sp.GetRequiredService<JobManager>());
        services.AddSingleton<IConfiguration>(config);
        
        // T292: one entity-tree cache per process, so a re-parent saved through any context invalidates it for all.
        services.AddSingleton<ServerServices.Security.IEntityHierarchy, ServerServices.Security.EntityHierarchy>();
        // One principal cache per process for the authentication handlers; DalService hands its Invalidate to every
        // context, so any save that changes a user, role, permission or assignment drops it (Security:PrincipalCacheSeconds).
        services.AddSingleton<ServerServices.Security.IPrincipalCache>(_ =>
            ServerServices.Security.PrincipalCache.FromConfiguration(config));
        services.AddSingleton<ServerServices.Security.IPrincipalResolver, ServerServices.Security.PrincipalResolver>();
        services.AddSingleton<IDalService, DalService>();
        
        //services.AddTransient<DALService>();

        var availableLocales = config.GetSection("languages:availableLocales");
        if (availableLocales == null) throw new Exception("Error invalid configuration");
        var defaultLocale = config.GetSection("languages:defaultLocale");
        if (defaultLocale == null) throw new Exception("Error invalid configuration");
        
        var langConf = new LanguagesConfiguration
        {
            AvailableLocales = availableLocales.Get<string[]>()!.ToList(),
            DefaultLocale = defaultLocale.Get<string>()!
        };

        services.AddSingleton<ILanguageManager>(_ => new LanguageManager(langConf));
        
        services.AddScoped<IEntityFilterMapperProvider, ApplicationEntityFilterMapperProvider>();
        
        services.AddTransient<IEmailService, EmailService>();
        services.AddTransient<IConfigurationsService, ConfigurationsService>();
        
        services.AddTransient<IMitigationsService, MitigationsService>();
        services.AddTransient<ITeamsService, TeamsService>();
        services.AddTransient<IRisksService, RisksService>();
        // Stage 9.1 (S41) — the risk linkage chain, beside the legacy entity link it coexists with.
        services.AddTransient<IRiskChainService, ServerServices.Governance.RiskChainService>();

        // Stage 9.3 (S43) — business impact analysis, cascading dependencies and restoration tests.
        services.AddTransient<IContinuityService, ServerServices.Governance.ContinuityService>();
        services.AddTransient<IUsersService, UsersService>();
        services.AddTransient<ILinksService, LinksService>();
        services.AddTransient<IRolesService, RolesService>();
        services.AddTransient<ISettingsService, SettingsService>();
        services.AddTransient<IFilesService, FilesService>();
        // GitHub #80 (S44) — a comment and evidence files on each answer of an assessment run.
        services.AddTransient<IAssessmentRunEvidenceService, AssessmentRunEvidenceService>();
        services.AddTransient<IAssessmentRiskLinksService, AssessmentRiskLinksService>();
        // M88 (T567, S74) — an assessment run submitted, scored and its findings raised in one transaction.
        services.AddTransient<IAssessmentRunSubmissionService, AssessmentRunSubmissionService>();
        services.AddTransient<IFaceIDService, FaceIDService>();
        services.AddTransient<IFixRequestsService, FixRequestsService>();
        services.AddTransient<IEntitiesService, EntitiesService>();
        // T504 — documentation files of a business process.
        services.AddTransient<IEntityDocumentsService, EntityDocumentsService>();
        services.AddTransient<IReportsService, ReportsService>();
        services.AddTransient<IExportService, ExportService>();
        services.AddTransient<IQuestPdfRenderingService, QuestPdfRenderingService>();
        services.AddTransient<IImportsService, ImportsService>();
        services.AddTransient<IStatisticsService, StatisticsService>();
        services.AddTransient<IIrpScheduleService, IrpScheduleService>();
        services.AddTransient<IPermissionsService, PermissionsService>();
        services.AddTransient<IMgmtReviewsService, MgmtReviewsService>();
        services.AddTransient<IHostsService, HostsService>();
        services.AddTransient<IVulnerabilitiesService, VulnerabilitiesService>();
        // M81, T524 and T528 (S69) — the findings filter helper: facet counts and saved views.
        services.AddTransient<IFindingFacetsService, FindingFacetsService>();
        services.AddTransient<IFindingFilterViewsService, FindingFilterViewsService>();
        // M71, T452 (S61 §8.1) — each user's dashboard layouts, read and written by their owner only.
        services.AddTransient<IDashboardLayoutsService, ServerServices.DashboardLayouts.DashboardLayoutsService>();
        // M82, T530 (S70) — the hosts showing one vulnerability.
        services.AddTransient<IFindingAffectedHostsService, FindingAffectedHostsService>();
        services.AddTransient<INetworkTopologyService, ServerServices.Topology.NetworkTopologyService>();
        services.AddTransient<IIncidentResponsePlansService, IncidentResponsePlansService>();
        services.AddTransient<IIncidentsService, IncidentsService>();
        services.AddTransient<IIrpAutomationService, IrpAutomationService>();
        services.AddTransient<ITechnologiesService, TechnologiesService>();
        services.AddTransient<IImpactsService, ImpactsService>();
        services.AddTransient<IJobsService, JobsService>();
        services.AddTransient<IMessagesService, MessagesService>();
        services.AddTransient<ICommentsService, CommentsService>();
        services.AddTransient<IVulnerabilityImporterFactory, ImporterFactory>();

        // Track 3 (ASPM). The importer registry and the dedup engine are transient like everything
        // else here: they hold no per-request state, and the importers themselves are static.
        services.AddTransient<IDeduplicationService, DeduplicationService>();
        services.AddTransient<IImporterRegistry, ImporterRegistry>();
        services.AddTransient<IFindingIngestionService, FindingIngestionService>();
        services.AddTransient<IFindingLifecycleService, FindingLifecycleService>();
        services.AddTransient<ISlaService, SlaService>();
        services.AddTransient<IApiTokensService, ApiTokensService>();
        // S77 (T588, T589): the /Systemic/v1 surface for other systems.
        services.AddTransient<ServerServices.Systemic.ISystemicEntitiesService, ServerServices.Systemic.SystemicEntitiesService>();
        services.AddTransient<ServerServices.Systemic.ISystemicHostsService, ServerServices.Systemic.SystemicHostsService>();
        // S82 (T682): the named lock that serialises the writes of one host external identity (GET_LOCK on MariaDB).
        services.AddSingleton<ServerServices.Systemic.IExternalIdentityLock>(ServerServices.Systemic.ExternalIdentityLock.Default);
        services.AddTransient<ServerServices.Systemic.ISystemicWhoamiService, ServerServices.Systemic.SystemicWhoamiService>();
        // S82 (T691): the batch runs its items through the two services above; its deadline reads the system clock.
        services.AddTransient<ServerServices.Systemic.ISystemicBatchService>(sp => new ServerServices.Systemic.SystemicBatchService(
            sp.GetRequiredService<ServerServices.Systemic.ISystemicEntitiesService>(),
            sp.GetRequiredService<ServerServices.Systemic.ISystemicHostsService>(), TimeProvider.System));
        // S77 (T585, T586): one throttle per process, so a token's last use is written at most once a minute whichever
        // transient service instance records it; the policy settings are cached for a minute; one limiter per process.
        services.AddSingleton<ServerServices.Findings.ApiTokenUseThrottle>();
        services.AddSingleton<ServerServices.Findings.IApiTokenPolicySettings, ServerServices.Findings.ApiTokenPolicySettings>();
        services.AddSingleton<API.Security.ApiTokenRateLimiter>();

        // Track 4 (Integrations). One registration for the whole graph, shared with the job host, the
        // console client and the tests — see IntegrationServiceRegistration for why that matters.
        services.AddTrack4Integrations();

        // Track 8 (Risk governance). Same reasoning: the enforcement rules have to be identical
        // whether a decision arrives from the desktop app, the portal or a background job.
        services.AddTrack8Governance();

        // M53 (S40 §9.2): the index's service graph — the day calculator, the snapshot and retention services the job host
        // runs, and the read layer of wave 4. Registered here so both hosts resolve the same graph.
        services.AddRiskIndex();

        services.AddSingleton<ISystemService, SystemService>();
    }

    private static void ConfigureServices(IServiceCollection services, IConfiguration config)
    {

        // Paging bounds moved to ServerServices.Filtering.FilterBounds — Gridify has no
        // options bag, so the clamp lives beside the code that applies it.
    }
}