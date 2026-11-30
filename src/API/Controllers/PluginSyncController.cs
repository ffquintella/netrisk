using API.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Model.Findings;
using Model.Plugins;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// Plugin sync (T396, S57 Q1): the background-job host fetches the catalogue of plugins this API loaded, then each
/// package by its content digest. Separate from <see cref="PluginsController"/> because its authorization differs: no
/// administrator requirement, gated by the <c>plugins_sync</c> permission, the <c>plugins:sync</c> scope and the optional
/// <c>PluginSync:AllowedClientCidrs</c> filter, all declared per action.
/// </summary>
[ApiController]
[Route("plugins/sync")]
public class PluginSyncController(ILogger logger, IPluginSyncCatalog catalog, IApiTokensService tokens,
    IPluginSyncStatusStore statuses) : ControllerBase
{
    /// <summary>The catalogue, with <c>ETag: "sha256:&lt;manifestDigest&gt;"</c>; 304 when <c>If-None-Match</c> matches.</summary>
    [HttpGet("manifest")]
    [PermissionAuthorize(PluginSyncPermissions.Sync)]
    [RequireApiScope(ApiTokenScopes.PluginsSync)]
    [RequirePluginSyncClientAddress]
    [ProducesResponseType<PluginSyncManifest>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    public async Task<IActionResult> Manifest(CancellationToken ct)
    {
        var manifest = await catalog.GetManifestAsync(ct);
        var etag = PluginSyncDigest.ETag(manifest.ManifestDigest);

        Response.Headers.ETag = etag;
        if (IfNoneMatchMatches(etag)) return StatusCode(StatusCodes.Status304NotModified);

        // A copy: the catalogue's instance is shared, and the expiry belongs to this caller.
        return Ok(new PluginSyncManifest
        {
            SchemaVersion = manifest.SchemaVersion,
            GeneratedAtUtc = manifest.GeneratedAtUtc,
            ServerVersion = manifest.ServerVersion,
            CredentialExpiresAtUtc = await CallerTokenExpiryAsync(),
            ManifestDigest = manifest.ManifestDigest,
            Packages = manifest.Packages
        });
    }

    /// <summary>
    /// The zip of exactly the files the manifest lists for <paramref name="packageDigest"/>. The digest is only a key into
    /// the in-memory catalogue: no part of it reaches the filesystem.
    /// </summary>
    [HttpGet("packages/{packageDigest}")]
    [PermissionAuthorize(PluginSyncPermissions.Sync)]
    [RequireApiScope(ApiTokenScopes.PluginsSync)]
    [RequirePluginSyncClientAddress]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Package(string packageDigest, CancellationToken ct)
    {
        if (!PluginSyncDigest.IsDigest(packageDigest))
            return BadRequest(new { error = "invalid_digest", message = "A package digest is 64 hex characters." });

        var source = await catalog.FindPackageAsync(packageDigest, ct);
        if (source is null) return NotFound();

        return new PackageResult(catalog, source, logger);
    }

    /// <summary>
    /// Every receiver's last status row (T401, S57 Q6), for an administrator. Not a sync action: it declares no
    /// <c>plugins:sync</c> scope, so the sync token is refused here (T406), and the bare scope filter closes it to every
    /// API token, as <see cref="ApiTokensController"/> is. The rows hold no secret.
    /// </summary>
    [HttpGet("status")]
    [Authorize(Policy = "RequireAdminOnly")]
    [RequireApiScope]
    [ProducesResponseType<List<PluginSyncStatus>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<PluginSyncStatus>>> Status(CancellationToken ct) =>
        Ok(await statuses.ListAsync(ct));

    /// <summary>Weak comparison (RFC 9110 §13.1.2), as <c>If-None-Match</c> requires; <c>*</c> matches.</summary>
    private bool IfNoneMatchMatches(string etag)
    {
        var current = new EntityTagHeaderValue(etag);
        var presented = Request.GetTypedHeaders().IfNoneMatch;

        return presented.Any(t => t.Equals(EntityTagHeaderValue.Any) || t.Compare(current, useStrongComparison: false));
    }

    /// <summary>The calling API token's expiry, or null for a person or a token whose row cannot be read.</summary>
    private async Task<DateTime?> CallerTokenExpiryAsync()
    {
        var claim = User.FindFirst(ApiTokenAuthenticationHandler.TokenIdClaimType)?.Value;
        if (!int.TryParse(claim, out var tokenId)) return null;

        try
        {
            return (await tokens.GetTokenAsync(tokenId)).ExpiresAt;
        }
        catch (Exception ex)
        {
            logger.Warning("Could not read the expiry of API token {TokenId} for the plugin sync manifest: {Message}",
                tokenId, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Streams the package straight into the response. A failure after the first byte cannot become a status code, so the
    /// connection is aborted: the receiver sees a failed download, never a complete-looking archive with other bytes.
    /// </summary>
    private sealed class PackageResult(IPluginSyncCatalog catalog, PluginSyncPackageSource source, ILogger logger)
        : IActionResult
    {
        public async Task ExecuteResultAsync(ActionContext context)
        {
            var http = context.HttpContext;
            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.ContentType = "application/zip";
            http.Response.Headers.ContentDisposition = $"attachment; filename=\"{source.Package.PackageDigest}.zip\"";

            try
            {
                await catalog.WritePackageAsync(source, http.Response.Body, http.RequestAborted);
            }
            catch (PluginSyncPackageUnavailableException ex)
            {
                logger.Warning("Aborted the plugin sync package {Digest}: {Message}",
                    source.Package.PackageDigest[..12], ex.Message);
                http.Abort();
            }
        }
    }
}
