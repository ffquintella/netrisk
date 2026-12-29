using GUIClient.Navigation;
using GUIClient.Notifications;
using System.Reflection;
using ClientServices.Interfaces;
using ClientServices.Services;
using GUIClient.Tools;
using GUIClient.Tools.Camera;
using GUIClient.ViewModels.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Model.Configuration;

namespace GUIClient;

public class GeneralServicesBootstrapper
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<ILocalizationService>(sp => new LocalizationService(
            sp.GetRequiredService<ILoggerFactory>(),
            Assembly.GetAssembly(typeof(GeneralServicesBootstrapper))!));

        // T700: explains an unreachable server; calls it directly, never through IRestService, which fixes its address on first use.
        services.AddSingleton<GUIClient.Tools.ServerConnection.IConnectionDiagnostics>(_ =>
            new GUIClient.Tools.ServerConnection.ConnectionDiagnostics());

        // S83: the shell's one severity filter; only the shell writes it, screens that opt in read it.
        services.AddSingleton(sp => new GUIClient.Tools.Severity.SeverityFilterState(
            new GUIClient.Tools.Severity.ConfigurationSeverityFilterStore(
                sp.GetRequiredService<IMutableConfigurationService>())));

        services.AddSingleton<IRegistrationService>(sp => new RegistrationService(
            sp.GetRequiredService<ILoggerFactory>(),
            sp.GetRequiredService<IMutableConfigurationService>(),
            sp.GetRequiredService<IRestService>()));

        services.AddSingleton<IAuthenticationService>(sp => new AuthenticationRestService(
            sp.GetRequiredService<IRegistrationService>(),
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IMutableConfigurationService>(),
            sp.GetRequiredService<IEnvironmentService>()));

        services.AddSingleton<IClientService>(sp => new ClientService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<CameraManager>(sp => new CameraManager(
            sp.GetRequiredService<ILoggerFactory>(),
            sp.GetRequiredService<IFaceIDService>(),
            sp.GetRequiredService<ILocalizationService>().GetLocalizer(typeof(CameraManager).Assembly)));

        services.AddSingleton<PluginManager>(sp => new PluginManager(
            sp.GetRequiredService<ILoggerFactory>(),
            sp.GetRequiredService<IPluginsService>(),
            sp.GetRequiredService<IAuthenticationService>(),
            sp.GetRequiredService<IFaceIDService>(),
            sp.GetRequiredService<IMemoryCacheService>()));

        // Track 11 (S55, M61): the loopback MCP server agents connect to. Off until the user switches it on.
        services.AddSingleton<GUIClient.Agents.IAgentApprovalPrompter, GUIClient.Agents.AvaloniaAgentApprovalPrompter>();
        services.AddSingleton<GUIClient.Agents.AgentCoworkService>(sp => new GUIClient.Agents.AgentCoworkService(
            sp.GetRequiredService<IMutableConfigurationService>(),
            sp.GetRequiredService<IEnvironmentService>(),
            sp.GetRequiredService<IAuthenticationService>(),
            sp.GetRequiredService<GUIClient.Agents.IAgentApprovalPrompter>(),
            // M62/M63: the read and edit tools wrap the same ClientServices the GUI's screens use (S55: one path to the API),
            // composed by the one factory the inventory test also builds; the registry refuses any tool not reviewed.
            GUIClient.Agents.EditTools.AgentToolCatalog.Create(sp),
            // T362: the S52/S46 classification every tool applies, read through the same ClientServices.
            new GUIClient.Agents.ClientServicesClassificationSource(
                sp.GetRequiredService<IEntitiesService>(),
                sp.GetRequiredService<IDataCatalogueService>(),
                sp.GetRequiredService<IRiskFlagsService>(),
                sp.GetRequiredService<IHostsService>(),
                sp.GetRequiredService<IAssessmentsService>(),
                sp.GetRequiredService<IRiskChainService>())));
        // The Cyber Risk Overview's agent tools come from its module (S40 §11.5: only the module names the index contracts).
        services.AddSingleton<GUIClient.Agents.IAgentToolSource>(sp =>
            new GUIClient.Tools.RiskIndex.RiskOverviewAgentTools(sp.GetRequiredService<IRiskIndexService>()));
        // Clears the read caches on every sign-in and expired session (attached in App).
        services.AddSingleton<SessionCacheReset>(sp => new SessionCacheReset(
            sp.GetRequiredService<IMemoryCacheService>(),
            sp.GetRequiredService<IHostsService>()));

        services.AddSingleton<IMemoryCacheService, MemoryCacheService>();
        services.AddSingleton<ConstantManager>();
        services.AddSingleton<IMainWindowProvider, MainWindowProvider>();
        services.AddSingleton<IDialogService>(sp => new DialogService(
            sp.GetRequiredService<IMainWindowProvider>()));

        services.AddSingleton<IStatisticsService>(sp => new StatisticsRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IAuthenticationService>()));

        // T455 (S61 §8.3) — the signed-in user's own dashboard layout.
        services.AddSingleton<IDashboardLayoutsService>(sp => new DashboardLayoutsRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddSingleton<IAssessmentsService>(sp => new AssessmentsRestService(
            sp.GetRequiredService<IRestService>()));

        // GitHub #80 (S44) — the comment and evidence on each answer of an assessment run.
        services.AddSingleton<IAssessmentEvidenceService>(sp => new AssessmentEvidenceRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IFilesService>()));

        // T504 — the documentation files of a business process.
        services.AddSingleton<IEntityDocumentsService>(sp => new EntityDocumentsRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IFilesService>()));

        services.AddSingleton<IRestService>(sp => new RestService(
            sp.GetRequiredService<ILoggerFactory>(),
            sp.GetRequiredService<ServerConfiguration>(),
            sp.GetRequiredService<IEnvironmentService>(),
            sp.GetRequiredService<IMutableConfigurationService>()));

        services.AddSingleton<IRisksService>(sp => new RisksRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IAuthenticationService>()));

        services.AddSingleton<ITeamsService>(sp => new TeamsRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IMemoryCacheService>()));

        services.AddSingleton<IRolesService>(sp => new RolesRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddSingleton<IMitigationService>(sp => new MitigationRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IAuthenticationService>()));

        services.AddSingleton<IUsersService>(sp => new UsersRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IMemoryCacheService>()));
        // M70 (S60): the security-key routes — own keys, tickets, and the administrator's account operations.
        services.AddSingleton<ISecurityKeysService>(sp => new SecurityKeysRestService(
            sp.GetRequiredService<IRestService>()));
        // T446: the key ceremony runs in this process, over CTAP2/USB HID, behind an interface the flows are tested with.
        services.AddSingleton<GUIClient.Tools.SecurityKeys.ISecurityKeyAuthenticator>(_ =>
            new GUIClient.Tools.SecurityKeys.Ctap.YubicoSecurityKeyAuthenticator());

        services.AddSingleton<IFilesService>(sp => new FilesRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IAuthenticationService>()));

        services.AddSingleton<IPluginsService>(sp => new PluginsRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IAuthenticationService>()));

        services.AddSingleton<IEntitiesService>(sp => new EntitiesRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IAuthenticationService>(),
            sp.GetRequiredService<IMemoryCacheService>()));

        services.AddSingleton<IMgmtReviewsService>(sp => new MgmtReviewsRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddSingleton<ISystemService>(sp => new SystemRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IVulnerabilitiesService>(sp => new VulnerabilitiesRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IMemoryCacheService>()));

        // Track 3 (ASPM) administration: dedup heuristics, SLA policy, risk acceptances, CI tokens.
        services.AddTransient<IFindingsAdminService>(sp => new FindingsAdminRestService(
            sp.GetRequiredService<IRestService>()));

        // T592 (S77): the API token screens — the Account window's own tokens and the administration's list.
        services.AddTransient<IApiTokenService>(sp => new ApiTokenRestService(sp.GetRequiredService<IRestService>()));

        // Track 8 (Risk governance): acceptance, appetite, the audit trail, treatment tasks,
        // pending-risk triage and quantitative scoring.
        services.AddTransient<IRiskGovernanceService>(sp => new RiskGovernanceRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.1 (S41): the risk linkage chain and the critical-process coverage metric.
        services.AddTransient<IRiskChainService>(sp => new RiskChainRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.3 (S43): business impact analysis, cascading dependencies, restoration tests.
        services.AddTransient<IContinuityService>(sp => new ContinuityRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.4 (S45): exploitation signals — KEV, EPSS, ATT&CK and the prioritization. The
        // desktop surface that uses it is T302.
        services.AddTransient<IExploitationSignalsService>(sp => new ExploitationSignalsRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.5 (S46): the eleven flags, Gate A, the Phase 4 decision and Top Risks. The desktop
        // surface that uses it is T303.
        services.AddTransient<IRiskFlagsService>(sp => new RiskFlagsRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.6 (S47): treatment economics — the option and monetary cost, Gate C, the target level and
        // Gate D. The desktop surface that uses it is T304.
        services.AddTransient<ITreatmentEconomicsService>(sp => new TreatmentEconomicsRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.7 (S48): tail statistics and portfolio — the tail of a risk, its loss components, the
        // declared correlations, the portfolio aggregation and the appetite's monetary tolerances.
        services.AddTransient<ITailRiskService>(sp => new TailRiskRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.8 (S49): KRIs, their readings and links, the mandatory reassessment triggers and the
        // methodology's metrics panel. No view consumes it yet — the desktop surface is T306.
        services.AddTransient<IMonitoringService>(sp => new MonitoringRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.9 (S50): the archive with its reopening conditions and quarterly review, incident backtesting
        // and the risk committee. No view consumes it yet — the desktop surface is T307.
        services.AddTransient<IDecisionCycleService>(sp => new DecisionCycleRestService(
            sp.GetRequiredService<IRestService>()));

        // S65 (T491): the committee secretary — designation, meetings, minutes and resolutions on the risk-committee screen.
        services.AddTransient<ICommitteeSecretaryService>(sp => new CommitteeSecretaryRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.10 (S51): the third-party register — suppliers, HECVAT, SBOM, sub-processors, data locations and
        // the concentration by supplier, cloud and identity. No view consumes it yet — the desktop surface is T308.
        services.AddTransient<IThirdPartiesService>(sp => new ThirdPartiesRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.11 (S52): the LGPD data catalogue — legal basis by purpose, retention, location, transfer, the RIPD
        // and the legal requirements of a risk. No view consumes it yet — the desktop surface is T309.
        services.AddTransient<IDataCatalogueService>(sp => new DataCatalogueRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 9 Stage 9.12 (S53): AI governance — the model inventory, its data, metric readings and human overrides, and
        // the models a risk involves. No view consumes it yet — the desktop surface is T310.
        services.AddTransient<IAiGovernanceService>(sp => new AiGovernanceRestService(
            sp.GetRequiredService<IRestService>()));

        // Track 10 M54 (S40 §8.9): the Cyber Risk Overview's read API — overview, trend, drill-down, objects, changes,
        // contributions, governance indicators, publication and the profile reads behind the profile chip.
        services.AddTransient<IRiskIndexService>(sp => new RiskIndexRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IAuthenticationService>()));

        // Track 10 M55 (S40 §8.4, §8.9): the profile lifecycle and the publication switch behind the Risk index admin pane.
        services.AddTransient<IRiskIndexConfigService>(sp => new RiskIndexConfigRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IAuthenticationService>()));

        // Track 4 (Integrations) administration: notification channels and subscriptions, issue
        // trackers, identity providers, SCIM tokens, and the two posture providers.
        services.AddTransient<IIntegrationsService>(sp => new IntegrationsRestService(
            sp.GetRequiredService<IRestService>()));

        // T30: the plugin-hosted connectors (/Connectors), write-only for secrets.
        services.AddTransient<IConnectorsService>(sp => new ConnectorsRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IIncidentsService>(sp => new IncidentsRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IFaceIDService>(sp => new FaceIDRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<ICommentsService>(sp => new CommentsRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IConfigurationsService>(sp => new ConfigurationsRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddSingleton<IHostsService>(sp => new HostsRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<INetworkTopologyService>(sp => new NetworkTopologyRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<ITechnologiesService>(sp => new TechnologiesRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IReportsService>(sp => new ReportsRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IReportTemplatesService>(sp => new ReportTemplatesRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IReportSchedulesService>(sp => new ReportSchedulesRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IListLocalizationService>(sp => new ListLocalizationService(
            typeof(GeneralServicesBootstrapper).Assembly));

        services.AddSingleton<IImpactsService>(sp => new ImpactsRestService(
            sp.GetRequiredService<IRestService>(),
            sp.GetRequiredService<IListLocalizationService>()));

        services.AddTransient<IVulnerabilityImporterService, VulnerabilityImporterService>();

        services.AddTransient<IMessagesService>(sp => new MessagesRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IFixRequestsService>(sp => new FixRequestsRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IEmailsService>(sp => new EmailsRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IIncidentResponsePlansService>(sp => new IncidentResponsePlansRestService(
            sp.GetRequiredService<IRestService>()));
            
        services.AddTransient<IUserAccessService>(sp => new UserAccessRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IIrpTemplatesService>(sp => new IrpTemplatesRestService(
            sp.GetRequiredService<IRestService>()));

        services.AddTransient<IExportClientService>(sp => new ExportClientService(sp.GetRequiredService<IRestService>()));

        // Single route into the shell's view stack and its auxiliary windows (IX-7).
        services.AddSingleton<INavigationService>(sp =>
            new NavigationService(sp.GetRequiredService<IMainWindowProvider>(), sp));

        // S79 D4.4 (T617): what the plugins offer this user, shared by the navigation bar, the router and Admin → Plugins.
        services.AddSingleton<GUIClient.Tools.Plugins.PluginUiCatalog>();

        // T700: the connection diagnostics on demand, for the Tools menu and the sign-in window.
        services.AddSingleton<GUIClient.Tools.ServerConnection.IConnectionDiagnosticsOpener>(sp =>
            new GUIClient.Helpers.ConnectionDiagnosticsOpener(sp.GetRequiredService<INavigationService>()));

        // The modules a record can be opened in (S40 §10.3): each registers itself; navigation finds it here (IX-7).
        services.AddSingleton<SelectableModules>();

        // The modules that ask before their unsaved changes are discarded by a switch or a close (T455, S61 §6.2).
        services.AddSingleton<ModuleLeaveGuards>();

        // Transient-feedback channel for IX-4. Singleton: the shell binds one toast host to it.
        services.AddSingleton<NotificationService>();
        services.AddSingleton<INotificationService>(sp => sp.GetRequiredService<NotificationService>());

        // Dialog view-models are resolved by name from the DI container by DialogService
        // (Program.ServiceProvider.GetRequiredService). Register every concrete dialog
        // view-model so opening any dialog doesn't throw "No service for type ...".
        RegisterDialogViewModels(services);
    }

    /// <summary>
    /// Registers all concrete view-models deriving from <see cref="DialogViewModelBase{TResult}"/>
    /// as transient services. <see cref="ViewModels.Dialogs.DialogService"/> resolves dialog
    /// view-models from the container by type, so each must be registered.
    /// </summary>
    private static void RegisterDialogViewModels(IServiceCollection services)
    {
        var assembly = Assembly.GetAssembly(typeof(GeneralServicesBootstrapper))!;

        foreach (var type in assembly.GetTypes())
        {
            if (type.IsAbstract || type.IsGenericTypeDefinition || !IsDialogViewModel(type))
                continue;

            services.AddTransient(type);
        }
    }

    private static bool IsDialogViewModel(System.Type type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType &&
                current.GetGenericTypeDefinition() == typeof(DialogViewModelBase<>))
            {
                return true;
            }
        }

        return false;
    }
}
