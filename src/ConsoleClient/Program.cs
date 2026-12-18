using System.Runtime.InteropServices;
using System.Security.Claims;
using ConsoleClient.Commands;
using ConsoleClient.Configuration;
using DAL.Context;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Sinks.Spectre;
using ServerServices.Interfaces;
using ServerServices.SchemaUpgrade;
using ServerServices.Findings;
using ServerServices.Importers;
using ServerServices.Importers.Dedup;
using ServerServices.Governance;
using ServerServices.Integrations;
using ServerServices.Security;
using ServerServices.Services;
using Spectre.Console.Cli;
using Spectre.Console.Cli.Extensions.DependencyInjection;

namespace ConsoleClient;

public class Program
{
    public static void Main(string[] args)
    {
        RunApp(args);
    }

    public static IHostBuilder CreateHostBuilder(string[] args) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((context, config) =>
            {
#if DEBUG
                config.AddUserSecrets<Program>();
#endif
                config.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);
                // The deployment environment file, read directly rather than relied upon to have
                // been exported. The console container is a keepalive, so operator commands arrive
                // by `docker exec`, which inherits nothing the entrypoint exported into PID 1 — and
                // the launcher that does re-read the file (/usr/local/bin/netrisk-console) is only
                // one of the ways this binary gets started. The host-side wrapper on the deployed
                // servers is not shipped from this repository and runs /netrisk/ConsoleClient
                // directly, past it. Sits below the real environment for the reason the file itself
                // states: an explicit `docker exec -e Database__ConnectionString=...` must win.
                config.AddInMemoryCollection(DeploymentEnvironmentFile.Read());
                // Track 7 finding NR-2026-033: CreateDefaultBuilder already adds the environment
                // provider, but AddJsonFile above was registered after it, so the committed file won
                // every key they shared. Re-adding it last restores the documented precedence — file,
                // then developer overrides, then environment (docs/security/SECRETS.md).
                config.AddEnvironmentVariables();
            })
            .ConfigureServices((context, services) =>
            {
                var configuration = context.Configuration;

                string logDir = "";
                string logPath = "";

                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    logDir = "/var/log/netrisk";
                    logPath = logDir + "/logs";
                }
                else
                {
                    logDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) +
                             "/NRConsoleClient";
                    logPath = logDir + "/logs";
                }

                Directory.CreateDirectory(logDir);

                Log.Logger = new LoggerConfiguration()
                    .WriteTo.Spectre("{Timestamp:HH:mm:ss} [{Level:u4}] {Message:lj}{NewLine}{Exception}",
                        LogEventLevel.Warning)
                    .WriteTo.File(logPath,
                        outputTemplate: "{Timestamp:dd/MM/yy HH:mm:ss} [{Level:u4}] {Message:lj}{NewLine}{Exception}",
                        restrictedToMinimumLevel: LogEventLevel.Debug)
                    .MinimumLevel.Verbose()
                    .CreateLogger();

#if DEBUG
                Log.Information("Starting Console Client with debug");
