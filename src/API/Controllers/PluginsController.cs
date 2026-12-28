using API.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Model.Plugins;
using Model.Services;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Plugins.Approval;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace API.Controllers;


[Authorize(Policy = "RequireValidUser")]
[ApiController]
[Route("[controller]")]
public class PluginsController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IPluginsService pluginsService,
    IUsersService usersService,
    IPluginApprovalService approvals)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    private IPluginsService PluginsService { get; } = pluginsService;

    /// <summary>The signed-in administrator, as the plugin approval records name them (S79 D2).</summary>
    private PluginApprovalActor Actor()
    {
        var user = GetUser();
        return new PluginApprovalActor(user.Value, string.IsNullOrEmpty(user.Login) ? user.Name : user.Login);
    }
    
    [HttpGet]
    [Route("")]
    public async Task<ActionResult<List<PluginInfo>>> List()
    {

        return await PluginsService.GetPluginsAsync();

    }
    
    [HttpGet]
    [Route("info")]
    public async Task<ActionResult<ServiceInformation>> GetInfo()
    {
        
        return await PluginsService.GetInfoAsync();

    }
    
    /// <summary>
    /// The plugins without a manifest, and whether <c>plugins_require_manifest</c> is on: what the setting would refuse
    /// before an administrator turns it on, or what it refused (S79 D2.9, T619).
    /// </summary>
    /// <remarks>It names what runs unapproved on the server, so it is an administrator's, and no API token reaches it.</remarks>
    [Authorize(Policy = "RequireAdminOnly")]
    [RequireApiScope]
    [HttpGet]
    [Route("without-manifest")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginsWithoutManifestView))]
    public async Task<ActionResult<PluginsWithoutManifestView>> WithoutManifest()
    {
        return Ok(await PluginsService.GetPluginsWithoutManifestAsync());
    }

    [Authorize(Policy = "RequireAdminOnly")]
    [HttpGet]
    [Route("reload")]
    public async Task<ActionResult<bool>> Reload()
    {
        await PluginsService.LoadPluginsAsync();
        return true;
    }
    
    [HttpGet]
    [Route("exists/{pluginName}")]
    public async Task<ActionResult<bool>> PluginExists(string pluginName)
    {
        return await PluginsService.PluginExistsAsync(pluginName);
    }
    
    [HttpGet]
    [Route("is_enabled/{pluginName}")]
    public async Task<ActionResult<bool>> PluginIsEnabled(string pluginName)
    {
        if(! await PluginsService.PluginExistsAsync(pluginName))
        {
            return NotFound();
        }
        
        return await PluginsService.PluginIsEnabledAsync(pluginName);
    }
    
    /// <summary>
    /// Installs a plugin package (.zip) uploaded from the administration screen: the archive is
    /// unpacked into the host's <c>Plugins/&lt;package&gt;</c> directory and the plugin surface is
    /// reloaded, so no redeploy is needed.
    /// </summary>
    /// <remarks>
    /// Administrator-only, and that is the whole access control: a plugin runs in the API process
    /// with the API's authority, so being able to upload one is being able to run code on the
    /// server. It is the same privilege as copying a DLL into the directory by hand, which is what
    /// this replaces. A newly installed plugin arrives disabled. A package with a manifest is not
    /// loaded at all until it is approved: the result carries its approval request (S79 D2.3), and
    /// no API token reaches this action (D2.12).
    /// </remarks>
    [Authorize(Policy = "RequireAdminOnly")]
    [RequireApiScope]
    [HttpPost]
    [Route("upload")]
    [RequestSizeLimit(PluginPackageInstaller.MaxPackageBytes)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginInstallResult))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(PluginInstallResult))]
    public async Task<ActionResult<PluginInstallResult>> Upload(IFormFile? file)
    {
        var user = GetUser();

        if (file == null || file.Length == 0)
        {
            Logger.Warning("User:{UserValue} attempted a plugin upload with no file", user.Value);
            return BadRequest(new PluginInstallResult
            {
                Success = false,
                Message = "No file was uploaded."
            });
        }

        Logger.Information("User:{UserValue} is uploading plugin package '{FileName}' ({Length} bytes)",
            user.Value, file.FileName, file.Length);

        await using var stream = file.OpenReadStream();

        var result = await PluginsService.InstallPluginPackageAsync(stream, file.FileName, Actor());

        if (!result.Success)
        {
            Logger.Warning("Plugin package '{FileName}' from user:{UserValue} was refused: {Message}",
                file.FileName, user.Value, result.Message);
            return BadRequest(result);
        }

        Logger.Information("User:{UserValue} installed plugin package {Package}", user.Value, result.PackageName);

        return Ok(result);
    }

    /// <summary>
    /// Removes an installed plugin and the directory it was installed from.
    /// </summary>
    /// <remarks>
    /// Administrator-only, and deliberately the same privilege as the upload it undoes: it deletes a
    /// directory under the server's plugins root. A plugin whose assembly the process still holds
    /// open cannot be deleted immediately; it is disabled and marked, the response says so through
    /// <c>RemovalPending</c>, and the files go on the next start. It records an approval event, a person's decision
    /// (S79 D2.2), so no API token reaches it.
    /// </remarks>
    [Authorize(Policy = "RequireAdminOnly")]
    [RequireApiScope]
    [HttpDelete]
    [Route("{pluginName}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginUninstallResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(PluginUninstallResult))]
    public async Task<ActionResult<PluginUninstallResult>> Uninstall(string pluginName)
    {
        var user = GetUser();

        if (!await PluginsService.PluginExistsAsync(pluginName))
        {
            Logger.Warning("User:{UserValue} tried to remove plugin {Plugin}, which is not installed",
                user.Value, pluginName);
            return NotFound();
        }

        Logger.Information("User:{UserValue} is removing plugin {Plugin}", user.Value, pluginName);

        var result = await PluginsService.UninstallPluginAsync(pluginName);

        if (!result.Success)
        {
            Logger.Warning("Removing plugin {Plugin} for user:{UserValue} failed: {Message}",
                pluginName, user.Value, result.Message);
            return BadRequest(result);
        }

        Logger.Information("User:{UserValue} removed plugin {Plugin} (removal pending: {Pending})",
            user.Value, pluginName, result.RemovalPending);

        // S79 D2.1: every live installation of a manifest plugin becomes Uninstalled; a legacy plugin has none.
        await approvals.MarkUninstalledAsync(pluginName, Actor());

        return Ok(result);
    }

    /// <summary>Switches a plugin on. It records an approval event (S79 D2.2), so no API token reaches it.</summary>
    [Authorize(Policy = "RequireAdminOnly")]
    [RequireApiScope]
    [HttpGet]
    [Route("enable/{pluginName}")]
    [API.Security.StateChangingGet("Enables a plugin: a GET that writes.")]
    public async Task<ActionResult> EnablePlugin(string pluginName)
    {
        if(! await PluginsService.PluginExistsAsync(pluginName))
        {
            return NotFound();
        }

        // S79 D2.12: a manifest plugin is switched on only while an installation of it is approved. This process may
        // still list one another API instance has just revoked; the database is the authority. A name this process
        // lists only as legacy copies keeps its switch while the manifest version of it waits for approval (D2.9).
        var listed = (await PluginsService.GetPluginsAsync()).Where(p => p.Name == pluginName).ToList();
        var legacyOnly = listed.Count > 0 && listed.All(p => p.PluginKey is null);
        var refusal = legacyOnly ? null : await approvals.GetEnableRefusalAsync(pluginName);
        if (refusal is not null)
        {
            Logger.Warning("Refused to enable plugin {Plugin}: {Refusal}", pluginName, refusal);
            return Conflict(new PluginApprovalError { Code = "not_approved", Message = refusal });
        }
        
        await PluginsService.SetPluginEnabledStatusAsync(pluginName, true);
        await approvals.RecordSwitchAsync(pluginName, true, Actor());
        
        return Ok();
    }
    
    /// <summary>Switches a plugin off. It records an approval event (S79 D2.2), so no API token reaches it.</summary>
    [Authorize(Policy = "RequireAdminOnly")]
    [RequireApiScope]
    [HttpGet]
    [Route("disable/{pluginName}")]
    [API.Security.StateChangingGet("Disables a plugin: a GET that writes.")]
    public async Task<ActionResult> DisablePlugin(string pluginName)
    {
        if(! await PluginsService.PluginExistsAsync(pluginName))
        {
            return NotFound();
        }
        
        await PluginsService.SetPluginEnabledStatusAsync(pluginName, false);
        await approvals.RecordSwitchAsync(pluginName, false, Actor());
        return Ok();
    }
    
}