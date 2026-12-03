using System.Text;
using DAL.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Model.DecisionCycle;
using Model.DTO;
using Model.Exceptions;
using Model.Users;
using Mapster;
using ServerServices.EmailTemplates;
using ServerServices.Interfaces;
using SharedServices.Interfaces;
using Tools;
using ILogger = Serilog.ILogger;
using static BCrypt.Net.BCrypt;
using System.Text.Json;
using ServerServices.Services;

namespace API.Controllers;

[Authorize(Policy = "RequireValidUser")] 
[ApiController]
[Route("[controller]")]
public class UsersController: ApiBaseController
{
    
    #region PRIVATE 
    
    private readonly IEmailService _emailService;
    private readonly ILanguageManager _languageManager;
    private readonly ILinksService _linksService;
    private readonly IConfiguration _configuration;
    private readonly IPermissionsService _permissionsService;
    private readonly IRolesService _rolesService;
    private readonly ISecurityKeyAccountService _securityKeyAccounts;

    #endregion

    public UsersController(ILogger logger,
        IHttpContextAccessor httpContextAccessor,
        IUsersService usersService,
        IEmailService emailService,
        ILinksService linksService,
        ILanguageManager languageManager,
        IPermissionsService permissionsService,
        ITeamsService teamsService,
        IRolesService rolesService,
        IConfiguration configuration,
        ISecurityKeyAccountService securityKeyAccounts) : base(logger, httpContextAccessor, usersService)
    {
        _emailService = emailService;
        _languageManager = languageManager;
        _linksService = linksService;
        _configuration = configuration;
        _permissionsService = permissionsService;
        _rolesService = rolesService;
        _securityKeyAccounts = securityKeyAccounts;
    }

    /// <summary>The 409 for a password change on an account that signs in with a security key (S60 T435).</summary>
    private ConflictObjectResult RefusePasswordForKeyAccount(int userId)
    {
        Logger.Warning("Refused a password change for user {UserId}: the account signs in with a security key", userId);
        return Conflict(new
        {
            error = PasswordNotAcceptedException.Rule,
            message = "This account signs in with a security key; it has no password to change."
        });
    }

    /// <summary>
    /// The 422 for an administrator putting their own account in the third line (S50 R10,
    /// <see cref="ThirdLineAssurance.SelfAppointmentRule"/>). <c>ThirdLineReadOnlyRequirement</c> refuses every write the
    /// marker's holder makes, the one that would take the marker off again included, so the account could not undo it.
    /// </summary>
    private UnprocessableEntityObjectResult RefuseSelfAppointment(int userId, string how)
    {
        Logger.Warning("Refused {How} for user {UserId}: an administrator may not put their own account in the third line",
            how, userId);
        return UnprocessableEntity(new
        {
            error = ThirdLineAssurance.SelfAppointmentRule,
            message = "You cannot put your own account in the third line (internal audit): it is read-only, so the " +
                      "account could not undo it. Another administrator has to grant it."
        });
    }
    
    
    
    
    /// <summary>
    /// Gets one user by id
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
     
