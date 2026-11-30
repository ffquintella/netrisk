using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Model.Plugins;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using Xunit;

namespace API.Tests.APITests;

/// <summary>T396 (S57 Q1): the endpoint contract of <c>GET /plugins/sync/manifest</c> and <c>/packages/{digest}</c>.</summary>
[TestSubject(typeof(PluginSyncController))]
public class PluginSyncControllerTest : BaseControllerTest, IDisposable
{
    private static readonly string Digest = new('A', 64);

    private readonly IPluginSyncCatalog _catalog = Substitute.For<IPluginSyncCatalog>();
    private readonly IApiTokensService _tokens = Substitute.For<IApiTokensService>();
    private readonly string _pluginDirectory = Directory.CreateTempSubdirectory("nr-sync-api-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_pluginDirectory, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private static PluginSyncManifest Manifest(string digest) => new()
    {
        GeneratedAtUtc = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc),
        ServerVersion = "2.51.1",
        ManifestDigest = digest,
        Packages = [new PluginSyncPackage { PackageDigest = new string('B', 64), AssemblyName = "XPlugin.dll" }]
    };

    private PluginSyncController Controller(IPluginSyncCatalog? catalog = null, ClaimsPrincipal? user = null,
        string? ifNoneMatch = null)
    {
        var controller = ResolveController<PluginSyncController>(s =>
        {
            s.AddSingleton(catalog ?? _catalog);
            s.AddSingleton(_tokens);
        });

        var http = new DefaultHttpContext { User = user ?? new ClaimsPrincipal(new ClaimsIdentity("Bearer")) };
        if (ifNoneMatch is not null) http.Request.Headers.IfNoneMatch = ifNoneMatch;
        http.Response.Body = new MemoryStream();
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static ClaimsPrincipal Token(int tokenId) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.Name, "svc-netrisk-jobs"),
        new Claim(ApiTokenAuthenticationHandler.TokenIdClaimType, tokenId.ToString()),
        new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, Model.Findings.ApiTokenScopes.PluginsSync)
    ], ApiTokenAuthenticationHandler.SchemeName));

    // --- status (T401) ------------------------------------------------------------------------------------------------

    /// <summary>An administrator gets every receiver's row as the store holds it; nothing in a row is a secret.</summary>
    [Fact]
    public async Task StatusReturnsEveryHostsRow()
    {
        var store = Substitute.For<IPluginSyncStatusStore>();
        store.ListAsync(Arg.Any<CancellationToken>()).Returns(new List<PluginSyncStatus>
        {
            new() { HostId = "backgroundjobs", Outcome = PluginSyncOutcomes.Synced, CredentialKeyId = "0123456789abcdef" },
            new() { HostId = "jobs-2", Outcome = PluginSyncOutcomes.Failed, LastError = "credential refused (401)" }
        });
        var controller = ResolveController<PluginSyncController>(s =>
        {
            s.AddSingleton(_catalog);
            s.AddSingleton(_tokens);
            s.AddSingleton(store);
        });

        var result = await controller.Status(CancellationToken.None);

        var rows = Assert.IsType<List<PluginSyncStatus>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(["backgroundjobs", "jobs-2"], rows.Select(r => r.HostId));
    }

    [Fact]
    public async Task StatusIsAnEmptyListWhenNoReceiverHasReported()
    {
        var result = await Controller().Status(CancellationToken.None);

        Assert.Empty(Assert.IsType<List<PluginSyncStatus>>(Assert.IsType<OkObjectResult>(result.Result).Value));
    }

    // --- manifest ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ManifestCarriesAnETag()
    {
        _catalog.GetManifestAsync(Arg.Any<CancellationToken>()).Returns(Manifest(Digest));
        var controller = Controller();

        var result = await controller.Manifest(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var manifest = Assert.IsType<PluginSyncManifest>(ok.Value);
        Assert.Equal(Digest, manifest.ManifestDigest);
        Assert.Single(manifest.Packages);
        Assert.Null(manifest.CredentialExpiresAtUtc);
        Assert.Equal($"\"sha256:{Digest}\"", controller.Response.Headers.ETag.ToString());
    }

    [Theory]
    [InlineData("\"sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"")]
    [InlineData("W/\"sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"")]
    [InlineData("\"sha256:0000\", \"sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"")]
    [InlineData("*")]
    public async Task MatchingIfNoneMatchIs304(string ifNoneMatch)
    {
        _catalog.GetManifestAsync(Arg.Any<CancellationToken>()).Returns(Manifest(Digest));
        var controller = Controller(ifNoneMatch: ifNoneMatch);

        var result = await controller.Manifest(CancellationToken.None);

        Assert.Equal(StatusCodes.Status304NotModified, Assert.IsType<StatusCodeResult>(result).StatusCode);
        Assert.Equal($"\"sha256:{Digest}\"", controller.Response.Headers.ETag.ToString());
    }

    /// <summary>A receiver that sends back the ETag it was given gets a 304 until the catalogue changes.</summary>
    [Fact]
    public async Task ARepeatWithTheServedETagIs304UntilTheCatalogueChanges()
    {
        _catalog.GetManifestAsync(Arg.Any<CancellationToken>()).Returns(Manifest(Digest));
        var first = Controller();
        await first.Manifest(CancellationToken.None);
        var served = first.Response.Headers.ETag.ToString();

        var repeat = await Controller(ifNoneMatch: served).Manifest(CancellationToken.None);

        _catalog.GetManifestAsync(Arg.Any<CancellationToken>()).Returns(Manifest(new string('C', 64)));
        var changed = await Controller(ifNoneMatch: served).Manifest(CancellationToken.None);

        Assert.Equal(StatusCodes.Status304NotModified, Assert.IsType<StatusCodeResult>(repeat).StatusCode);
        Assert.Equal(new string('C', 64), Assert.IsType<PluginSyncManifest>(Assert.IsType<OkObjectResult>(changed).Value).ManifestDigest);
    }

    [Theory]
    [InlineData("\"sha256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB\"")]
    [InlineData("\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"")]
    [InlineData("not an etag")]
    public async Task ADifferentOrMalformedIfNoneMatchGetsTheManifest(string ifNoneMatch)
    {
        _catalog.GetManifestAsync(Arg.Any<CancellationToken>()).Returns(Manifest(Digest));

        var result = await Controller(ifNoneMatch: ifNoneMatch).Manifest(CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
    }

    /// <summary>The calling token's own expiry, read from its row, so the receiver can warn before it lapses (S57 Q2).</summary>
    [Fact]
    public async Task ManifestCarriesTheCallingTokensExpiry()
    {
        var expires = new DateTime(2027, 5, 26, 0, 0, 0, DateTimeKind.Utc);
        var shared = Manifest(Digest);
        _catalog.GetManifestAsync(Arg.Any<CancellationToken>()).Returns(shared);
        _tokens.GetTokenAsync(7).Returns(new ApiToken { Id = 7, ExpiresAt = expires, KeyId = "k", Name = "n", SecretHash = "h" });

        var manifest = (PluginSyncManifest)((OkObjectResult)await Controller(user: Token(7)).Manifest(CancellationToken.None)).Value!;

        Assert.Equal(expires, manifest.CredentialExpiresAtUtc);
        Assert.Equal(shared.ManifestDigest, manifest.ManifestDigest);
        Assert.Same(shared.Packages, manifest.Packages);
        Assert.Null(shared.CredentialExpiresAtUtc);
    }

    [Fact]
    public async Task AnUnreadableTokenRowLeavesTheExpiryEmpty()
    {
        _catalog.GetManifestAsync(Arg.Any<CancellationToken>()).Returns(Manifest(Digest));
        _tokens.GetTokenAsync(9).ThrowsAsync(new Model.Exceptions.DataNotFoundException("ApiToken", "9"));

        var manifest = (PluginSyncManifest)((OkObjectResult)await Controller(user: Token(9)).Manifest(CancellationToken.None)).Value!;

        Assert.Null(manifest.CredentialExpiresAtUtc);
    }

    // --- packages ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("..%2F..%2Fetc%2Fpasswd")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("GAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task MalformedDigestIs400(string digest)
    {
        var result = await Controller().Package(digest, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        await _catalog.DidNotReceiveWithAnyArgs().FindPackageAsync(default, default);
    }

    [Fact]
    public async Task UnknownDigestIs404()
    {
        _catalog.FindPackageAsync(Digest, Arg.Any<CancellationToken>()).Returns((PluginSyncPackageSource?)null);

        var result = await Controller().Package(Digest, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    /// <summary>
    /// Through the real catalogue: the 200 is <c>application/zip</c> and holds exactly the files the manifest lists, with
    /// their bytes; a dot-file in the directory is not among them.
    /// </summary>
    [Fact]
    public async Task PackageHoldsExactlyTheListedFiles()
    {
        File.WriteAllBytes(Path.Combine(_pluginDirectory, "XPlugin.dll"), RandomNumberGenerator.GetBytes(20_000));
        File.WriteAllText(Path.Combine(_pluginDirectory, "XPlugin.deps.json"), "{}");
        Directory.CreateDirectory(Path.Combine(_pluginDirectory, "runtimes"));
        File.WriteAllBytes(Path.Combine(_pluginDirectory, "runtimes", "native.so"), RandomNumberGenerator.GetBytes(300));
        File.WriteAllText(Path.Combine(_pluginDirectory, ".hidden"), "x");

        var plugins = Substitute.For<IPluginsService>();
        plugins.IsInitialized().Returns(true);
        plugins.CatalogueGeneration.Returns(1);
        plugins.GetLoadedDirectories().Returns([
            new LoadedPluginDirectory(_pluginDirectory, "XPlugin.dll", [new LoadedPluginIdentity("X", "1.0.0")], false, null)
        ]);
        var catalog = new PluginSyncCatalog(new LoggerConfiguration().CreateLogger(), plugins);
        var listed = Assert.Single((await catalog.GetManifestAsync()).Packages);

        var controller = Controller(catalog);
        var result = await controller.Package(listed.PackageDigest.ToLowerInvariant(), CancellationToken.None);
        await result.ExecuteResultAsync(new ActionContext(controller.HttpContext, new RouteData(), new ActionDescriptor()));

        Assert.Equal(StatusCodes.Status200OK, controller.Response.StatusCode);
        Assert.Equal("application/zip", controller.Response.ContentType);

        var body = (MemoryStream)controller.Response.Body;
        using var archive = new ZipArchive(new MemoryStream(body.ToArray()), ZipArchiveMode.Read);
        Assert.Equal(["XPlugin.deps.json", "XPlugin.dll", "runtimes/native.so"],
            archive.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(listed.Files.Select(f => f.Path), archive.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal));

        foreach (var entry in archive.Entries)
        {
            using var content = new MemoryStream();
            await using (var read = entry.Open()) await read.CopyToAsync(content);
            Assert.Equal(listed.Files.Single(f => f.Path == entry.FullName).Sha256,
                Convert.ToHexString(SHA256.HashData(content.ToArray())));
        }
    }

    /// <summary>A package whose files changed after the headers went out is cut off, never completed with other bytes.</summary>
    [Fact]
    public async Task APackageThatChangesWhileStreamingAbortsTheResponse()
    {
        var source = new PluginSyncPackageSource(new PluginSyncPackage { PackageDigest = Digest }, _pluginDirectory);
        _catalog.FindPackageAsync(Digest, Arg.Any<CancellationToken>()).Returns(source);
        _catalog.WritePackageAsync(source, Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await call.Arg<Stream>().WriteAsync(new byte[] { 1, 2, 3 });
                throw new PluginSyncPackageUnavailableException("changed");
            });

        var aborted = false;
        var controller = Controller();
        controller.HttpContext.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestLifetimeFeature>(
            new AbortRecorder(() => aborted = true));

        var result = await controller.Package(Digest, CancellationToken.None);
        await result.ExecuteResultAsync(new ActionContext(controller.HttpContext, new RouteData(), new ActionDescriptor()));

        Assert.True(aborted);
    }

    private sealed class AbortRecorder(Action onAbort) : Microsoft.AspNetCore.Http.Features.IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; }
        public void Abort() => onAbort();
    }
}
