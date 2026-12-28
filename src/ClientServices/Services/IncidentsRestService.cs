using System.Text.Json;
using ClientServices.Interfaces;
using DAL.Entities;
using Model.DTO;
using Model.Exceptions;
using RestSharp;

namespace ClientServices.Services;

public class IncidentsRestService(IRestService restService) : RestServiceBase(restService), IIncidentsService
{
    
    public async Task<List<Incident>> GetAllAsync()
    {
        using var client = RestService.GetReliableClient();
        
        var request = new RestRequest($"/Incidents");
        try
        {
            var response = await client.GetAsync<List<Incident>>(request);

            if (response == null)
            {
                Logger.Error("Error listing incidents");
                throw new InvalidHttpRequestException("Error listing incidents", "/Incidents", "GET");
            }
            
            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error listing incidents message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing incidents", ex);
        }
    }

    public async Task<List<FileListing>> GetAttachmentsAsync(int incidentId)
    {
        using var client = RestService.GetReliableClient();
        
        var request = new RestRequest($"/Incidents/{incidentId}/Attachments");
        try
        {
            var response = await client.GetAsync<List<FileListing>>(request);

            if (response == null)
            {
                Logger.Error("Error listing incidents attachments");
                throw new InvalidHttpRequestException("Error listing incidents attachments", $"/Incidents/{incidentId}/Attachments", "GET");
            }
            
            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error listing incidents attachments message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing incidents attachments", ex);
        }
    }

    public async Task<List<int>> GetIncidentResponsPlanIdsByIdAsync(int id)
    {
        using var client = RestService.GetReliableClient();
        
        var request = new RestRequest($"/Incidents/{id}/IncidentResponsePlans");
        
        
        try
        {
            var response = await client.GetAsync<List<int>>(request);

            if (response == null)
            {
                Logger.Error("Error listing incidents response plans associated to incident");
                throw new InvalidHttpRequestException("Error listing incidents response plans associated to incident", $"/Incidents/{id}/IncidentResponsePlans", "GET");
            }
            
            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error listing incidents response plans associated to incident message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing incidents response plans associated to incident", ex);
        }
    }
    
    public async Task AssociateIncidentResponsPlanIdsByIdAsync(int id, List<int> ids){
        using var client = MutatingClient();
        
        var request = new RestRequest($"/Incidents/{id}/IncidentResponsePlans");
        try
        {
            request.AddJsonBody(ids);
            
            var response = await client.PostAsync(request);

            if (response.StatusCode != System.Net.HttpStatusCode.OK)
            {
                Logger.Error("Error associating incidents response plans to incident");
                throw new InvalidHttpRequestException("Error associating incidents response plans to incident", $"/Incidents/{id}/IncidentResponsePlans", "POST");
            }
            
            return ;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error associating incidents response plans to incident message:{Message}", ex.Message);
            throw new RestComunicationException("Error associating incidents response plans to incident", ex);
        }
    }

    public async Task<int> GetNextSequenceAsync(int year = -1)
    {
        using var client = RestService.GetReliableClient();
        
        var request = new RestRequest($"/Incidents/NextSequence");
        
        request.AddQueryParameter("year", year.ToString());
        
        try
        {
            var response = await client.GetAsync<int>(request);
            
            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting next sequence message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting next sequence", ex);
        }
    }

    public async Task<Incident> CreateAsync(Incident incident)
    {
        using var client = MutatingClient();
        
        var request = new RestRequest($"/Incidents");

        request.AddJsonBody(incident);
        
        try
        {
            var response = await client.PostAsync<Incident>(request);
            
            if(response == null) 
            {
                Logger.Error("Error creating incident");
                throw new InvalidHttpRequestException("Error creating incident", "/Incidents", "POST");
            }
            
            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error creating incident message:{Message}", ex.Message);
            throw new RestComunicationException("Error creating incident", ex);
        }
    }

