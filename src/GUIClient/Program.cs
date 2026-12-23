using Avalonia;
using ReactiveUI.Avalonia;
using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Threading;
using Avalonia.Controls;
using ClientServices;
using ClientServices.Interfaces;
using GUIClient.Tools;
using GUIClient.Tools.ServerConnection;
using Serilog;
using ILogger = Microsoft.Extensions.Logging.ILogger;
using DynamicData;   // Kernel extension methods (IndexOf / AddRange)

namespace GUIClient
{
    class Program
    {
        private const int TimeoutSeconds = 3;

        public static IServiceProvider ServiceProvider { get; private set; } = null!;

        /// <summary>The server URL an administrator deployed (see <see cref="ManagedServerUrl"/>), or null when there is none.</summary>
        public static string? DeployedServerUrl { get; private set; }

        /// <summary>Started with --diagnose: the connection diagnostics open before the main window, whatever the server answers.</summary>
        public static bool DiagnosticsRequested { get; private set; }

        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        [STAThread]
        public static void Main(string[] args)
        {
            string environment = "production";
            var envArg = args.FirstOrDefault(a => a.StartsWith("--environment=", StringComparison.Ordinal));
            if (envArg != null)
            {
                // --environment=dev
                var env = envArg.Substring("--environment=".Length);
                if (string.IsNullOrWhiteSpace(env))
                {
                    Console.WriteLine("Unknown environment");
                    return;
                }
                environment = env;
            }
            else if (args.Contains("--environment"))
            {
                // --environment dev
                var idx = args.IndexOf("--environment");
                var env = idx + 1 < args.Length ? args[idx + 1] : null;
                if (string.IsNullOrWhiteSpace(env))
                {
                    Console.WriteLine("Unknown environment");
                    return;
                }
                environment = env;
            }

            SubscribeToDomainUnhandledEvents();
            RegisterDependencies(environment);
            DiagnosticsRequested = args.Contains("--diagnose");

            // Before anything below changes the address: records which server the saved session belongs to.
            var mutableConfigurationService = ServiceProvider.GetRequiredService<IMutableConfigurationService>();
            ServerBoundState.Reconcile(mutableConfigurationService);

            if (args.Contains("--cleanServer"))
                mutableConfigurationService.RemoveConfigurationValue("Server");

            ApplyManagedServerUrl(environment);

            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
        }

        private static void SubscribeToDomainUnhandledEvents() =>
            AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
            {
                var logger = ServiceProvider.GetService<ILogger>();
                if (logger == null)
                {
                    Console.WriteLine("Unhandled application error: {0}", args.ExceptionObject);
                    return;
                }
                var ex = (Exception)args.ExceptionObject;
                logger.LogCritical($"Unhandled application error: {ex}");
            };

        /// <summary>
        /// Copies a server URL deployed in netrisk.ini / netrisk.&lt;environment&gt;.ini into the
        /// user's configuration store, where every caller reads it from. Runs after --cleanServer
        /// on purpose: a managed URL is authoritative. See <see cref="ManagedServerUrl"/>.
        /// </summary>
        private static void ApplyManagedServerUrl(string environment)
        {
            var managed = ManagedServerUrl.Resolve(ClientConfigurationSources.BaseDirectory,
                ConfigurationBootstrapper.SourcesFor(environment));
            DeployedServerUrl = managed;
            if (managed == null) return;

            var store = ServiceProvider.GetRequiredService<IMutableConfigurationService>();
            if (!ManagedServerUrl.ShouldReplace(store.GetConfigurationValue("Server"), managed)) return;

            store.SetConfigurationValue("Server", managed);
            ServiceProvider.GetService<ILogger>()?.LogInformation(
                "Server URL set to {Url} from the deployed configuration ({Environment})", managed, environment);
        }

        private static void RegisterDependencies(string environment)
        {
            var services = new ServiceCollection();
            Bootstrapper.Register(services, environment);
            ServiceProvider = services.BuildServiceProvider();
            ServiceProviderAccessor.Provider = ServiceProvider;
        }

        // Avalonia configuration, don't remove; also used by visual designer.
        private static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<App>()
                .UsePlatformDetect()
                // Registers the `fonts:Inter` collection Semi's font stack asks for first. Without
                // it macOS resolves the stack to PingFang SC, which has no accented Latin letters,
                // so "Números" took ú from another font and sat 2px off "Grupos" beside it.
                .WithInterFont()
                .LogToTrace()
                // Without a handler here, any exception escaping a ReactiveCommand is rethrown on
                // the dispatcher and aborts the process. See ReactiveErrorHandler.
                .UseReactiveUI(reactiveUi => reactiveUi.WithExceptionHandler(ReactiveErrorHandler.CreateObserver()))
                .UseSkia();
        }
    }
}
