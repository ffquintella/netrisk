using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using ClientServices.Events;
using Model.Exceptions;
using ClientServices.Interfaces;
using DAL.Entities;
using Model.DTO;
using Model.Users;
using RestSharp;
using Tools.Helpers;

namespace ClientServices.Services;

public class UsersRestService: RestServiceBase, IUsersService
{
    
    private List<UserListing> _cachedUserListings = new ();
    private bool _fullCache = false;

    private IMemoryCacheService MemoryCacheService { get; }
    
    public UsersRestService(IRestService restService, IMemoryCacheService memoryCacheService): base(restService)
    {
        MemoryCacheService = memoryCacheService;
        UserAdded += (_, _) => { };
    }

    [Obsolete("Use the async version")]
    public string GetUserName(int id)
    {
        return AsyncHelper.RunSync(() => GetUserNameAsync(id));
    }

    public async Task<string> GetUserNameAsync(int id)
    {
        
        if(MemoryCacheService.HasCache<string>($"username-{id}"))
        {
            var user = MemoryCacheService.Get<string>($"username-{id}");
            if(user != null) return user;
        }
        
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Users/Name/{id}");
        
        try
        {
            var response = await client.GetAsync<string>(request);

            if (response == null)
            {
                Logger.Error("Error getting username");
                response = "";
            }
            
            MemoryCacheService.Set($"username-{id}", response, new TimeSpan(0,60,0));
            return response;
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting user name message:{Message}", ex.Message);
            throw new RestComunicationException("Error getting user name", ex);
        }
    }