    [HttpGet]
    [Route("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<UserDto> GetUser(int id)
    {
        
        try
        {
            var user  = UsersService.GetUserById(id);
            if (user == null) return StatusCode(StatusCodes.Status500InternalServerError, "Error looking for the user");
            var userDto = user.Adapt<UserDto>();
            return Ok(userDto);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The user with id: {Id} was not found: {Message}", id, ex.Message);
            return NotFound($"The user with the id:{ex.Identification} was not found");
        }
        
    }
    
    /// <summary>
    /// Delete one user by id
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    [HttpDelete]
    [Authorize(Policy = "RequireAdminOnly")]
    [Route("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult DeleteUser(int id)
    {
        var loggedUser = GetUser();
        
        try
        {
            if (loggedUser.Value == id)
            {
                return BadRequest("You can not delete yourself");
            }
            
            UsersService.DeleteUser(id);
            return Ok();
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The user with id: {Id} was not found: {Message}", id, ex.Message);
            return NotFound($"The user with the id:{ex.Identification} was not found");
        }
        catch (Exception ex)
        {
            Logger.Warning("Unexpected error while deleting user:{Id} message:{Message}", id, ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError, $"Unexpected error while deleting user:{id}");
        }
    }
    
    /// <summary>
    /// Gets one user´s permissions by id
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    [HttpGet]
    [Authorize(Policy = "RequireAdminOnly")]
    [Route("{id}/permissions")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<Permission>> GetUserPermissions(int id)
    {
        
        try
        {
            var permissions = _permissionsService.GetUserPermissionsById(id);

            return Ok(permissions);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The user with id: {Id} was not found: {Message}", id, ex.Message);
            return NotFound($"The user with the id:{ex.Identification} was not found");
        }
        
    }
    
    /// <summary>
    /// Save a user´s permissions 
    /// </summary>
    /// <param name="id"></param>
    /// <param name="permissionIds"></param>
    /// <returns></returns>
    [HttpPut]
    [Authorize(Policy = "RequireAdminOnly")]
    [Route("{id}/permissions")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<List<Permission>>> SaveUserPermissions(int id, [FromBody] List<int> permissionIds)
    {
        
        try
        {
            // S50 R10: the marker restricts rather than grants. On the caller's own account it is a one-way door.
            if (id == (await GetUserAsync()).Value)
            {
                var marker = _permissionsService.GetAllPermissions()
                    .FirstOrDefault(p => p.Key == ThirdLineAssurance.PermissionKey);
                if (marker is not null && permissionIds.Contains(marker.Id))
                    return RefuseSelfAppointment(id, "a grant of the third-line marker");
            }

            await _permissionsService.SaveUserPermissionsByIdAsync(id, permissionIds);

            return Ok();
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The user with id: {Id} was not found: {Message}", id, ex.Message);
            return NotFound($"The user with the id:{ex.Identification} was not found");
        }
        catch (Exception ex)
        {
            Logger.Warning("Unexpected error while saving permissions for user:{Id} message:{Message}", id, ex.Message);
            return NotFound($"Unexpected error while saving permissions for user:{id}");
        }
        
    }
    
    /// <summary>
    /// Gets one user´s permissions by id
    /// </summary>

    /// <returns></returns>
    [HttpGet]
    [Authorize(Policy = "RequireAdminOnly")]
    [Route("permissions")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<Permission>> GetAllPermissions()
    {
        
        try
        {
            var permissions = _permissionsService.GetAllPermissions();

            return Ok(permissions);
        }
        catch (Exception ex)
        {
            Logger.Error("Unexpected error listing permissions message:{Message}", ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError, "Unexpected error listing permissions");
            
        }
        
    }
    
    /// <summary>
    /// Saves the user 
    /// </summary>
    /// <param name="id">Id of the user to be saved</param>
    /// <param name="user">User Object </param>
    /// <returns></returns>
    [HttpPut]
    [Authorize(Policy = "RequireAdminOnly")]
    [Route("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult SaveUser(int id, [FromBody] UserDto user)
    {
        
        try
        {
            if (id != user.Id) return StatusCode(StatusCodes.Status400BadRequest);
            //Let´s find the user 
            var userEntity = UsersService.GetUserById(id);
            if (userEntity == null) return StatusCode(StatusCodes.Status500InternalServerError, "Error looking for the user");

            // S50 R10: a role that holds the third-line marker puts whoever holds the role in the third line.
            if (user.RoleId > 0 && id == GetUser().Value &&
                _rolesService.GetRolePermissions(user.RoleId)?.Contains(ThirdLineAssurance.PermissionKey) == true)
                return RefuseSelfAppointment(id, $"a move into role {user.RoleId}, which holds the third-line marker");


            // make sure the username is lowercase
            user.UserName = user.UserName.ToLower();
            
            // Now let´s update the user
            var finalUser = user.Adapt<User>();
            
            
            //Coping values 
            
            finalUser.Password = userEntity.Password;
            finalUser.Salt = userEntity.Salt;
            
            UsersService.SaveUser(finalUser);
            return Ok();
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The user with Id:{Id} was not found Message:{Message}", id, ex.Message);
            return NotFound($"The user with the id:{ex.Identification} was not found");
        }
        catch (Exception ex)
        {
            Logger.Warning("Internal error while saving user with Id:{Id} Message:{Message}", id, ex.Message);
            return NotFound($"Internal error while saving user:{id}");
        }
        
    }

    /// <summary>
    /// Saves a user and the permissions granted to them directly, in one transaction: the desktop's save in one request
    /// instead of two. The guards are those of <see cref="SaveUser"/> and <see cref="SaveUserPermissions"/> together — a
    /// body naming another user is a 400; an administrator may neither grant the third-line marker to their own account
    /// nor move it into a role that holds it (422, S50 R10); the login is lowercased; password and salt are kept.
    /// </summary>
    [HttpPut]
    [Authorize(Policy = "RequireAdminOnly")]
    [Route("{id}/with-permissions")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult> SaveUserWithPermissions(int id, [FromBody] UserWithPermissionsDto request)
    {
        try
        {
            var user = request?.User;
            if (user == null || request!.PermissionIds == null || id != user.Id)
                return StatusCode(StatusCodes.Status400BadRequest);

            var userEntity = UsersService.GetUserById(id);
            if (userEntity == null) return NotFound($"The user with the id:{id} was not found");

            // S50 R10, both ways onto the caller's own account: the marker itself, or a role that holds it. Checked
            // before anything is written, so a refusal leaves the user and their grants as they were.
            if (id == (await GetUserAsync()).Value)
            {
                var marker = _permissionsService.GetAllPermissions()
                    .FirstOrDefault(p => p.Key == ThirdLineAssurance.PermissionKey);
                if (marker is not null && request.PermissionIds.Contains(marker.Id))
                    return RefuseSelfAppointment(id, "a grant of the third-line marker");

                if (user.RoleId > 0 &&
                    _rolesService.GetRolePermissions(user.RoleId)?.Contains(ThirdLineAssurance.PermissionKey) == true)
                    return RefuseSelfAppointment(id, $"a move into role {user.RoleId}, which holds the third-line marker");
            }

            // make sure the username is lowercase
            user.UserName = user.UserName.ToLower();

            var finalUser = user.Adapt<User>();
            finalUser.Password = userEntity.Password;
            finalUser.Salt = userEntity.Salt;

            await UsersService.SaveUserWithPermissionsAsync(finalUser, request.PermissionIds);
            return Ok();
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The user with Id:{Id} was not found Message:{Message}", id, ex.Message);
            return NotFound($"The user with the id:{ex.Identification} was not found");
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error while saving user {Id} with permissions: {Message}", id, ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError, $"Internal error while saving user:{id}");
        }
    }

    /// <summary>
    /// Requires, or stops requiring, that the account enrol a security key (S60 T438). While required, the account's
    /// sessions reach only the enrolment routes. A federated account is refused (422, D9), as is setting it on one's own
    /// account (422: the caller would lose this route). The change writes a <c>security_key_events</c> row naming the actor.
    /// </summary>
    [HttpPut]
    [Authorize(Policy = "RequireAdminOnly")]
    [Route("{id}/security-key/enrolment-required")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(SecurityKeySignInState))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<SecurityKeySignInState>> SetSecurityKeyEnrolmentRequired(int id,
        [FromBody] SecurityKeyEnrolmentRequiredRequest? request)
    {
        if (request == null) return BadRequest("The request is empty");

        var actor = ServerServices.Security.SecurityKeyActor.ForUser(await GetUserAsync());
        var http = _httpContextAccessor.HttpContext;
        var clientAddress = http?.Connection.RemoteIpAddress?.ToString();

        try
        {
            var state = await _securityKeyAccounts.SetEnrolmentRequiredAsync(id, request.Required, actor, clientAddress,
                http?.RequestAborted ?? CancellationToken.None);
            return Ok(state);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The user with Id:{Id} was not found Message:{Message}", id, ex.Message);
            return NotFound($"The user with the id:{id} was not found");
        }
        catch (RuleBrokenException ex)
        {
            Logger.Warning("Refused to change the security-key requirement of user {Id}: {Rule}", id, ex.RuleName);
            return UnprocessableEntity(new { error = ex.RuleName, message = ex.Message });
        }
    }

    /// <summary>
    /// Returns a key account to a password (S60 T437): every key revoked, the account's sessions ended, a password-reset
    /// link e-mailed. 422 for an administrator while the hardware policy is on, and for a federated account.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = "RequireAdminOnly")]
    [Route("{id}/security-key/return-to-password")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(SecurityKeySignInState))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public Task<ActionResult<SecurityKeySignInState>> ReturnToPassword(int id) =>
        RunSecurityKeyAsync(id, actor => _securityKeyAccounts.ReturnToPasswordAsync(id, actor, ClientAddress, Aborted),
            "return to password");

    /// <summary>
    /// Issues an enrolment code for a user (S60 T437): returned here once, stored only as its SHA-256. It flags the account,
    /// so the session the code buys is enrolment-only. 422 for a federated account or for the caller's own.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = "RequireAdminOnly")]
    [Route("{id}/security-key/enrolment-code")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Model.Authentication.SecurityKeys.SecurityKeyEnrolmentCodeIssued))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public Task<ActionResult<Model.Authentication.SecurityKeys.SecurityKeyEnrolmentCodeIssued>> IssueSecurityKeyEnrolmentCode(int id) =>
        RunSecurityKeyAsync(id, actor => _securityKeyAccounts.IssueEnrolmentCodeAsync(id, actor, ClientAddress, Aborted),
            "issue an enrolment code");

    private string? ClientAddress => _httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    private CancellationToken Aborted => _httpContextAccessor.HttpContext?.RequestAborted ?? CancellationToken.None;

    /// <summary>The 404 and 422 mapping the security-key administrator routes share.</summary>
    private async Task<ActionResult<T>> RunSecurityKeyAsync<T>(int id,
        Func<ServerServices.Security.SecurityKeyActor, Task<T>> operation, string description)
    {
        var actor = ServerServices.Security.SecurityKeyActor.ForUser(await GetUserAsync());
        try
        {
            return Ok(await operation(actor));
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Security key: {Operation} for user {Id} found nothing: {Message}", description, id, ex.Message);
            return NotFound($"The user with the id:{id} was not found");
        }
        catch (RuleBrokenException ex)
        {
            Logger.Warning("Security key: {Operation} for user {Id} refused: {Rule}", description, id, ex.RuleName);
            return UnprocessableEntity(new { error = ex.RuleName, message = ex.Message });
        }
    }

    /// <summary>
    /// Creates a new user
    /// </summary>
    /// <param name="user">The user object</param>
    /// <returns></returns>
    [HttpPost]
    [Authorize(Policy = "RequireAdminOnly")]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(UserDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<UserDto> CreateUser([FromBody] UserDto user)
    {
        var callingUser = GetUser();
        if (user.Id != 0)
        {
            Logger.Warning("Invalid Id in user creation attempt from user: {User}", callingUser.Value);
            return StatusCode(StatusCodes.Status400BadRequest, "Invalid Id");
            
        }
        
        //Check if user already exists 
        var existingUser = UsersService.GetUser(user.UserName);
        if (existingUser != null)
        {
            Logger.Warning("User already exists in user creation attempt from user: {User}", callingUser.Value);
            return StatusCode(StatusCodes.Status400BadRequest, "User already exists");
        }

        if (user == null) throw new Exception("User cannot be null here");
        
        //Let´s check if user language is valid
        if(String.IsNullOrEmpty(user.Lang)) user.Lang = _languageManager.DefaultLanguage.Code.ToLower();
        else
        {
            var lang = _languageManager.AllLanguages.FirstOrDefault(l =>
                string.Equals(l.Code.ToLower(), user.Lang.ToLower(), StringComparison.Ordinal));
            if(lang == null)
            {
                Logger.Warning("Invalid language in user creation attempt from user: {User}", callingUser.Value);
                return StatusCode(StatusCodes.Status400BadRequest);
            }
        }
        
        try
        {
            var usr = user.Adapt<User>();
            
            // SET temporary password

            var password = RandomGenerator.RandomString(12);
            
            
            usr.Password = Encoding.UTF8.GetBytes(HashPassword(password, 15));
            
            var newUser = UsersService.CreateUser(usr);
            var newUserDto = newUser.Adapt<UserDto>();

            var linkDataObj = new PasswordResetLinkData()
            {
                UserId = newUserDto.Id
            };
            
            var linkData = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(linkDataObj));
            
            //Email Parameters
            var emailParameters = new UserCreated {
                Name = newUserDto.Name, 
                Link = _linksService.CreateLink("passwordReset", 
                    DateTime.Now.AddDays(Double.Parse(_configuration["links:passwordResetDuration"]!)), linkData),
            };
            
            if(user.Type != "saml")
            {
                //Send email
                _emailService.SendEmailAsync(user.Email, "User created", "UserCreated", user.Lang.ToLower(), emailParameters);
            }


            return newUserDto;
        }
        catch (DataAlreadyExistsException ex)
        {
            Logger.Warning("The user with Id:{Id} already exists Message:{Message}", user.Id, ex.Message);
            return BadRequest("User already exists");
        }
        catch (Exception ex)
        {
            Logger.Warning("Unknown error creating user with Id:{Id}  Message:{Message}", user.Id, ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError,"Unknown error creating user");
        }

        
    }


    
    [HttpGet]
    [Route("Name/{id}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<string> GetUserName(int id)
    {
        
        try
        {
            var name  = UsersService.GetUserName(id);
            return Ok(name);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The user with id: {Id} was not found: {Message}", id, ex.Message);
            return NotFound($"The user with the id:{ex.Identification} was not found");
        }
        
    }
    
    
    [HttpPost]
    [Route("{id}/ChangePassword")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [API.Security.ThirdLineSelfService("Changes the caller's own password, and only theirs: the route id must be the caller.", RouteUserKey = "id")]
    public ActionResult<string> ChangePassword(int id, [FromBody] ChangePasswordRequest? changePasswordRequest)
    {
        if (changePasswordRequest == null)
            return BadRequest("The request is empty");
        
        var loggedUser = GetUser();

        if (!loggedUser.Admin)
        {
            // Then the user can only change it´s own password
            if (loggedUser.Value != id)
            {
                Logger.Warning("Invalid permission while trying to change password of: {Id} ", id);
                return Unauthorized($"The user with the id:{loggedUser.Value} is not authorized to change the password of {id}");
            }

            // S60 T435: the caller's own row, read just now. A key account is told why (409) before its "old password"
            // is compared, rather than answered as if that were wrong; the 401 above keeps this to one's own account.
            if (loggedUser.SignInMethod == DAL.Enums.SignInMethod.SecurityKey)
                return RefusePasswordForKeyAccount(id);

            // Now let´s verify if the old password is correct

            if (!UsersService.VerifyPassword(id, changePasswordRequest.OldPassword))
            {
                Logger.Warning("The user with id: {Id} was not found: {LoggedUserValue} while trying to change it´s password", id, loggedUser.Value);
                return Unauthorized($"The user with the id:{loggedUser.Value} is not authorized to change the password of {id}");
            }
        }

        // Let´s check if the user exists
        var user = UsersService.GetUserById(id);

        // This used to build the 404 and drop it, falling through to a 500 from the change below.
        if (user == null) return NotFound($"The user indicated was not found");

        if (user.SignInMethod == DAL.Enums.SignInMethod.SecurityKey)
            return RefusePasswordForKeyAccount(id);

        // If we are here we can change the password
        try
        {
            var okResult = UsersService.ChangePassword(id, changePasswordRequest.NewPassword);
            if (okResult)
            {
                Logger.Information("Password changed for user {Id}", id);
                return Ok("Password changed");
            }

            Logger.Error("Error changing password for user {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, $"Error changing password");

        }
        catch (PasswordNotAcceptedException)
        {
            // The account switched to a key between the read above and the write.
            return RefusePasswordForKeyAccount(id);
        }
        catch (Exception ex)
        {
            Logger.Warning("Error changing the password of the user {Id}: {Message}", id, ex.Message);
            return NotFound($"The password could not be changed");
        }
        
    }
    
    //listings
    [HttpGet]
    [Route("Listings")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<List<UserListing>>> ListUsersAsync()
    {
        
        try
        {
            var users = await UsersService.ListActiveUsersAsync();
            return Ok(users);
        }
        catch (Exception ex)
        {
            Logger.Warning("Error listing users: {Message}", ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError, $"Error listing user");
        }
        
    }
}