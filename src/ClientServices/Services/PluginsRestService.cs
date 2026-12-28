using System.Net;
using System.Net.Http;
using ClientServices.Interfaces;
using DAL.Entities;
using Model.Exceptions;
using Model.Plugins;
using ReliableRestClient.Exceptions;
using RestSharp;

namespace ClientServices.Services;

public class PluginsRestService(
    IRestService restService,
    IAuthenticationService authenticationService)
    : RestServiceBase(restService),  IPluginsService
{
    public async Task<List<PluginInfo>> GetPluginsAsync()
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/Plugins");
        
        try
        {
            var response = await client.GetAsync<List<PluginInfo>>(request);

            if (response == null)
            {
                Logger.Error("Error getting plugins list");
                throw new RestException(500, "Error getting plugins list");
            }
            
            return response;
            
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error getting all plugins message: {Message}", ex.Message);
            throw new RestComunicationException("Error getting all plugins", ex);
        }
    }

    public async Task SetPluginEnabledAsync(string pluginName, bool enabled)
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest("/Plugins");
        
        if (enabled)
        {
            request = new RestRequest($"/Plugins/enable/{pluginName}");
        }
        else
        {
            request = new RestRequest($"/Plugins/disable/{pluginName}");
        }
        
        try
        {
            await client.GetAsync<bool>(request);
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error setting plugin status message: {Message}", ex.Message);
            throw new RestComunicationException("Error setting plugin status", ex);
        }
    }

    public async Task<PluginInstallResult> UploadPluginAsync(string filePath)
    {
        // reportErrorResponses: true, and Execute rather than Post, are both load-bearing. The
        // default client sets ThrowOnAnyError, which raises before the caller sees the response and
        // carries only "Request failed with status code 400" — and a refused package's whole value
        // to the operator is the server's sentence saying which rule it broke. A mutating client
        // because an upload is not a request to retry: the server may already have unpacked it.
        using var client = MutatingClient(reportErrorResponses: true);

        var request = new RestRequest("/Plugins/upload", Method.Post)
        {
            AlwaysMultipartFormData = true
        };

        // The API action parameter is named "file" (IFormFile? file), so the form field must match.
        request.AddFile("file", filePath);

        try
        {
            var response = await client.ExecutePostAsync<PluginInstallResult>(request);

            // A rejected package is a 400 carrying a PluginInstallResult. Reading the body before
            // looking at the status is what keeps that message from becoming "Bad Request".
            if (response.Data != null) return response.Data;

            if (response.StatusCode == HttpStatusCode.Unauthorized ||
                (response.ErrorException as HttpRequestException)?.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Nothing throws on this client, so the token has to be discarded here rather than
                // in a catch — otherwise an expired session leaves the client retrying with a dead
                // token and reporting an unexplained failure each time.
                authenticationService.DiscardAuthenticationToken();
                throw new RestComunicationException("Error uploading plugin",
                    new HttpRequestException("Unauthorized", null, HttpStatusCode.Unauthorized));
            }

            var detail = FirstNonEmpty(response.ErrorMessage, response.Content,
                $"The server answered {(int)response.StatusCode} {response.StatusCode}.");

            Logger.Error("Error uploading plugin: {Message}", detail);

            return new PluginInstallResult { Success = false, Message = detail };
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error uploading plugin message: {Message}", ex.Message);
            throw new RestComunicationException("Error uploading plugin", ex);
        }
    }

    public async Task<PluginUninstallResult> UninstallPluginAsync(string pluginName)
    {
        // Same client shape as the upload, and for the same reason: the server answers a refusal
        // with a PluginUninstallResult whose message is the only thing that tells the operator what
        // to do about it, and the default client would raise before that body was read. Mutating,
        // because a delete that answers 5xx may already have removed the directory.
        using var client = MutatingClient(reportErrorResponses: true);

        var request = new RestRequest($"/Plugins/{Uri.EscapeDataString(pluginName)}");

        try
        {
            var response = await client.ExecuteAsync<PluginUninstallResult>(request, Method.Delete);

            if (response.Data != null) return response.Data;

            if (response.StatusCode == HttpStatusCode.NotFound)
                return new PluginUninstallResult
                {
                    Success = false,
                    PluginName = pluginName,
                    Message = $"The server does not have a plugin named {pluginName} installed."
                };

            if (response.StatusCode == HttpStatusCode.Unauthorized ||
                (response.ErrorException as HttpRequestException)?.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
                throw new RestComunicationException("Error removing plugin",
                    new HttpRequestException("Unauthorized", null, HttpStatusCode.Unauthorized));
            }

            var detail = FirstNonEmpty(response.ErrorMessage, response.Content,
                $"The server answered {(int)response.StatusCode} {response.StatusCode}.");

            Logger.Error("Error removing plugin {Plugin}: {Message}", pluginName, detail);

            return new PluginUninstallResult { Success = false, PluginName = pluginName, Message = detail };
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error removing plugin message: {Message}", ex.Message);
            throw new RestComunicationException("Error removing plugin", ex);
        }
    }

    /// <summary>
    /// The first candidate that is not null, empty or whitespace.
    /// </summary>
    /// <remarks>
    /// A plain <c>??</c> chain is not enough here: RestSharp reports an empty <c>Content</c> as
    /// <c>""</c> rather than null, so <c>ErrorMessage ?? Content</c> on a bodiless 500 produces a
    /// message box with a title and nothing in it.
    /// </remarks>
    private static string FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? string.Empty;

    public async Task RequestPluginsReloadAsync()
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/Plugins/reload");
        
        try
        {
            var response = await client.GetAsync(request);

            if (response is not { IsSuccessful: true })
            {
                Logger.Error("Error reloading plugins ");
                throw new RestException(500, "Error reloading plugins");
            }
            
            
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error reloading plugins message: {Message}", ex.Message);
            throw new RestComunicationException("Error reloading all plugins", ex);
        }
    }

    public async Task<PluginsWithoutManifestView> GetPluginsWithoutManifestAsync()
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/Plugins/without-manifest");

        try
        {
            return await client.GetAsync<PluginsWithoutManifestView>(request)
                   ?? throw new RestException(500, "Error getting the plugins without a manifest");
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized) authenticationService.DiscardAuthenticationToken();
            Logger.Error("Error getting the plugins without a manifest: {Message}", ex.Message);
            throw new RestComunicationException("Error getting the plugins without a manifest", ex);
        }
    }

    public async Task<List<PluginApprovalRequestView>> GetPendingApprovalsAsync()
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/PluginApprovals/pending");

        try
        {
            return await client.GetAsync<List<PluginApprovalRequestView>>(request)
                   ?? throw new RestException(500, "Error getting the plugins waiting for approval");
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized) authenticationService.DiscardAuthenticationToken();
            Logger.Error("Error getting the plugins waiting for approval: {Message}", ex.Message);
            throw new RestComunicationException("Error getting the plugins waiting for approval", ex);
        }
    }

    public async Task<PluginApprovalProofResponse> BeginApprovalProofAsync(int installationId, PluginApprovalDecision decision)
    {
        var (challenge, error) = await CallAsync<PluginApprovalProofChallenge>(
            $"/PluginApprovals/{installationId}/decision/proof", decision);
        return new PluginApprovalProofResponse { Challenge = challenge, Error = error };
    }

    public Task<PluginApprovalResponse> DecideApprovalAsync(int installationId, PluginApprovalDecision decision) =>
        ApprovalCallAsync($"/PluginApprovals/{installationId}/decision", decision);

    public Task<PluginApprovalResponse> RejectApprovalAsync(int installationId) =>
        ApprovalCallAsync($"/PluginApprovals/{installationId}/reject", null);

    public Task<PluginApprovalResponse> RevokeApprovalAsync(int installationId, string capability) =>
        ApprovalCallAsync($"/PluginApprovals/{installationId}/revoke", new PluginRevokeRequest { Capability = capability });

    public Task<PluginApprovalResponse> VerifyApprovalAsync(int installationId) =>
        ApprovalCallAsync($"/PluginApprovals/{installationId}/verify", null);

    public Task<PluginGrantEventPage> GetApprovalHistoryAsync(string pluginKey, int page = 1, int pageSize = 50) =>
        ApprovalPageAsync<PluginGrantEventPage>(pluginKey, "history", "approval history", page, pageSize);

    public Task<PluginDataAccessPage> GetAccessLogAsync(string pluginKey, int page = 1, int pageSize = 50) =>
        ApprovalPageAsync<PluginDataAccessPage>(pluginKey, "access-log", "access log", page, pageSize);

    /// <summary>One page of a plugin's records at <paramref name="route"/>; <paramref name="what"/> names them in an error.</summary>
    private async Task<T> ApprovalPageAsync<T>(string pluginKey, string route, string what, int page, int pageSize)
        where T : class
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/PluginApprovals/{Uri.EscapeDataString(pluginKey)}/{route}");
        request.AddQueryParameter("page", page);
        request.AddQueryParameter("pageSize", pageSize);

        try
        {
            return await client.GetAsync<T>(request) ?? throw new RestException(500, $"Error getting the plugin's {what}");
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized) authenticationService.DiscardAuthenticationToken();
            Logger.Error("Error getting the {What} of {Plugin}: {Message}", what, pluginKey, ex.Message);
            throw new RestComunicationException($"Error getting the plugin's {what}", ex);
        }
    }

    public async Task<PluginUiCatalogView> GetUiCatalogAsync()
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/PluginExtensions/ui");
        ConnectorsRestService.AddUiCulture(request); // the server resolves the plugins' texts

        try
        {
            return await client.GetAsync<PluginUiCatalogView>(request)
                   ?? throw new RestException(500, "Error getting the plugins' windows");
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized) authenticationService.DiscardAuthenticationToken();
            Logger.Error("Error getting the plugins' windows: {Message}", ex.Message);
            throw new RestComunicationException("Error getting the plugins' windows", ex);
        }
    }

    public async Task<PluginQueryResponse> QueryPluginAsync(string pluginKey, string windowId, string sourceId,
        PluginQueryInput input, CancellationToken cancellationToken = default)
    {
        var path = $"/PluginExtensions/{Uri.EscapeDataString(pluginKey)}/windows/{Uri.EscapeDataString(windowId)}" +
                   $"/sources/{Uri.EscapeDataString(sourceId)}/query";
        var (result, error) = await CallAsync<PluginQueryResultView>(path, input, ConnectorsRestService.AddUiCulture, cancellationToken);

        return result is not null
            ? new PluginQueryResponse { Result = result }
            : new PluginQueryResponse { Error = new PluginQueryError { Code = error!.Code, Message = error.Message } };
    }

    private async Task<PluginApprovalResponse> ApprovalCallAsync(string path, object? body)
    {
        var (result, error) = await CallAsync<PluginApprovalResult>(path, body);
        return new PluginApprovalResponse { Result = result, Error = error };
    }

    /// <summary>
    /// One approval action or plugin query. Same client shape as the upload, for the same reason: a refusal (403, 404,
    /// 409, 422, 429) carries a code and a sentence the caller acts on, and the default client would raise before it was
    /// read. Mutating, because a decision is never retried, and neither is a query: each try is audited and counted.
    /// </summary>
    private async Task<(T? Result, PluginApprovalError? Error)> CallAsync<T>(string path, object? body,
        Action<RestRequest>? prepare = null, CancellationToken cancellationToken = default) where T : class
    {
        using var client = MutatingClient(reportErrorResponses: true);
        var request = new RestRequest(path, Method.Post);
        if (body is not null) request.AddJsonBody(body);
        prepare?.Invoke(request);

        try
        {
            var response = await client.ExecuteAsync<T>(request, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (response.IsSuccessful && response.Data is not null) return (response.Data, null);

            if (response.StatusCode == HttpStatusCode.Unauthorized ||
                (response.ErrorException as HttpRequestException)?.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
                throw new RestComunicationException("Error calling " + path,
                    new HttpRequestException("Unauthorized", null, HttpStatusCode.Unauthorized));
            }

            var error = ReadError(response.Content) ?? new PluginApprovalError
            {
                Code = ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture),
                Message = FirstNonEmpty(response.Content, response.ErrorMessage,
                    $"The server answered {(int)response.StatusCode} {response.StatusCode}.")
            };

            Logger.Error("Plugin call {Path} refused: {Code} {Message}", path, error.Code, error.Message);
            return (null, error);
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized) authenticationService.DiscardAuthenticationToken();
            Logger.Error("Error calling {Path}: {Message}", path, ex.Message);
            throw new RestComunicationException("Error calling " + path, ex);
        }
    }

    /// <summary>The server's refusal body, or null when the body is not one.</summary>
    private static PluginApprovalError? ReadError(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;

        try
        {
            var error = System.Text.Json.JsonSerializer.Deserialize<PluginApprovalError>(content,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            return string.IsNullOrWhiteSpace(error?.Code) || string.IsNullOrWhiteSpace(error.Message) ? null : error;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}