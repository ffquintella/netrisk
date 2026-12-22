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