    public async Task<IncidentTimelineEntryDto> AddTimelineEntryAsync(int incidentId, string text)
    {
        using var client = MutatingClient();

        var request = new RestRequest($"/Incidents/{incidentId}/Timeline");
        request.AddJsonBody(new NewIncidentTimelineEntryDto { Text = text });

        try
        {
            var response = await client.PostAsync<IncidentTimelineEntryDto>(request);

            if (response == null)
            {
                Logger.Error("Error adding an incident timeline entry");
                throw new InvalidHttpRequestException("Error adding an incident timeline entry",
                    $"/Incidents/{incidentId}/Timeline", "POST");
            }

            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error adding an incident timeline entry message:{Message}", ex.Message);
            throw new RestComunicationException("Error adding an incident timeline entry", ex);
        }
    }

    public async Task<List<IncidentTimelineEntryDto>> GetTimelineAsync(int incidentId)
    {
        using var client = RestService.GetReliableClient();

        var route = $"/Incidents/{incidentId}/Timeline";
        try
        {
            return await client.GetAsync<List<IncidentTimelineEntryDto>>(new RestRequest(route))
                   ?? throw new InvalidHttpRequestException("Error listing an incident timeline", route, "GET");
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error listing an incident timeline message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing an incident timeline", ex);
        }
    }

    public async Task<IncidentTimelineEntryDto> UpdateTimelineEntryAsync(int incidentId, int entryId, string text)
    {
        const string failure = "Error updating an incident timeline entry";
        var route = $"/Incidents/{incidentId}/Timeline/{entryId}";
        var response = await SendTimelineEntryAsync(
            new RestRequest(route, Method.Put).AddJsonBody(new NewIncidentTimelineEntryDto { Text = text }), route, failure);

        return (string.IsNullOrWhiteSpace(response.Content)
                   ? null
                   : JsonSerializer.Deserialize<IncidentTimelineEntryDto>(response.Content, TimelineJson))
               ?? throw new InvalidHttpRequestException(failure, route, "PUT");
    }

    public async Task DeleteTimelineEntryAsync(int incidentId, int entryId)
    {
        var route = $"/Incidents/{incidentId}/Timeline/{entryId}";
        await SendTimelineEntryAsync(new RestRequest(route, Method.Delete), route, "Error deleting an incident timeline entry");
    }

    private static readonly JsonSerializerOptions TimelineJson = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// T662 (S80): one write on one entry, sent once, on the client that reports error responses: a refusal keeps its status (403
    /// for an entry someone else wrote), and a missing entry or incident is a DataNotFoundException.
    /// </summary>
    private async Task<RestResponse> SendTimelineEntryAsync(RestRequest request, string route, string failure)
    {
        using var client = MutatingClient(reportErrorResponses: true);
        var method = request.Method.ToString().ToUpperInvariant();

        RestResponse response;
        try
        {
            response = await client.ExecuteAsync(request);
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("{Method} {Route} failed: {Error}", method, route, ex.GetType().Name);
            throw new RestComunicationException(failure, ex);
        }

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new DataNotFoundException("incident_timeline", route);

        ThrowIfRefused(response, route, method, failure);
        return response;
    }

    public async Task<Incident> UpdateAsync(Incident incident)
    {
        using var client = MutatingClient();
        
        var request = new RestRequest($"/Incidents/{incident.Id}");

        request.AddJsonBody(incident);
        
        try
        {
            var response = await client.PutAsync<Incident>(request);
            
            if(response == null) 
            {
                Logger.Error("Error updating incident");
                throw new InvalidHttpRequestException("Error updating incident", $"/Incidents/{incident.Id}", "PUT");
            }
            
            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error updating incident message:{Message}", ex.Message);
            throw new RestComunicationException("Error updating incident", ex);
        }
    }

    public  async Task DeleteAsync(int incidentId)
    {
        using var client = MutatingClient();
        
        var request = new RestRequest($"/Incidents/{incidentId}");
        
        try
        {
            var response = await client.DeleteAsync(request);
            
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
            {
                Logger.Error("Error deleting incident");
                // T629 (S80): keep the status, so a bare 404 reads as a missing incident rather than as no answer.
                throw new InvalidHttpRequestException("Error deleting incident", $"/Incidents/{incidentId}", "DELETE")
                    { StatusCode = response.StatusCode };
            }
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error deleting incident message:{Message}", ex.Message);
            throw new RestComunicationException("Error deleting incident", ex);
        }
    }
    
}