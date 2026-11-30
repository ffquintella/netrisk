using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Packaging.Tests;

/// <summary>
/// Where a deployed installation keeps its database credential (security finding NR-2026-025).
///
/// The Puppet module used to render <c>Database:ConnectionString</c>, password included, into
/// <c>appsettings.json</c> on every target host. Milestone 7.3.3 forbids that, and the reason is
/// mundane rather than exotic: a configuration file is the thing that gets copied into a support
/// ticket, pasted into a chat, and read by anything that can read the install directory.
///
/// Until NR-2026-033 was fixed there was no alternative — the hosts never read environment
/// variables at all — so this test is only meaningful now that they do. It asserts on the shipped
/// templates rather than on a rendered host, because Puppet cannot be run here and a template that
/// silently regains a <c>pwd=</c> is exactly the regression nobody notices.
/// </summary>
public class DeploymentSecretPlacementTest
{
    private static string PuppetRoot =>
        Path.Combine(RepositoryPaths.RepositoryRoot, "build", "puppet", "modules", "netrisk");

    private static readonly string[] AppSettingsTemplates =
    [
        Path.Combine("templates", "api", "appsettings.json.epp"),
        Path.Combine("templates", "backgroundJobs", "appsettings.json.epp"),
        Path.Combine("templates", "console", "appsettings.json.epp"),
        Path.Combine("templates", "website", "appsettings.json.epp"),
    ];

    private static readonly string[] Manifests =
    [
        Path.Combine("manifests", "api.pp"),
        Path.Combine("manifests", "backgroundjobs.pp"),
        Path.Combine("manifests", "console.pp"),
        Path.Combine("manifests", "website.pp"),
    ];