    public List<UserListing> ListUsers()
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Users/Listings");
        try
        {
            var response = client.Get<List<UserListing>>(request);

            if (response == null)
            {
                Logger.Error("Error listing users");
                throw new InvalidHttpRequestException("Error listing users", "/Users/Listings", "GET");
            }
            
            _fullCache = true;
            _cachedUserListings = response.OrderBy(ul => ul.Name).ToList();
            
            return _cachedUserListings;
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error listing users message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing users", ex);
        }
    }

    public async Task<List<UserListing>> GetAllAsync(bool ignoreCache=false)
    {
        
        if(_fullCache && !ignoreCache) return _cachedUserListings;
        
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Users/Listings");
        try
        {
            var response = await client.GetAsync<List<UserListing>>(request);

            if (response == null)
            {
                Logger.Error("Error listing users");
                throw new InvalidHttpRequestException("Error listing users", "/Users/Listings", "GET");
            }
            
            _fullCache = true;
            _cachedUserListings = response.OrderBy(ul => ul.Name).ToList();
            
            return _cachedUserListings;
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error listing users message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing users", ex);
        }
    }

    public void LoadCache()
    {
        if(_fullCache) return;
        ListUsers();
    }
    
    public UserDto CreateUser(UserDto user)
    {
        
        if(user.Id != 0)
            throw new ArgumentException("User ID must be 0");
        
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Users");
        try
        {
            request.AddJsonBody(user);
            
            var response = client.Post(request);
            
            if (response == null || response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error saving user");
                throw new InvalidHttpRequestException("Error creating user", "/Users/", "GET");
            }
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            };
            var newUser = JsonSerializer.Deserialize<UserDto>(response.Content!, options);
            
            if(newUser == null) throw new Exception("Error deserializing user");
            
            var ul = new UserListing
            {
                Id = newUser.Id,
                Name = newUser.Name
            };
            NotifyUserAdded(new UserAddedEventArgs
            {
                User = ul
            });
            return newUser;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error creating user message:{Message}", ex.Message);
            throw new RestComunicationException("Error creating users", ex);
        }
        

    }
    

    public void SaveUser(UserDto user)
    {
        
        if(user.Id == 0)
            throw new ArgumentException("User cannot be 0");
        
        if(string.IsNullOrEmpty(user.Lang)) user.Lang = "en";
            
        
        // Read with reportErrorResponses so a refusal keeps its status and rule (ThrowIfRefused): a 403 here is the
        // third line, which is read-only whatever else the caller holds, and a 422 the self-appointment rule.
        using var client = RestService.GetClient(reportErrorResponses: true);
        
        var route = $"/Users/{user.Id}";
        var request = new RestRequest(route);
        try
        {
            request.AddJsonBody(user);
            
            var response = client.Execute(request, Method.Put);
            
            ThrowIfRefused(response, route, "PUT", "Error saving user");
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error saving user message:{Message}", ex.Message);
            throw new RestComunicationException("Error saving users", ex);
        }
    }

    public UserDto GetUser(int id)
    {
        return AsyncHelper.RunSync(() => GetUserAsync(id));
    }

    public async Task<UserDto> GetUserAsync(int id)
    {
        if(MemoryCacheService.HasCache<UserDto>($"{id}"))
        {
            var user = MemoryCacheService.Get<UserDto>($"{id}");
            if(user != null) return user;
        }
        
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Users/{id}");
        try
        {
            var response = await client.GetAsync<UserDto>(request);

            if (response == null)
            {
                Logger.Error("Error getting user");
                throw new InvalidHttpRequestException("Error getting user", "/Users/{id}", "GET");
            }
            
            MemoryCacheService.Set($"{id}", response, new TimeSpan(0,60,0));
            
            return response;
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting user message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing users", ex);
        }
    }

    public void DeleteUser(int userId)
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Users/{userId}");
        try
        {
            var response = client.Delete(request);

            if (response == null || response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error deleting user");
                throw new InvalidHttpRequestException("Error deleting user", "/Users/{id}", "Delete");
            }
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error deleting user message:{Message}", ex.Message);
            throw new RestComunicationException("Error deleting users", ex);
        }
    }

    public List<Permission> GetAllPermissions()
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Users/Permissions");
        try
        {
            var response = client.Get<List<Permission>>(request);

            if (response == null)
            {
                Logger.Error("Error getting permissions");
                throw new InvalidHttpRequestException("Error getting permissions", "/Users/permissions", "GET");
            }
            
            return response;
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting permissions message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing permissions", ex);
        }
    }
    
    public async Task<List<Permission>> GetAllPermissionsAsync()
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Users/Permissions");
        try
        {
            var response = await client.GetAsync<List<Permission>>(request);

            if (response == null)
            {
                Logger.Error("Error getting permissions");
                throw new InvalidHttpRequestException("Error getting permissions", "/Users/permissions", "GET");
            }
            
            return response;
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting permissions message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing permissions", ex);
        }
    }

    public void ChangePassword(int userId, string password)
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Users/{userId}/ChangePassword");
        
        var pwd = new ChangePasswordRequest()
        {
            NewPassword = password
        };

        request.AddJsonBody(pwd);
        
        try
        {
            var response = client.Post(request);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error changing password");
                throw new InvalidHttpRequestException("Error changing password", $"/Users/{userId}/ChangePassword", "POST");
            }

            return;

        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error changing password message:{Message}", ex.Message);
            throw new RestComunicationException("Error changing password", ex);
        }
    }

    public List<Permission> GetUserPermissions(int userId)
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Users/{userId}/Permissions");
        try
        {
            var response = client.Get<List<Permission>>(request);

            if (response == null)
            {
                Logger.Error("Error getting user permissions");
                throw new InvalidHttpRequestException("Error getting permissions", $"/Users/{userId}/permissions", "GET");
            }
            
            return response;
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting user permissions message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing permissions", ex);
        }
    }

    public async Task<List<Permission>> GetUserPermissionsAsync(int userId)
    {
        using var client = RestService.GetClient();

        var request = new RestRequest($"/Users/{userId}/Permissions");
        try
        {
            var response = await client.GetAsync<List<Permission>>(request);

            if (response == null)
            {
                Logger.Error("Error getting user permissions");
                throw new InvalidHttpRequestException("Error getting permissions", $"/Users/{userId}/permissions", "GET");
            }

            return response;

        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting user permissions message:{Message}", ex.Message);
            throw new RestComunicationException("Error listing permissions", ex);
        }
    }

    public void SaveUserPermissions(int userId, List<Permission?> permissions)
    {
        using var client = RestService.GetClient(reportErrorResponses: true);
        
        var route = $"/Users/{userId}/Permissions";
        var request = new RestRequest(route);

        var pintList = permissions.Where(p=> p != null ).Select(p => p!.Id).ToList();

        request.AddJsonBody(pintList);
        
        try
        {
            var response = client.Execute(request, Method.Put);

            ThrowIfRefused(response, route, "PUT", "Error saving permissions");
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error saving user permissions message:{Message}", ex.Message);
            throw new RestComunicationException("Error saving permissions", ex);
        } 
    }
    
    public async Task SaveUserWithPermissionsAsync(UserDto user, List<Permission?> permissions)
    {
        if(user.Id == 0)
            throw new ArgumentException("User cannot be 0");

        if(string.IsNullOrEmpty(user.Lang)) user.Lang = "en";

        // reportErrorResponses, as SaveUser: a refusal keeps its status and rule (ThrowIfRefused).
        using var client = RestService.GetClient(reportErrorResponses: true);

        var route = $"/Users/{user.Id}/with-permissions";
        var request = new RestRequest(route, Method.Put);
        request.AddJsonBody(new UserWithPermissionsDto
        {
            User = user,
            PermissionIds = permissions.Where(p => p != null).Select(p => p!.Id).ToList()
        });

        try
        {
            var response = await client.ExecuteAsync(request);

            // A server older than this client has no such route and answers 404/405: save with the two legacy calls
            // instead (not atomic, but that is all such a server offers). A real "user not found" 404 fails again in SaveUser.
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                Logger.Warning("PUT {Route} answered {Status}: server predates it, saving with the legacy calls",
                    route, response.StatusCode);
                SaveUser(user);
                SaveUserPermissions(user.Id, permissions);
                return;
            }

            ThrowIfRefused(response, route, "PUT", "Error saving user");
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error saving user with permissions message:{Message}", ex.Message);
            throw new RestComunicationException("Error saving users", ex);
        }
    }

    private void NotifyUserAdded(UserAddedEventArgs ua)
    {
        EventHandler<UserAddedEventArgs> handler = UserAdded;
        handler(this, ua);
    }
    public event EventHandler<UserAddedEventArgs> UserAdded;
    
}