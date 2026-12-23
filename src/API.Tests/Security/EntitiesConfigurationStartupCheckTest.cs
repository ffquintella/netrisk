using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using API.Tools;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using Serilog;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T684 (S82 D3): the API does not start on an entity configuration its loader refuses — one declaring a property a token
/// must never write, or a type it must never create — instead of starting and failing every entity read and write. The
/// configurations written here are invented; the shipped one is the file beside the assembly.
/// </summary>
[TestSubject(typeof(EntitiesConfigurationStartupCheck))]
public class EntitiesConfigurationStartupCheckTest
{
    private static EntitiesConfigurationStartupCheck Check(string? path = null) =>
        path is null
            ? new EntitiesConfigurationStartupCheck(Substitute.For<ILogger>())
            : new EntitiesConfigurationStartupCheck(Substitute.For<ILogger>()) { Path = path };

    private static string Write(string yaml)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"entities-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(path, yaml);
        return path;
    }

    private const string Refused = """
        version: "9.0"
        definitions:
          application:
            isRoot: True
            properties:
              name:
                type: String
                maxSize: 250
                nullable: False
                tokenWritable: True
              internetFacing:
                type: Boolean
                maxSize: -1
                nullable: True
                tokenWritable: True
        """;

    [Fact]
    public async Task TestTheShippedConfigurationStarts()
    {
        await Check().StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TestARefusedConfigurationStopsTheStartWithAClearMessage()
    {
        var path = Write(Refused);
        try
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Check(path).StartAsync(CancellationToken.None));

            Assert.Contains("does not start", refused.Message);
            Assert.Contains(path, refused.Message);
            Assert.Contains("'internetFacing' of 'application'", refused.Message);
            Assert.Contains("tokenWritable", refused.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A configuration that is not there, or not YAML, would fail every entity call: it stops the start too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestAMissingOrMalformedConfigurationStopsTheStart(bool present)
    {
        var path = present ? Write("version: [\n  unclosed") : System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"absent-{Guid.NewGuid():N}.yaml");
        try
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Check(path).StartAsync(CancellationToken.None));

            Assert.Contains("does not start", refused.Message);
            Assert.Contains(path, refused.Message);
        }
        finally
        {
            if (present) File.Delete(path);
        }
    }

    /// <summary>The check is a hosted service of the API, started before the server listens.</summary>
    [Fact]
    public void TestTheApiRegistersTheCheck()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["email:from"] = "no-reply@netrisk.test",
                ["email:smtp:server"] = "localhost",
                ["email:smtp:port"] = "25",
                ["languages:availableLocales:0"] = "en-US",
                ["languages:defaultLocale"] = "en-US",
            })
            .Build();
        var services = new ServiceCollection();

        API.ServicesBootstrapper.RegisterServices(services, config);

        Assert.Contains(typeof(EntitiesConfigurationStartupCheck),
            services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType));
    }
}