#endif

                services.AddSingleton(Log.Logger);
                services.AddSingleton<IConfiguration>(configuration);
                
                AddConsoleIdentity(services);
                services.AddSingleton<IRiskCalculationService, RiskCalculationService>();
                services.AddSingleton<IEnvironmentService, EnvironmentService>();
                services.AddSingleton<ISyncKeyService, SyncKeyService>();
                services.AddSingleton<ISyncClient, SyncClient>();
                
                
                services.AddScoped<IClientRegistrationService, ClientRegistrationService>();
                services.AddScoped<IDatabaseService, DatabaseService>();
                services.AddScoped<ISchemaUpgradeService, SchemaUpgradeService>();
                services.AddScoped<IUsersService, UsersService>();
                services.AddScoped<IRolesService, RolesService>();
                services.AddScoped<ISettingsService, SettingsService>();
                services.AddScoped<ITechnologiesService, TechnologiesService>();
                services.AddScoped<IPermissionsService, PermissionsService>();
                services.AddScoped<IConfigurationsService, ConfigurationsService>();

                // Track 3 (ASPM). The CI gate reads an import's counts, which means the ingestion
                // service; that in turn needs the dedup engine and the SLA policy resolver.
                // S79 D2.8 (T606): the console loads an approved manifest plugin and never writes approval state, as the
                // job host does; a manifest plugin it finds unapproved is skipped, not registered.
                services.AddScoped<ServerServices.Plugins.Approval.IPluginApprovalService,
                    ServerServices.Plugins.Approval.PluginApprovalService>();
                services.AddScoped<IPluginsService>(sp => new PluginsService(sp.GetRequiredService<Serilog.ILogger>(),
                    sp.GetRequiredService<IDalService>(), sp.GetRequiredService<ISettingsService>(),
                    sp.GetRequiredService<ServerServices.Plugins.Approval.IPluginApprovalService>(),
                    ServerServices.Plugins.Approval.PluginHostRole.JobHost));
                services.AddScoped<IDeduplicationService, DeduplicationService>();
                services.AddScoped<ISlaService, SlaService>();
                services.AddScoped<IFindingIngestionService, FindingIngestionService>();
                services.AddScoped<IFindingLifecycleService, FindingLifecycleService>();
                // M73, T476 (S63): no IStaleFindingCleanupService here on purpose. FindingsCommand composes it per run
                // under its own scope grant; resolved from this container it would read DenyAll and refuse.

                // Track 4 (Integrations). The console needs the graph because the lifecycle and
                // ingestion services now raise notification events, and because `integrations`
                // commands drive the connections directly.
                services.AddTrack4Integrations();

                // The graph above registers EmailNotificationChannel, which needs IEmailService; without this the
                // `findings` command cannot even be constructed (ConsoleEmailRegistrationTest).
                AddConsoleEmail(services, configuration);

                // Track 8 (Risk governance). The console's schema-upgrade and reporting commands read
                // the governance tables, and `calculation` now drives the residual pass.
                services.AddTrack8Governance();

                var factory = new SerilogLoggerFactory(Log.Logger);
                services.AddSingleton<ILoggerFactory>(factory);

                // AutoMapper profiles removed; replaced by Mapster or direct Adapt usage

                var dalService = new DalService(configuration, new BackgroundServiceHttpContextAccessor());

                services.AddDbContext<NRDbContext>(options =>
                {
                    options.UseMySql(dalService.GetConnectionString(), dalService.GetMysqlServerVersion());
                    options.UseLoggerFactory(factory);
                });



                var registrar = new DependencyInjectionRegistrar(services);
                var app = new CommandApp<RegistrationCommand>(registrar);

                app.Configure(config =>
                {
#if DEBUG
                    config.PropagateExceptions();
                    config.ValidateExamples();
#endif

                    config.AddCommand<UserCommand>("user");
                    config.AddCommand<RegistrationCommand>("registration");
                    config.AddCommand<DatabaseCommand>("database");
                    config.AddCommand<SettingsCommand>("settings");
                    config.AddCommand<TechnologyCommand>("technologies");
                    config.AddCommand<CalculationCommands>("calculation");
                    config.AddCommand<KeysCommand>("keys");
                    config.AddCommand<WebsiteCommand>("website");
                    config.AddCommand<CiCommand>("ci");
                    config.AddCommand<VaultCommand>("vault");
                    config.AddCommand<IntegrationsCommand>("integrations");
                    config.AddCommand<FindingsCommand>("findings");
                    config.AddCommand<AttackCatalogueCommand>("attack-catalogue");
                });

                services.AddSingleton(app);
            })
            .UseSerilog();

    /// <summary>
    /// The console's identity, shared by every command: the background principal with no entity-scope claim, so every
    /// scoped read is <c>DenyAll</c>, and the DAL over it. The only console grant is created inside
    /// <c>FindingsCommand</c>'s own run and is never registered here (S63, T476).
    /// </summary>
    public static void AddConsoleIdentity(IServiceCollection services)
    {
        services.AddSingleton<IHttpContextAccessor, BackgroundServiceHttpContextAccessor>();
        services.AddSingleton<ServerServices.Security.IEntityHierarchy, ServerServices.Security.EntityHierarchy>();
        services.AddSingleton<IDalService, DalService>();
    }

    /// <summary>
    /// Registers <see cref="IEmailService"/> as the background-jobs host does, from the same <c>email:*</c> keys, with
    /// the same defaults. A malformed port falls back to 25 rather than stopping a console that may never send mail.
    /// </summary>
    public static void AddConsoleEmail(IServiceCollection services, IConfiguration configuration)
    {
        var port = int.TryParse(configuration["email:smtp:port"], out var parsed) ? parsed : 25;

        services.AddFluentEmail(configuration["email:from"] ?? "no-reply@netrisk.io")
            .AddRazorRenderer()
            .AddSmtpSender(configuration["email:smtp:server"] ?? "localhost", port);
        services.AddTransient<IEmailService, EmailService>();
    }

    public static void RunApp(string[] args)
    {
        var host = CreateHostBuilder(args).Build();

        // S57 (T405): with Secrets:MasterKeyManagedExternally, a missing key file is reported as the console starts, with
        // its key id when present; outside managed mode nothing is resolved until a command needs the key, as before.
        host.Services.GetService<ServerServices.Security.MasterKey.MasterKeyStatus>()?.CheckAtStartUp();

        var app = host.Services.GetRequiredService<CommandApp<RegistrationCommand>>();
        app.Run(args);
    }
}