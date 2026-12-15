using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Notifications;
using Xunit;

namespace ConsoleClient.Tests.Commands;

/// <summary>
/// Regression: <c>AddTrack4Integrations</c> registers <see cref="EmailNotificationChannel"/>, which needs
/// <see cref="IEmailService"/>. The console registered the first and never the second, so resolving any command that
/// reaches the lifecycle service (<c>findings stale-cleanup</c>) died with "Unable to resolve service for type
/// 'IEmailService' while attempting to activate 'EmailNotificationChannel'".
/// </summary>
public class ConsoleEmailRegistrationTest
{
    private static ServiceProvider Build(IDictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddSingleton(Substitute_Logger());
        global::ConsoleClient.Program.AddConsoleEmail(services, configuration);
        services.AddTransient<EmailNotificationChannel>();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static ILogger Substitute_Logger() => new LoggerConfiguration().CreateLogger();

    [Fact]
    public void TheEmailChannelResolvesWithTheConsoleRegistrations()
    {
        using var provider = Build(new Dictionary<string, string?>());
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IEmailService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<EmailNotificationChannel>());
    }

    [Fact]
    public void ConfiguredSmtpSettingsDoNotBreakTheRegistration()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["email:from"] = "netrisk@example.test",
            ["email:smtp:server"] = "smtp.example.test",
            ["email:smtp:port"] = "587"
        });

        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IEmailService>());
    }

    [Fact]
    public void AMalformedPortFallsBackToTheDefaultInsteadOfStoppingTheConsole()
    {
        using var provider = Build(new Dictionary<string, string?> { ["email:smtp:port"] = "not-a-port" });

        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IEmailService>());
    }
}
