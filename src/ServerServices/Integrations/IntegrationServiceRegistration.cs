using Contracts.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ServerServices.Auth;
using ServerServices.Http;
using ServerServices.Integrations.IssueTrackers;
using ServerServices.Integrations.IssueTrackers.Jira;
using ServerServices.Integrations.SecurityScorecard;
using ServerServices.Integrations.TrendMicro;
using ServerServices.Interfaces;
using ServerServices.Notifications;
using ServerServices.Secrets;
using ServerServices.Secrets.MachineIdentity;
using ServerServices.Services;
using ServerServices.Security;
using ServerServices.Security.MasterKey;

namespace ServerServices.Integrations;

/// <summary>
/// One registration of the whole Track 4 service graph, shared by the API, the background-job host,
/// the console client and the in-memory test base.
///
/// Centralized because the graph has four entry points and a dozen parts: the day the API registers a
/// provider the job host does not, a notification fires when a person clicks and silently does nothing
/// when a job runs. That failure is invisible in tests that only cover one host.
/// </summary>
public static class IntegrationServiceRegistration
{
    /// <summary>
    /// Registers notification channels and dispatch (4.1), issue trackers (4.2), enterprise
    /// authentication (4.3), the Vision One and SecurityScorecard integrations (4.4, 4.5), and the
    /// Jira Service Management and Assets facet (4.6).
    /// </summary>
    /// <param name="services">The container to add to.</param>
    /// <param name="includeOutboundHttp">
    /// False for a host that supplies its own <see cref="IOutboundHttpClient"/> — the tests do, so that
    /// no test can reach a real host.
    /// </param>
    public static void AddTrack4Integrations(this IServiceCollection services, bool includeOutboundHttp = true)
    {
        // Singleton: one pooled HttpClient for the process. A per-request client exhausts sockets under
        // a busy notification queue.
        if (includeOutboundHttp) services.AddSingleton<IOutboundHttpClient, OutboundHttpClient>();

        // TryAdd, not Add: a host that has already supplied its own protector — the tests do, over a
        // fixed root secret so nothing writes to the install's key file — keeps it. With Add, the last
        // registration wins and this one would silently replace the override.
        // Singleton, and resolved before the protector that depends on it: the key is read from a
        // TPM, a keychain or a file exactly once per process, and a transient would pay that cost —
        // several hundred milliseconds on the TPM path — on every credential read.
        services.TryAddSingleton<IMasterKeyProvider, MasterKeyProvider>();

        services.TryAddSingleton<ISecretProtector, SecretProtector>();

        // S57 (T400, T402): asked before the protector is resolved, whose constructor throws while a managed key file is
        // missing; the Lazy lets the plugin-sync services resolve the protector only after the key proved available.
        services.TryAddSingleton<ServerServices.Security.MasterKey.MasterKeyStatus>();
        services.TryAddTransient(sp => new Lazy<ISecretProtector>(sp.GetRequiredService<ISecretProtector>));

        // External secret vaults. Registered here rather than in a graph of their own because the
        // resolver sits on the credential read path of every service below it: an API that had it and
        // a job host that did not would mean vault-backed connections working when a person clicks and
        // failing when a schedule fires — the exact split this file exists to prevent.
        //
        // The cache is a singleton, and must be: its obfuscation key is per instance, so a transient
        // one would encrypt each entry under a key that is discarded before anything can read it,
        // producing a cache with a 100% miss rate and a vault call per request.
        // Plugins and settings are TryAdd, not Add: the API registers its own IPluginsService as a
        // singleton and keeps it. They are here at all because the vault graph below depends on them,
        // and a host that composed Track 4 without them used to resolve fine — right up until the
        // first credential read went through the resolver, which is a failure in production rather
        // than at startup.
        services.TryAddTransient<ISettingsService, SettingsService>();
        services.TryAddSingleton<IPluginsService, PluginsService>();

        services.TryAddSingleton<IObfuscatedSecretCache, ObfuscatedSecretCache>();
        services.AddTransient<IPluginHttpClient, PluginHttpClientAdapter>();

        // The factory alongside the adapter, not instead of it: a plugin injected with
        // IPluginHttpClient still gets the validating seam, while the vault service asks the factory
        // for one whose TLS behaviour matches the connection it is about to serve.
        services.TryAddSingleton<IPluginHttpClientFactory, PluginHttpClientFactory>();

        // Singletons, both of them, and for the same reason: the endpoint resolver's whole value is
        // the cache it holds, and a transient one would do a DNS lookup plus a health probe per node
        // for every credential a sync job reads. The lookup client underneath keeps DNS answers for
        // their TTL, which a transient would also throw away.
        services.TryAddSingleton<IDnsSrvLookup, DnsClientSrvLookup>();
        services.TryAddSingleton<IVaultEndpointResolver, VaultEndpointResolver>();

        // S59: the FerroGate agent seam every vault plugin call is handed. Stateless (one exchange
        // per proof, nothing cached), so one instance serves the process; TryAdd lets a test supply a fake.
        services.TryAddSingleton<IMachineIdentityProvider, FerroGateMachineIdentityProvider>();
        services.AddTransient<ISecretVaultService, SecretVaultService>();
        services.AddTransient<ISecretReferenceNormalizer, SecretReferenceNormalizer>();
        services.AddTransient<ISecretResolver, SecretResolver>();

        // Sync run tracking: the progress trail and the start/finish notifications, shared by every
        // integration that syncs. In this file rather than per-host for the reason the file exists —
        // the notifier is what makes a *scheduled* sync visible in the GUI, so a job host that lacked
        // it would leave exactly the runs nobody watched unannounced.
        //
        // IMessagesService is TryAdd because the API and the job host each register their own; it is
        // named here at all because the notifier needs it and the console client composes this graph
        // without it.
        services.TryAddTransient<IMessagesService, MessagesService>();
        services.AddTransient<IIntegrationSyncNotifier, IntegrationSyncNotifier>();
        services.AddTransient<IIntegrationSyncTracker, IntegrationSyncTracker>();

        // The reaper is in the shared graph even though only the job host schedules it: the API
        // resolves it too, so a future "settle this run" button has the service rather than a second
        // copy of the rule for how long a run may stay Running.
        services.AddTransient<IIntegrationSyncReaper, IntegrationSyncReaper>();

        // 4.1 — notification channels, dispatch and subscriptions.
        services.AddTransient<INotificationChannel, EmailNotificationChannel>();
        services.AddTransient<INotificationChannel, SlackNotificationChannel>();
        services.AddTransient<INotificationChannel, TeamsNotificationChannel>();
        services.AddTransient<INotificationChannel, WebhookNotificationChannel>();
        services.AddTransient<INotificationChannelRegistry, NotificationChannelRegistry>();
        services.AddTransient<INotificationSubscriptionsService, NotificationSubscriptionsService>();
        services.AddTransient<INotificationDispatcher, NotificationDispatcher>();
        services.AddTransient<INotificationEventPublisher, NotificationEventPublisher>();

        // 4.2 — issue trackers.
        services.AddTransient<IIssueTrackerProvider, JiraIssueTrackerProvider>();
        services.AddTransient<IIssueTrackerProvider, JiraDataCenterIssueTrackerProvider>();
        services.AddTransient<IIssueTrackerProvider, GitHubIssueTrackerProvider>();
        services.AddTransient<IIssueTrackerProvider, GitLabIssueTrackerProvider>();
        services.AddTransient<IIssueTrackerProvider, AzureDevOpsIssueTrackerProvider>();
        services.AddTransient<IIssueTrackerProviderRegistry, IssueTrackerProviderRegistry>();
        services.AddTransient<IIssueTrackerService, IssueTrackerService>();

        // 4.6 — Jira Service Management and Assets. Registered as part of the same graph rather than
        // behind a feature flag: the clients make no call until a connection enables them, and a
        // separate registration is how the API ends up with a service the job host does not have.
        services.AddTransient<IJiraServiceManagementClient, JiraServiceManagementClient>();
        services.AddTransient<IJiraAssetsClient, JiraAssetsClient>();
        services.AddTransient<IJiraMetadataClient, JiraMetadataClient>();
        services.AddTransient<IJiraIntegrationService, JiraIntegrationService>();

        // 4.3 — enterprise authentication. The pending-sign-in store must be a singleton: a per-request
        // instance would lose the PKCE verifier between starting a sign-in and completing it.
        services.AddSingleton<PendingFederatedSignIns>();
        services.AddTransient<IIdentityProvidersService, IdentityProvidersService>();
        services.AddTransient<IScimService, ScimService>();
        services.AddTransient<IWebAuthnService, WebAuthnService>();

        // M70 (S60) — security-key sign-in: the event record and the account-state operations, here so the console's
        // break-glass (T443) resolves the same graph as the API.
        services.AddTransient<ISecurityKeyEventWriter, SecurityKeyEventWriter>();
        services.AddTransient<ISecurityKeyAccountService, SecurityKeyAccountService>();
        // Singletons: the verified metadata is loaded once, and the code-session registry is the process's memory.
        services.TryAddSingleton<ISecurityKeyMetadataService, Mds3BlobMetadataService>();
        services.TryAddSingleton<SecurityKeyCodeSessions>();
        services.TryAddSingleton(TimeProvider.System);

        // 4.4 / 4.5 — posture providers.
        services.AddTransient<ITrendMicroClient, TrendMicroClient>();
        services.AddTransient<ITrendMicroService, TrendMicroService>();
        // T263 (S40 §6.6, §8.6): the vendor → entity rules the Vision One sync applies.
        services.AddTransient<EntityMappings.IVendorEntityMappingService, EntityMappings.VendorEntityMappingService>();
        services.AddTransient<ISecurityScorecardClient, SecurityScorecardClient>();
        services.AddTransient<ISecurityScorecardService, SecurityScorecardService>();

        // M56, T265–T268 (S40 §9.2): Tenable Vulnerability Management. The API queues manual runs and the job host runs
        // them, so both must resolve the same graph.
        services.AddTransient<Tenable.ITenableClient, Tenable.TenableClient>();
        services.AddTransient<Tenable.ITenableService, Tenable.TenableService>();

        // T11 (connector spec S4 §4, §6): plugin-hosted connectors. Here for the reason this file exists — the API stores
        // connections, probes them and queues runs, and the job host runs them; both must resolve the same graph. One
        // executor instance serves both seams, and the response caps come from Connectors:<kind>:MaxResponseBytes.
        services.TryAddSingleton(sp => sp.GetService<IConfiguration>() is { } configuration
            ? Connectors.ConnectorRunOptions.FromConfiguration(configuration)
            : new Connectors.ConnectorRunOptions());
        services.AddTransient<Connectors.ConnectorRunExecutor>();
        services.AddTransient<Connectors.IConnectorRunExecutor>(sp => sp.GetRequiredService<Connectors.ConnectorRunExecutor>());
        services.AddTransient<Connectors.IConnectorTestRunner>(sp => sp.GetRequiredService<Connectors.ConnectorRunExecutor>());
        services.AddTransient<Connectors.IConnectorEngineSwitch, Connectors.SettingsConnectorEngineSwitch>();
        services.AddTransient<Connectors.IConnectorSyncService, Connectors.ConnectorSyncService>();
        services.AddTransient<Connectors.IConnectorConnectionService, Connectors.ConnectorConnectionService>();

        // T23 (S6 §8): adoption and rollback between the built-in and generic stores, driven by `netrisk-console integrations`.
        services.TryAddSingleton(sp => sp.GetService<IConfiguration>() is { } adoptionConfiguration
            ? Adoption.ConnectorAdoptionOptions.FromConfiguration(adoptionConfiguration)
            : new Adoption.ConnectorAdoptionOptions());
        services.AddTransient<Adoption.IConnectorAdoptionService, Adoption.ConnectorAdoptionService>();

        // Track 9 Stage 9.4 (S45) — exploitation signals. In the shared graph for the reason this file
        // exists: the job host runs the KEV and EPSS syncs, the Vision One sync above records its EPSS
        // through the same service whichever host runs it, and the API reads what they wrote.
        services.AddTransient<IExploitationSignalsSyncService, ExploitationSignals.ExploitationSignalsSyncService>();
        services.AddTransient<IExploitationSignalsService, ExploitationSignals.ExploitationSignalsService>();

        // S62 (T466) — the ATT&CK catalogue: the job host's weekly sync and the console's offline import, same service.
        services.AddTransient<IAttackCatalogueSyncService, ExploitationSignals.AttackCatalogueSyncService>();
    }
}