    private static string Read(string relative)
    {
        var path = Path.Combine(PuppetRoot, relative);
        Assert.True(File.Exists(path), $"{relative} is missing from the Puppet module");
        return File.ReadAllText(path);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TestNoAppSettingsTemplateRendersTheDatabaseCredential(int index)
    {
        var content = Read(AppSettingsTemplates[index]);

        Assert.DoesNotContain("pwd=", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ConnectionString\"", content, StringComparison.OrdinalIgnoreCase);

        // Not even as a declared parameter. A dead `$db_password` in the template still means the
        // credential is handed to the renderer, and it is the first thing the next person editing
        // this file will reach for.
        Assert.DoesNotContain("db_password", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("db_server", content, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The replacement exists and uses .NET's configuration separator. A single underscore would set
    /// a variable nothing reads, which fails as "cannot connect to the database" on first boot.
    /// </summary>
    [Fact]
    public void TestTheEnvironmentTemplateSetsTheConnectionStringWithTheDotNetSeparator()
    {
        var content = Read(Path.Combine("templates", "env", "netrisk.env.epp"));

        Assert.Contains("Database__ConnectionString=", content);
        Assert.DoesNotContain("Database_ConnectionString=", content.Replace("Database__", "X"));
        Assert.Contains("pwd=<%= $db_password %>", content);
    }

    /// <summary>
    /// Mode 0600 owned by the service account, and <c>show_diff => false</c> — the Puppet run report
    /// is otherwise a second plaintext copy of the credential, published to whoever reads the report.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TestEveryManifestWritesTheEnvironmentFileRestrictedAndUndiffed(int index)
    {
        var content = Read(Manifests[index]);

        Assert.Contains("/netrisk/netrisk.env", content);
        Assert.Contains("netrisk/env/netrisk.env.epp", content);

        var block = content[content.IndexOf("'/netrisk/netrisk.env'", StringComparison.Ordinal)..];
        block = block[..block.IndexOf('}')];

        Assert.Contains("'0600'", block);
        Assert.Contains("show_diff => false", block);
        Assert.Contains("owner     => $user", block);
    }

    /// <summary>
    /// The container path. An environment file nothing reads is an outage rather than a hardening
    /// step, so every entrypoint has to load it — and the three that drop privileges have to load it
    /// <em>inside</em> the <c>sudo -u netrisk</c> shell, because sudo scrubs the environment by
    /// default and a variable exported by root would not survive the switch.
    ///
    /// How they read it is <see cref="DeploymentEnvironmentFileLoaderTest"/>'s subject: 2.17.0 used
    /// <c>. /netrisk/netrisk.env</c>, and the shell ate the connection string at its first <c>;</c>.
    /// </summary>
    [Theory]
    [InlineData("entrypoint-api.sh", true)]
    [InlineData("entrypoint-backgroundjobs.sh", true)]
    [InlineData("entrypoint-website.sh", true)]
    // The console container runs as root and keeps itself alive for `docker exec`, so there is no
    // privilege drop to be inside of; it loads the file in its own shell instead.
    [InlineData("entrypoint-console.sh", false)]
    public void TestEveryDockerEntrypointLoadsTheEnvironmentFile(string script, bool dropsPrivileges)
    {
        var path = Path.Combine(RepositoryPaths.RepositoryRoot, "build", "Docker", script);

        Assert.True(File.Exists(path), $"{script} is missing");

        var content = File.ReadAllText(path);

        Assert.Contains("load_netrisk_env() {", content, StringComparison.Ordinal);
        Assert.Contains("/netrisk/netrisk.env", content, StringComparison.Ordinal);

        var invocations = File.ReadAllLines(path)
            .Where(l => l.Contains("load_netrisk_env", StringComparison.Ordinal))
            .Where(l => !l.TrimStart().StartsWith("load_netrisk_env() {", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(invocations);

        if (dropsPrivileges)
            Assert.All(invocations, line =>
            {
                Assert.Matches(@"sudo (--preserve-env=\S+ )?-u netrisk", line);

                // `declare -f` is what carries the function across the privilege drop; without it
                // the sudo shell calls a function it has never seen.
                Assert.Contains("declare -f load_netrisk_env", line, StringComparison.Ordinal);
            });
        else
            Assert.All(invocations, line =>
                Assert.DoesNotContain("sudo", line, StringComparison.Ordinal));
    }

    /// <summary>
    /// Nothing anywhere in the Puppet module carries a literal password. Every value is a parameter,
    /// which is what makes the module safe to keep in the repository at all.
    /// </summary>
    [Fact]
    public void TestNoPuppetFileCarriesALiteralCredential()
    {
        var offenders = Directory
            .EnumerateFiles(PuppetRoot, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".pp") || f.EndsWith(".epp"))
            .Where(f =>
            {
                var content = File.ReadAllText(f);

                // A pwd= whose value is not a template variable is a hardcoded credential.
                var index = content.IndexOf("pwd=", StringComparison.OrdinalIgnoreCase);
                if (index < 0) return false;

                var after = content[(index + 4)..];
                return !after.StartsWith("<%=") && !after.StartsWith("$");
            })
            .Select(f => Path.GetRelativePath(PuppetRoot, f))
            .ToList();

        Assert.Empty(offenders);
    }

    // --- S57: the plugin-sync URL and pin (T400) and the managed master-key flag (T405) -------------------------------

    /// <summary>The three hosts that use the master key; the website does not.</summary>
    public static TheoryData<string> KeyHosts => ["api", "backgroundJobs", "console"];

    private static readonly string Pins = new string('a', 64) + "," + new string('B', 64);

    private static Dictionary<string, object> Settings(string url = "", string pin = "", bool managed = false) => new()
    {
        ["plugin_sync_url"] = url, ["plugin_sync_api_cert_sha256"] = pin, ["secret_master_key_managed"] = managed
    };

    private static JsonElement RenderJson(string host, Dictionary<string, object> settings) =>
        JsonDocument.Parse(EppRenderer.RenderFile(Path.Combine("templates", host, "appsettings.json.epp"), settings))
            .RootElement;

    private static IEnumerable<string> BuildFiles() =>
        new[] { Path.Combine(RepositoryPaths.RepositoryRoot, "build", "puppet"), Path.Combine(RepositoryPaths.RepositoryRoot, "build", "Docker") }
            .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories));

    /// <summary>
    /// Regression guard: with the new settings off (today's deployments), each template renders byte for byte what it
    /// rendered before them, captured in <c>Golden/</c> from the templates as they were.
    /// </summary>
    [Theory]
    [MemberData(nameof(KeyHosts))]
    public void TodaysAppSettingsRenderIsUnchangedWithTheNewSettingsOff(string host)
    {
        var golden = File.ReadAllText(Path.Combine(RepositoryPaths.RepositoryRoot, "src", "Packaging.Tests", "Golden",
            $"appsettings.{host}.json"));

        Assert.Equal(golden, EppRenderer.RenderFile(Path.Combine("templates", host, "appsettings.json.epp"), Settings()));
    }

    /// <summary>T405: the flag is a Boolean parameter of the three key hosts' templates and renders the setting only when on.</summary>
    [Theory]
    [MemberData(nameof(KeyHosts))]
    public void TheManagedFlagIsRenderedForApiJobHostAndConsoleOnly(string host)
    {
        var template = Read(Path.Combine("templates", host, "appsettings.json.epp"));
        Assert.Equal("Boolean", EppRenderer.Parameters(template)["secret_master_key_managed"]);

        var on = RenderJson(host, Settings(managed: true));
        Assert.True(on.GetProperty("Secrets").GetProperty("MasterKeyManagedExternally").GetBoolean());
        Assert.False(RenderJson(host, Settings()).TryGetProperty("Secrets", out _));

        var others = Directory.EnumerateFiles(Path.Combine(PuppetRoot, "templates"), "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(PuppetRoot, f))
            .Where(f => File.ReadAllText(Path.Combine(PuppetRoot, f)).Contains("MasterKeyManagedExternally"))
            .OrderBy(f => f, StringComparer.Ordinal);
        Assert.Equal(KeyHosts.Select(h => Path.Combine("templates", h, "appsettings.json.epp")).OrderBy(f => f, StringComparer.Ordinal),
            others);
        Assert.DoesNotContain("secret_master_key_managed", Read(Path.Combine("manifests", "website.pp")));
    }

    /// <summary>T405: each start manifest takes the flag from FACTER_SECRET_MASTER_KEY_MANAGED; the website's does not.</summary>
    [Theory]
    [InlineData("api", true)]
    [InlineData("backgroundjobs", true)]
    [InlineData("console", true)]
    [InlineData("website", false)]
    public void TheManagedFlagComesFromItsFactOnTheKeyHostsOnly(string host, bool reads)
    {
        var start = File.ReadAllText(Path.Combine(RepositoryPaths.RepositoryRoot, "build", "puppet", host, "start.pp"));

        Assert.Equal(reads, start.Contains("facts['secret_master_key_managed']", StringComparison.Ordinal));
        if (reads)
            Assert.Equal(Regex.Matches(start, @"class \{ 'netrisk::").Count,
                Regex.Matches(start, @"secret_master_key_managed\s*=>").Count);
    }

    /// <summary>
    /// [R] The key reaches a process only as the mounted file: nothing under build/ sets or reads
    /// <c>NETRISK_SECRET_MASTER_KEY</c>, reads or echoes the key path, or declares a parameter that could carry the key;
    /// and with the flag on, no rendered file names the variable.
    /// </summary>
    [Fact]
    public void TheMasterKeyIsNeverRenderedOrEchoed()
    {
        var offenders = BuildFiles()
            .Where(f =>
            {
                var content = File.ReadAllText(f);
                return content.Contains("SECRET_MASTER_KEY=", StringComparison.Ordinal)
                       || content.Contains("NETRISK_SECRET_MASTER_KEY", StringComparison.Ordinal)
                       || content.Contains("master.key", StringComparison.Ordinal)
                       || Regex.IsMatch(content, @"\$secret_master_key\b(?!_managed)")
                       || Regex.IsMatch(content, @"facts\['secret_master_key'\]");
            })
            .Select(f => Path.GetRelativePath(RepositoryPaths.RepositoryRoot, f))
            .ToList();
        Assert.Empty(offenders);

        foreach (var host in KeyHosts)
        {
            var rendered = EppRenderer.RenderFile(Path.Combine("templates", host, "appsettings.json.epp"),
                Settings("https://netrisk-api:5443", Pins, managed: true));
            Assert.DoesNotContain("NETRISK_SECRET_MASTER_KEY", rendered);
            Assert.DoesNotContain("master.key", rendered);
        }

        Assert.DoesNotContain("SECRET_MASTER_KEY", Read(Path.Combine("templates", "env", "netrisk.env.epp")));
    }

    /// <summary>T400: the URL and the pin reach the job host's appsettings.json, and only it; empty means sync off.</summary>
    [Fact]
    public void PluginSyncUrlAndPinAreRenderedIntoTheJobHostOnly()
    {
        var both = RenderJson("backgroundJobs", Settings("https://netrisk-api:5443", Pins)).GetProperty("PluginSync");
        Assert.Equal("https://netrisk-api:5443", both.GetProperty("ApiUrl").GetString());
        Assert.Equal(Pins, both.GetProperty("ApiCertificateSha256").GetString());
        Assert.Equal(["ApiUrl", "ApiCertificateSha256"], both.EnumerateObject().Select(p => p.Name));

        var urlOnly = RenderJson("backgroundJobs", Settings("https://netrisk-api:5443")).GetProperty("PluginSync");
        Assert.False(urlOnly.TryGetProperty("ApiCertificateSha256", out _));

        Assert.False(RenderJson("backgroundJobs", Settings(pin: Pins)).TryGetProperty("PluginSync", out _));
        Assert.False(RenderJson("backgroundJobs", Settings()).TryGetProperty("PluginSync", out _));

        foreach (var host in new[] { "api", "console", "website" })
            Assert.DoesNotContain("PluginSync", Read(Path.Combine("templates", host, "appsettings.json.epp")));

        var start = File.ReadAllText(Path.Combine(RepositoryPaths.RepositoryRoot, "build", "puppet", "backgroundjobs", "start.pp"));
        Assert.Contains("$facts['plugin_sync_url']", start);
        Assert.Contains("$facts['plugin_sync_api_cert_sha256']", start);
    }

    /// <summary>
    /// [R] No plugin-sync credential anywhere under build/: the token is provisioned in the database (S57 Q1, A2), so no
    /// template, manifest or entrypoint carries one, and the manifest refuses a value that would break the JSON.
    /// </summary>
    [Fact]
    public void NoPluginSyncCredentialIsRenderedAnywhere()
    {
        var offenders = BuildFiles()
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"plugins_sync_token|PLUGIN_SYNC_TOKEN|plugin_sync_token|nrk_",
                RegexOptions.IgnoreCase))
            .Select(f => Path.GetRelativePath(RepositoryPaths.RepositoryRoot, f))
            .ToList();
        Assert.Empty(offenders);

        var manifest = Read(Path.Combine("manifests", "backgroundjobs.pp"));
        Assert.Contains("$plugin_sync_render", manifest);
        Assert.Contains("warning(", manifest);
    }
}
