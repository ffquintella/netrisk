using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using API.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Model.Entities;
using Model.Findings;
using ServerServices.Systemic;

namespace API.Controllers.Systemic;

/// <summary>
/// T691 (S82 D7): <c>POST /Systemic/v1/Batch</c>, up to 200 by-external <c>PUT</c>s and <c>PATCH</c>es of entities and
/// hosts, run in order through the single routes' own service methods. It declares the union of those four routes: both
/// write scopes as two attributes (an AND for S77's confinement) and the entity and host permissions.
/// </summary>
[Route("Systemic/v1/Batch")]
[PermissionAuthorize("asset")]
[PermissionAuthorize("hosts")]
[RequireApiScope(ApiTokenScopes.EntitiesWrite)]
public sealed class SystemicBatchController(ISystemicBatchService batch, IAuthorizationService authorization)
    : SystemicControllerBase
{
    [HttpPost]
    [PermissionAuthorize(EntityPermissions.Manage)]
    [PermissionAuthorize(SystemicHostsController.HostsCreate)]
    [RequireApiScope(ApiTokenScopes.HostsWrite)]
    [RequestSizeLimit(SystemicBatchService.MaxBodyBytes)]
    public Task<IActionResult> Run() =>
        Answer(async () =>
        {
            // The single routes bind [FromBody], which refuses any other media type: a form post cannot reach this either.
            if (!Request.HasJsonContentType())
                throw new SystemicRequestException(415, "unsupported_media_type",
                    "The body must be sent as application/json. Nothing was written.");
            var envelope = await ReadEnvelopeAsync();
            var caller = new SystemicBatchCaller(ActorUserId(), await PermittedAsync(),
                SystemicHostsController.MayReadFindings(User), SystemicEntitiesController.MayMove(User));
            return Ok(await batch.RunAsync(envelope, caller, HttpContext.RequestAborted));
        });

    /// <summary>
    /// The body, at most <see cref="SystemicBatchService.MaxBodyBytes"/>, read here rather than bound so that a body over
    /// it is 413 <c>batch_too_large</c> and one that is not JSON is 400 <c>invalid_body</c>, in this API's own shape.
    /// </summary>
    private async Task<JsonElement> ReadEnvelopeAsync()
    {
        if (Request.ContentLength > SystemicBatchService.MaxBodyBytes) throw TooLarge();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        try
        {
            int read;
            while ((read = await Request.Body.ReadAsync(chunk, HttpContext.RequestAborted)) > 0)
            {
                if (buffer.Length + read > SystemicBatchService.MaxBodyBytes) throw TooLarge();
                buffer.Write(chunk, 0, read);
            }
        }
        catch (BadHttpRequestException tooLarge) when (tooLarge.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw TooLarge();
        }

        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray());
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw SystemicRequestException.InvalidBody("The body is not valid JSON. Nothing was written.");
        }
    }

    private static SystemicRequestException TooLarge() =>
        new(StatusCodes.Status413PayloadTooLarge, "batch_too_large",
            $"A batch body is at most {SystemicBatchService.MaxBodyBytes / (1024 * 1024)} MiB. Split it. Nothing was written.");

    /// <summary>
    /// The operations whose single route would admit this caller: every scope attribute it declares admits the token
    /// (<see cref="RequireApiScopeAttribute.Admits"/>), and the permission handler grants every permission it declares.
    /// </summary>
    private async Task<IReadOnlySet<SystemicBatchOp>> PermittedAsync()
    {
        var permitted = new HashSet<SystemicBatchOp>();
        foreach (var op in Enum.GetValues<SystemicBatchOp>())
        {
            if (!SystemicBatchAuthorization.Scopes(op).All(declared => declared.Admits(User))) continue;
            var requirements = SystemicBatchAuthorization.Permissions(op).Select(p => new PermissionRequirement(p)).ToList();
            if ((await authorization.AuthorizeAsync(User, null, requirements)).Succeeded) permitted.Add(op);
        }
        return permitted;
    }
}

/// <summary>
/// What each batch operation needs, read from the single route it stands for: its scope and permission attributes, on
/// the action and its controller. Nothing is listed twice, so a single route's declarations move its batch item too.
/// </summary>
public static class SystemicBatchAuthorization
{
    public static readonly IReadOnlyDictionary<SystemicBatchOp, MethodInfo> SingleRoutes =
        new Dictionary<SystemicBatchOp, MethodInfo>
        {
            [SystemicBatchOp.PutEntity] = typeof(SystemicEntitiesController).GetMethod(nameof(SystemicEntitiesController.UpsertByExternal))!,
            [SystemicBatchOp.PatchEntity] = typeof(SystemicEntitiesController).GetMethod(nameof(SystemicEntitiesController.Update))!,
            [SystemicBatchOp.PutHost] = typeof(SystemicHostsController).GetMethod(nameof(SystemicHostsController.UpsertByExternal))!,
            [SystemicBatchOp.PatchHost] = typeof(SystemicHostsController).GetMethod(nameof(SystemicHostsController.Update))!
        };

    /// <summary>The scope declarations of <paramref name="op"/>'s single route, each of which a token must satisfy.</summary>
    public static IReadOnlyList<RequireApiScopeAttribute> Scopes(SystemicBatchOp op) =>
        Declared<RequireApiScopeAttribute>(SingleRoutes[op]);

    /// <summary>The permissions of <paramref name="op"/>'s single route, all of which the caller must hold.</summary>
    public static IReadOnlyList<string> Permissions(SystemicBatchOp op) =>
        Declared<PermissionAuthorizeAttribute>(SingleRoutes[op]).Select(p => p.Permission).Distinct(StringComparer.Ordinal)
            .ToList();

    private static List<T> Declared<T>(MethodInfo action) where T : Attribute =>
        action.DeclaringType!.GetCustomAttributes<T>(inherit: true).Concat(action.GetCustomAttributes<T>(inherit: true)).ToList();
}
