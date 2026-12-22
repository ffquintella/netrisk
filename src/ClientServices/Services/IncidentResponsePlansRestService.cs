using System.Net;
using System.Text.Json;
using ClientServices.Interfaces;
using DAL.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Model.DTO;
using Model.Exceptions;
using Model.IncidentResponsePlan;
using Model.Rest;
using RestSharp;
using System.Linq;
using Tools.IncidentResponsePlans;

namespace ClientServices.Services;

public class IncidentResponsePlansRestService(IRestService restService)
    : RestServiceBase(restService), IIncidentResponsePlansService
{
    public async Task<List<IncidentResponsePlan>> GetAllAsync()
    {
        using var client = RestService.GetReliableClient();

        var request = new RestRequest($"/IncidentResponsePlans");

        try
        {
            var response = await client.GetAsync<List<IncidentResponsePlan>>(request);

            if (response == null)
            {
                Logger.Error("Error listing incident response plans");
                throw new InvalidHttpRequestException("Error listing incident response plans", "/IncidentResponsePlans",
                    "GET");
            }

            return response;

        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error listing incident response plans message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing incident response plans", ex);
        }
    }

    public async Task<List<IncidentResponsePlan>> GetAllApprovedAsync()
    {
        using var client = RestService.GetReliableClient();

        var request = new RestRequest($"/IncidentResponsePlans/Approved");

        try
        {
            var response = await client.GetAsync<List<IncidentResponsePlan>>(request);

            if (response == null)
            {
                Logger.Error("Error listing approved incident response plans");
                throw new InvalidHttpRequestException("Error listing approved incident response plans", "/IncidentResponsePlans/Approved",
                    "GET");
            }

            return response;

        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error listing approved incident response plans message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing approved incident response plans", ex);
        }
    }

    public async Task<IncidentResponsePlan> CreateAsync(IncidentResponsePlan incidentResponsePlan)
    {
        using var client = MutatingClient();
        var request = new RestRequest($"/IncidentResponsePlans");

        try
        {
            request.AddJsonBody(incidentResponsePlan);

            var response = await client.PostAsync(request);

            if (response.StatusCode != HttpStatusCode.Created || response.Content == null)
            {
                Logger.Error("Error creating incident response plan ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error creating incident response plan", opResult!);

            }

            var newIrp = JsonSerializer.Deserialize<IncidentResponsePlan>(response.Content, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (newIrp == null)
            {
                Logger.Error("Error creating incident response plan ");
                throw new InvalidHttpRequestException("Error creating incident response plan", "/IncidentResponsePlans",
                    "POST");
            }

            return newIrp;

        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error creating incident response plan message:{Message}", ex.Message);
            throw new RestComunicationException("Error creating incident response plan", ex);
        }
    }

    public async Task<IncidentResponsePlan> UpdateAsync(IncidentResponsePlan incidentResponsePlan)
    {
        using var client = MutatingClient();
        var request = new RestRequest($"/IncidentResponsePlans/{incidentResponsePlan.Id}");

        try
        {
            request.AddJsonBody(incidentResponsePlan);

            var response = await client.PutAsync(request);

            if (response.StatusCode != HttpStatusCode.OK || response.Content == null)
            {
                Logger.Error("Error updating incident response plan ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error updating incident response plan", opResult!);

            }

            var newIrp = JsonSerializer.Deserialize<IncidentResponsePlan>(response.Content, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (newIrp == null)
            {
                Logger.Error("Error updating incident response plan ");
                throw new InvalidHttpRequestException("Error updating incident response plan", "/IncidentResponsePlans",
                    "PUT");
            }

            return newIrp;

        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error updating incident response plan message:{Message}", ex.Message);
            throw new RestComunicationException("Error updating incident response plan", ex);
        }
    }

    public async Task DeleteAsync(int id)
    {
        using var client = MutatingClient();
        var request = new RestRequest($"/IncidentResponsePlans/{id}");

        try
        {

            var response = await client.DeleteAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error deleting incident response plan ");

                // T630 (S80): the server answers some refusals with an empty body; that used to throw a JsonException
                // here and lose the status the agent reports the refusal by.
                var opResult = TryReadOperationError(response);
                if (opResult is null)
                    throw new InvalidHttpRequestException("Error deleting incident response plan",
                        $"/IncidentResponsePlans/{id}", "DELETE") { StatusCode = response.StatusCode };

                throw new ErrorSavingException("Error deleting incident response plan", opResult);

            }
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error deleting incident response plan message:{Message}", ex.Message);
            throw new RestComunicationException("Error deleting incident response plan", ex);
        }

    }

    public async Task<IncidentResponsePlan> GetByIdAsync(int id, bool includeTasks = false)
    {
        using var client = RestService.GetReliableClient();
        var request = new RestRequest($"/IncidentResponsePlans/{id}");
        try
        {

            if (includeTasks) request.AddQueryParameter("includeTasks", "true");

            var response = await client.GetAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error getting incident response plan by id ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error getting incident response plan by ip", opResult!);
            }

            var irp = JsonSerializer.Deserialize<IncidentResponsePlan>(response.Content!, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (irp == null)
            {
                Logger.Error("Error getting incident response plan ");
                throw new InvalidHttpRequestException("Error getting incident response plan", $"/IncidentResponsePlans/{id}",
                    "GET");
            }

            return irp;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting incident response plan by id message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting incident response plan by id", ex);
        }
    }

    public async Task<List<IncidentResponsePlanTask>> GetTasksByPlanIdAsync(int planId)
    {
        using var client = RestService.GetReliableClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Tasks");
        try
        {

            var response = await client.GetAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error getting incident response plan tasks by id ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error getting incident response plan by ip", opResult!);
            }

            var irp = JsonSerializer.Deserialize<List<IncidentResponsePlanTask>>(response.Content!, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (irp == null)
            {
                Logger.Error("Error getting incident response plan tasks ");
                throw new InvalidHttpRequestException("Error getting incident response plan tasks", $"/IncidentResponsePlans/{planId}/Tasks",
                    "GET");
            }

            //Grouping and sorting tasks by order

            return await TaskSorter.SortTasksAsync(irp);
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting incident response plan by id message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting incident response plan by id", ex);
        }
    }
    
    public async Task<IncidentResponsePlanTask> CreateTaskAsync(IncidentResponsePlanTask incidentResponsePlanTask)
    {
        using var client = MutatingClient();
        var request = new RestRequest($"/IncidentResponsePlans/{incidentResponsePlanTask.PlanId}/Tasks");
        try
        {
            request.AddJsonBody(incidentResponsePlanTask);

            var response = await client.PostAsync(request);

            if (response.StatusCode != HttpStatusCode.Created || response.Content == null)
            {
                Logger.Error("Error creating task for incident response plan ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error creating task for incident response plan", opResult!);

            }

            var newTask = JsonSerializer.Deserialize<IncidentResponsePlanTask>(response.Content,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (newTask == null)
            {
                Logger.Error("Error creating task for incident response plan ");
                throw new InvalidHttpRequestException("Error creating task for incident response plan",
                    "/IncidentResponsePlans", "POST");
            }

            return newTask;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error creating task for incident response plan message:{Message}", ex.Message);
            throw new RestComunicationException("Error creating task for incident response plan", ex);
        }
    }

    public async Task<IncidentResponsePlanTask> UpdateTaskAsync(IncidentResponsePlanTask incidentResponsePlanTask)
    {
        using var client = MutatingClient();

        incidentResponsePlanTask.Plan = null;
        
        var request =
            new RestRequest(
                $"/IncidentResponsePlans/{incidentResponsePlanTask.PlanId}/Tasks/{incidentResponsePlanTask.Id}");
        try
        {
            request.AddJsonBody(incidentResponsePlanTask);

            var response = await client.PutAsync(request);

            if (response.StatusCode != HttpStatusCode.OK || response.Content == null)
            {
                Logger.Error("Error updating task for incident response plan ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error updating task for incident response plan", opResult!);

            }

            var upTask = JsonSerializer.Deserialize<IncidentResponsePlanTask>(response.Content,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (upTask == null)
            {
                Logger.Error("Error updating task for incident response plan ");
                throw new InvalidHttpRequestException("Error updating task for incident response plan",
                    "/IncidentResponsePlans", "PUT");
            }

            return upTask;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error updating task for incident response plan message:{Message}", ex.Message);
            throw new RestComunicationException("Error updating task for incident response plan", ex);
        }
    }

    public async Task<IncidentResponsePlanTask> GetTaskByIdAsync(int planId, int taskId)
    {
        using var client = RestService.GetReliableClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Tasks/{taskId}");
        try
        {
            var response = await client.GetAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error getting task by id ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error getting task by id", opResult!);
            }

            var task = JsonSerializer.Deserialize<IncidentResponsePlanTask>(response.Content!, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (task == null)
            {
                Logger.Error("Error getting task by id ");
                throw new InvalidHttpRequestException("Error getting task by id", "/IncidentResponsePlans", "PUT");
            }

            return task;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting task by id message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting task by id", ex);
        }
    }

    public async Task DeleteTaskAsync(int planId, int taskId)
    {
        using var client = MutatingClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Tasks/{taskId}");
        try
        {
            var response = await client.DeleteAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error deleting task ");

                // T631 (S80): DELETE …/Tasks/{taskId} answers a missing task with a bare 404; keep that status.
                var opResult = TryReadOperationError(response);
                if (opResult is null)
                    throw new InvalidHttpRequestException("Error deleting task",
                        $"/IncidentResponsePlans/{planId}/Tasks/{taskId}", "DELETE") { StatusCode = response.StatusCode };

                throw new ErrorSavingException("Error deleting task", opResult);
            }
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error deleting task message:{Message}", ex.Message);
            throw new RestComunicationException("Error deleting task", ex);
        }
    }

    public async Task<List<IncidentResponsePlanTaskExecution>> GetTaskExecutionsByIdAsync(int planId, int taskId)
    {
        using var client = RestService.GetReliableClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Tasks/{taskId}/Executions");
        try
        {
            var response = await client.GetAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error getting task executions by id ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error getting task executions by id", opResult!);
            }

            var taskExecutions = JsonSerializer.Deserialize<List<IncidentResponsePlanTaskExecution>>(response.Content!,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (taskExecutions == null)
            {
                Logger.Error("Error getting task executions by id ");
                throw new InvalidHttpRequestException("Error getting task executions by id", "/IncidentResponsePlans",
                    "PUT");
            }

            return taskExecutions;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting task executions by id message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting task executions by id", ex);
        }
    }

    public async Task<IncidentResponsePlanTaskExecution> GetExecutionByTaskIdAsync(int planId, int taskId,
        int executionId)
    {
        using var client = RestService.GetReliableClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Tasks/{taskId}/Executions/{executionId}");
        try
        {
            var response = await client.GetAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error getting execution by id ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error getting execution by id", opResult!);
            }

            var execution = JsonSerializer.Deserialize<IncidentResponsePlanTaskExecution>(response.Content!,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (execution == null)
            {
                Logger.Error("Error getting execution by id ");
                throw new InvalidHttpRequestException("Error getting execution by id", "/IncidentResponsePlans", "PUT");
            }

            return execution;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting execution by id message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting execution by id", ex);
        }
    }

    public async Task<List<IncidentResponsePlanExecution>> GetExecutionsByPlanIdAsync(int planId)
    {
        using var client = RestService.GetReliableClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Executions");
        try
        {
            var response = await client.GetAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error getting executions by id ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error getting executions by id", opResult!);
            }

            var executions = JsonSerializer.Deserialize<List<IncidentResponsePlanExecution>>(response.Content!,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (executions == null)
            {
                Logger.Error("Error getting executions by id ");
                throw new InvalidHttpRequestException("Error getting executions by id", "/IncidentResponsePlans",
                    "PUT");
            }

            return executions;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting executions by id message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting executions by id", ex);
        }
    }

    public async Task<IncidentResponsePlanExecution> GetExecutionByIdAsync(int planId, int executionId)
    {
        using var client = RestService.GetReliableClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Executions/{executionId}");
        try
        {
            var response = await client.GetAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error getting execution by id ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error getting execution by id", opResult!);
            }

            var execution = JsonSerializer.Deserialize<IncidentResponsePlanExecution>(response.Content!,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (execution == null)
            {
                Logger.Error("Error getting execution by id ");
                throw new InvalidHttpRequestException("Error getting execution by id", "/IncidentResponsePlans", "PUT");
            }

            return execution;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting execution by id message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting execution by id", ex);
        }
    }

    public async Task<IncidentResponsePlanExecution> CreateExecutionAsync(
        IncidentResponsePlanExecution incidentResponsePlanExecution)
    {
        using var client = MutatingClient();
        var request = new RestRequest($"/IncidentResponsePlans/{incidentResponsePlanExecution.PlanId}/Executions");
        try
        {
            incidentResponsePlanExecution.Id = 0;
            request.AddJsonBody(incidentResponsePlanExecution);

            var response = await client.PostAsync(request);

            if (response.StatusCode != HttpStatusCode.Created || response.Content == null)
            {
                Logger.Error("Error creating execution for incident response plan ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error creating execution for incident response plan", opResult!);
            }

            var newExecution = JsonSerializer.Deserialize<IncidentResponsePlanExecution>(response.Content,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (newExecution == null)
            {
                Logger.Error("Error creating execution for incident response plan ");
                throw new InvalidHttpRequestException("Error creating execution for incident response plan",
                    "/IncidentResponsePlans", "POST");
            }

            return newExecution;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error creating execution for incident response plan message:{Message}", ex.Message);
            throw new RestComunicationException("Error creating execution for incident response plan", ex);
        }
    }

    public async Task<IncidentResponsePlanTaskExecution> CreateTaskExecutionAsync(int planId,
        IncidentResponsePlanTaskExecution incidentResponsePlanTaskExecution)
    {
        using var client = MutatingClient();
        var request = new RestRequest(
            $"/IncidentResponsePlans/{planId}/Tasks/{incidentResponsePlanTaskExecution.TaskId}/Executions");
        try
        {
            incidentResponsePlanTaskExecution.Id = 0;
            request.AddJsonBody(incidentResponsePlanTaskExecution);

            var response = await client.PostAsync(request);

            if (response.StatusCode != HttpStatusCode.Created || response.Content == null)
            {
                Logger.Error("Error creating task execution for incident response plan ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error creating task execution for incident response plan", opResult!);
            }

            var newExecution = JsonSerializer.Deserialize<IncidentResponsePlanTaskExecution>(response.Content,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (newExecution == null)
            {
                Logger.Error("Error creating task execution for incident response plan ");
                throw new InvalidHttpRequestException("Error creating task execution for incident response plan",
                    "/IncidentResponsePlans", "POST");
            }

            return newExecution;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error creating task execution for incident response plan message:{Message}", ex.Message);
            throw new RestComunicationException("Error creating task execution for incident response plan", ex);
        }
    }

    public async Task<IncidentResponsePlanExecution> UpdateExecutionAsync(
        IncidentResponsePlanExecution incidentResponsePlanExecution)
    {
        using var client = MutatingClient();
        var request = new RestRequest(
            $"/IncidentResponsePlans/{incidentResponsePlanExecution.PlanId}/Executions/{incidentResponsePlanExecution.Id}");
        try
        {
            request.AddJsonBody(incidentResponsePlanExecution);

            var response = await client.PutAsync(request);

            if (response.StatusCode != HttpStatusCode.OK || response.Content == null)
            {
                Logger.Error("Error updating execution for incident response plan ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error updating execution for incident response plan", opResult!);
            }

            var upExecution = JsonSerializer.Deserialize<IncidentResponsePlanExecution>(response.Content,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (upExecution == null)
            {
                Logger.Error("Error updating execution for incident response plan ");
                throw new InvalidHttpRequestException("Error updating execution for incident response plan",
                    "/IncidentResponsePlans", "PUT");
            }

            return upExecution;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error updating execution for incident response plan message:{Message}", ex.Message);
            throw new RestComunicationException("Error updating execution for incident response plan", ex);
        }
    }

    public async Task<IncidentResponsePlanTaskExecution> UpdateTaskExecutionAsync(int planId,
        IncidentResponsePlanTaskExecution incidentResponsePlanTaskExecution)
    {
        using var client = MutatingClient();
        var request = new RestRequest(
            $"/IncidentResponsePlans/{planId}/Tasks/{incidentResponsePlanTaskExecution.TaskId}/Executions/{incidentResponsePlanTaskExecution.Id}");
        try
        {
            request.AddJsonBody(incidentResponsePlanTaskExecution);

            var response = await client.PutAsync(request);

            if (response.StatusCode != HttpStatusCode.OK || response.Content == null)
            {
                Logger.Error("Error updating task execution for incident response plan ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error updating task execution for incident response plan", opResult!);
            }

            var upExecution = JsonSerializer.Deserialize<IncidentResponsePlanTaskExecution>(response.Content,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (upExecution == null)
            {
                Logger.Error("Error updating task execution for incident response plan ");
                throw new InvalidHttpRequestException("Error updating task execution for incident response plan",
                    "/IncidentResponsePlans", "PUT");
            }

            return upExecution;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error updating task execution for incident response plan message:{Message}", ex.Message);
            throw new RestComunicationException("Error updating task execution for incident response plan", ex);
        }
    }

    public async Task DeleteExecutionAsync(int planId, int executionId)
    {
        using var client = MutatingClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Executions/{executionId}");
        try
        {
            var response = await client.DeleteAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error deleting execution ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error deleting execution", opResult!);
            }
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error deleting execution message:{Message}", ex.Message);
            throw new RestComunicationException("Error deleting execution", ex);
        }
    }

    public async Task DeleteTaskExecutionAsync(int planId, int taskId, int incidentResponsePlanTaskExecutionId)
    {
        using var client = MutatingClient();
        var request = new RestRequest(
            $"/IncidentResponsePlans/{planId}/Tasks/{taskId}/Executions/{incidentResponsePlanTaskExecutionId}");
        try
        {
            var response = await client.DeleteAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error deleting task execution ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error deleting task execution", opResult!);
            }
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error deleting task execution message:{Message}", ex.Message);
            throw new RestComunicationException("Error deleting task execution", ex);
        }
    }

    public async  Task<List<FileListing>> GetAttachmentsAsync(int incidentResponsePlanId)
    {
        using var client = RestService.GetReliableClient();
        var request = new RestRequest($"/IncidentResponsePlans/{incidentResponsePlanId}/Attachments");
        try
        {
            var response = await client.GetAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error getting attachments ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error getting attachments", opResult!);
            }

            var attachments = JsonSerializer.Deserialize<List<FileListing>>(response.Content!,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (attachments == null)
            {
                Logger.Error("Error getting attachments ");
                throw new InvalidHttpRequestException("Error getting attachments", "/IncidentResponsePlans", "GET");
            }

            return attachments;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting attachments message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting attachments", ex);
        }
    }

    public async Task<List<FileListing>> GetTaskAttachmentsAsync(int planId, int taskId)
    {
        using var client = RestService.GetReliableClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Tasks/{taskId}/Attachments");
        try
        {
            var response = await client.GetAsync(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error getting task attachments ");

                var opResult = JsonSerializer.Deserialize<OperationError>(response!.Content!);

                throw new ErrorSavingException("Error getting task attachments", opResult!);
            }

            var attachments = JsonSerializer.Deserialize<List<FileListing>>(response.Content!,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (attachments == null)
            {
                Logger.Error("Error getting task attachments ");
                throw new InvalidHttpRequestException("Error getting task attachments", $"/IncidentResponsePlans/{planId}/Tasks/{taskId}/Attachments", "GET");
            }

            return attachments;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting task attachments message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting task attachments", ex);
        }
    }

    public async Task<IrpSchedule> GetScheduleAsync(int planId)
    {
        using var client = RestService.GetReliableClient();

        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Schedule");

        try
        {
            var response = await client.GetAsync<IrpSchedule>(request);

            if (response == null)
            {
                Logger.Error("Error getting the schedule of incident response plan {PlanId}", planId);
                throw new InvalidHttpRequestException("Error getting the incident response plan schedule",
                    $"/IncidentResponsePlans/{planId}/Schedule", "GET");
            }

            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting the incident response plan schedule message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting the incident response plan schedule", ex);
        }
    }

    public async Task<List<IrpTaskDependency>> GetDependenciesAsync(int planId)
    {
        using var client = RestService.GetReliableClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Dependencies");

        try
        {
            var response = await client.GetAsync<List<IrpTaskDependency>>(request);

            if (response == null)
            {
                Logger.Error("Error listing dependencies of plan {PlanId}", planId);
                throw new InvalidHttpRequestException("Error listing plan dependencies",
                    $"/IncidentResponsePlans/{planId}/Dependencies", "GET");
            }

            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error listing plan dependencies message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing plan dependencies", ex);
        }
    }

    public async Task<IrpTaskDependency> AddDependencyAsync(int planId, int taskId, int dependsOnTaskId)
    {
        using var client = MutatingClient();
        var request = new RestRequest(
            $"/IncidentResponsePlans/{planId}/Tasks/{taskId}/Dependencies/{dependsOnTaskId}");

        try
        {
            // ExecuteAsync + ThrowIfError is what PostAsync does internally, split apart so the 400
            // can be inspected first: PostAsync throws on that status and the body — the server's
            // explanation of which rule was broken — never reaches the caller.
            var response = await client.ExecuteAsync(request, Method.Post);

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                // A cycle or a cross-plan edge: the body explains which, and the caller shows it.
                Logger.Warning("Dependency refused: {Content}", response.Content);
                throw new RuleBrokenException(BadRequestReason(response, "Invalid dependency"),
                    "DependsOnTaskId");
            }

            response.ThrowIfError();

            if (response.StatusCode != HttpStatusCode.Created || response.Content == null)
            {
                Logger.Error("Error adding dependency on plan {PlanId}", planId);
                throw new InvalidHttpRequestException("Error adding the dependency",
                    $"/IncidentResponsePlans/{planId}/Tasks/{taskId}/Dependencies/{dependsOnTaskId}", "POST");
            }

            return JsonSerializer.Deserialize<IrpTaskDependency>(response.Content,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        }
        catch (HttpRequestException ex)
        {
            // A client configured to throw before the status check still has to translate a 400.
            if (ex.StatusCode == HttpStatusCode.BadRequest)
            {
                Logger.Warning("Dependency refused: {Message}", ex.Message);
                throw new RuleBrokenException(ex.Message, "DependsOnTaskId");
            }

            Logger.Error("Error adding the dependency message:{Message}", ex.Message);
            throw new RestComunicationException("Error adding the dependency", ex);
        }
    }

    public async Task RemoveDependencyAsync(int planId, int taskId, int dependsOnTaskId)
    {
        using var client = MutatingClient();
        var request = new RestRequest(
            $"/IncidentResponsePlans/{planId}/Tasks/{taskId}/Dependencies/{dependsOnTaskId}");

        try
        {
            var response = await client.DeleteAsync(request);

            if (response.StatusCode != HttpStatusCode.NoContent && response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error removing dependency on plan {PlanId}", planId);
                throw new InvalidHttpRequestException("Error removing the dependency",
                    $"/IncidentResponsePlans/{planId}/Tasks/{taskId}/Dependencies/{dependsOnTaskId}", "DELETE");
            }
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error removing the dependency message:{Message}", ex.Message);
            throw new RestComunicationException("Error removing the dependency", ex);
        }
    }

    public async Task<IrpScheduleItem> CompleteBlockedTaskAsync(int planId, int taskId, string reason)
    {
        using var client = MutatingClient();
        var request = new RestRequest($"/IncidentResponsePlans/{planId}/Tasks/{taskId}/CompleteWithOverride");
        request.AddJsonBody(new { Reason = reason });

        try
        {
            // Same split as AddDependencyAsync: the 400 body carries why the override was refused.
            var response = await client.ExecuteAsync(request, Method.Post);

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                Logger.Warning("Blocked-task completion refused: {Content}", response.Content);
                throw new RuleBrokenException(
                    BadRequestReason(response, "An override reason is required"), "Reason");
            }

            response.ThrowIfError();

            if (response.StatusCode != HttpStatusCode.OK || response.Content == null)
            {
                Logger.Error("Error completing blocked task {TaskId}", taskId);
                throw new InvalidHttpRequestException("Error completing the task",
                    $"/IncidentResponsePlans/{planId}/Tasks/{taskId}/CompleteWithOverride", "POST");
            }

            return JsonSerializer.Deserialize<IrpScheduleItem>(response.Content,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.BadRequest)
            {
                Logger.Warning("Blocked-task completion refused: {Message}", ex.Message);
                throw new RuleBrokenException(ex.Message, "Reason");
            }

            Logger.Error("Error completing the task message:{Message}", ex.Message);
            throw new RestComunicationException("Error completing the task", ex);
        }
    }

    /// <summary>
    /// The explanation the API sent with a 400, or <paramref name="fallback"/> when it sent none.
    /// </summary>
    private static string BadRequestReason(RestResponse response, string fallback) =>
        string.IsNullOrWhiteSpace(response.Content) ? fallback : response.Content!;
}
