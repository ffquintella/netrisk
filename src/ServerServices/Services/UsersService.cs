using System.Text;
using Mapster;
using DAL;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Model.Exceptions;
using Model.DTO;
using ServerServices.Interfaces;
using Tools.Helpers;
using static BCrypt.Net.BCrypt;
using static Tools.Extensions.StringExt;

namespace ServerServices.Services;

public class UsersService(
    IDalService dalService,
    ILoggerFactory logger,
    IRolesService rolesService,
    IPermissionsService permissionsService)
    : IUsersService
{
    /// <summary>
    /// The rule a password write for a federated (SAML) account breaks: its identity provider owns the credential. Thrown
    /// as a <see cref="RuleBrokenException"/> by <see cref="ChangePassword"/>, so every caller can tell it from a fault.
    /// </summary>
    public const string FederatedPasswordRule = "federated_account_password";

    //private SRDbContext? _dbContext = null;
    private IDalService? _dalService = dalService;
    private ILogger _log = logger.CreateLogger(nameof(UsersService));
    private IRolesService _rolesService = rolesService;

    public User? GetUser(string userName)
    {
        using var dbContext = _dalService!.GetContext(false);
        var user = dbContext?.Users?
            .Where(u => u.Login == userName.ToLower())
            .FirstOrDefault();

        return user;
    }

    public async Task<User?> GetUserAsync(string userName)
    {
        await using var dbContext = _dalService!.GetContext(false);
        var user = await dbContext?.Users?.Include(u => u.Permissions)
            .Where(u => u.Login.ToLower() == userName.ToLower())
            .FirstOrDefaultAsync()!;

        return user;
    }
    
    public async Task<List<User>> GetAllAsync()
    {
        await using var dbContext = _dalService!.GetContext(false);
        
        var users = await dbContext.Users.ToListAsync();
        //if (users == null) return new List<User>();
        return users;
    }

    public async Task<List<User>> GetByTeamIdAsync(int teamId)
    {
        await using var dbContext = _dalService!.GetContext(false);
        
        var users = await dbContext.Users
            .Include(u => u.Teams)
            .Where(u => u.Teams.Any(t => t.Value == teamId) )
            .ToListAsync();
        
        //if (users == null) return new List<User>();
        return users; 
    }

    public bool VerifyPassword(string username, string password)
    {
        return VerifyPassword(GetUser(username), password);
    }
    public bool VerifyPassword(int userId, string password)
    {
        return VerifyPassword(GetUserById(userId), password);
    }

    public bool VerifyPassword(User? user, string password)
    {
        if (user == null) return false;
        
        if (user.Type == "saml")
        {
            throw new Exception("Cannot verify password of saml users");
        }
        
        if(user.Lockout == 1)
        {
            return false;
        }

        // S60 T435: a key account has no password. Refused after the same bcrypt comparison a wrong password costs,
        // so the answer's timing does not tell which accounts use keys (threat case 3).
        if (user.SignInMethod == DAL.Enums.SignInMethod.SecurityKey)
        {
            ServerServices.Security.PasswordComparisonDecoy.Spend(user.Password, password);
            return false;
        }

        // S60 T437: a value that is no bcrypt hash (the random bytes a switch to a key left, until a returned account
        // follows its reset link) verifies nothing. BCrypt.Verify throws on it; refuse instead, at the decoy's cost.
        var stored = Encoding.UTF8.GetString(user.Password);
        if (!ServerServices.Security.PasswordComparisonDecoy.IsBcryptHash(stored))
        {
            ServerServices.Security.PasswordComparisonDecoy.Spend(user.Password, password);
            return false;
        }

        var valid = Verify(password, stored);

        return valid;
    }
    

    public async Task RegisterLoginAsync(int userId, string ipAddress)
    {
        await using var dbContext = _dalService!.GetContext();

        var user = await dbContext.Users.FindAsync(userId); 
            
        if (user == null) return;
        
        user.LastLogin = DateTime.Now;

        await dbContext.SaveChangesAsync();
        
        _log.LogInformation("User {UserId} logged in from {IpAddress}", userId, ipAddress);
        
    }

    public bool ChangePassword(int userId, string password)
    {
        using var dbContext = _dalService!.GetContext();

        var user = GetUserById(userId);

        if (user == null) return false;
        if (user.Type == "saml")
        {
            throw new RuleBrokenException(
                "A federated account's password belongs to its identity provider; it cannot be changed here.",
                FederatedPasswordRule);
        }

        // S60 T435: the one method every password write reaches — the self-service route, the website's reset applied by
        // the sync, the console — so the refusal lives here, before the try below that would swallow it.
        if (user.SignInMethod == DAL.Enums.SignInMethod.SecurityKey)
        {
            _log.LogWarning("Refused a password change for user {userId}: the account signs in with a security key", userId);
            throw new PasswordNotAcceptedException(userId);
        }

        try
        {
            //var salt = GenerateSalt();
            //user.Salt = salt.Replace("$2a$", "").Truncate(20, "");
            user.Password = Encoding.UTF8.GetBytes(HashPassword(password, 15));

            // Track 7 milestone 7.3.2: this timestamp is what revokes sessions. It was never
            // written, so a password change left every token minted before it working — which is
            // exactly the case a password change is usually a reaction to. JwtAuthenticationHandler
            // refuses any token issued at or before it.
            user.LastPasswordChangeDate = DateTime.UtcNow;

            dbContext?.Users?.Update(user);
            dbContext?.SaveChanges();
            _log.LogWarning("Password changed for user {userId}; sessions issued before {ChangedAt:O} are now invalid",
                userId, user.LastPasswordChangeDate);
            return true;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error changing password for user {userId}", userId);
        }

        
        return false;
    }
    public User? GetUserById(int userId)
    {
        using var dbContext = _dalService!.GetContext();
        var user = dbContext?.Users?
            .Where(u => u.Value == userId)
            .FirstOrDefault();
        
        return user;
    }
    

    public async Task<User?> GetUserByIdAsync(int userId)
    {
        await using var dbContext = _dalService!.GetContext();
        var user = dbContext?.Users?
            .Where(u => u.Value == userId)
            .FirstOrDefault();
        
        return user;
    }

    public async Task<User?> FindEnabledActiveUserAsync(string username)
    {
        await using var dbContext = _dalService!.GetContext();

        var user =  await dbContext?.Users.FirstOrDefaultAsync(u => u.Login.ToLower() == username.ToLower()  && 
            u.Enabled == true && u.Lockout == 0 )!;
        
        return user;
    }
    
    public async Task<User?> FindEnabledActiveUserByNameAsync(string name)
    {
        await using var dbContext = _dalService!.GetContext();

        var user =  await dbContext?.Users.FirstOrDefaultAsync(u => u.Name == name && 
                                                                    u.Enabled == true && u.Lockout == 0 )!;
        
        return user;
    }

    public void SaveUser(User user)
    {
        using var dbContext = _dalService!.GetContext();
        var dbUser = dbContext?.Users?.Find(user.Value);
        if(dbUser == null) throw new DataNotFoundException("user", user.Value.ToString());

        AdaptPreservingSignInState(user, dbUser);
        dbContext?.SaveChanges();
        
        //dbContext?.Users?.Update(dbUser);

    }

    public async Task SaveUserWithPermissionsAsync(User user, List<int> permissionIds)
    {
        await using var dbContext = _dalService!.GetContext();

        var dbUser = await dbContext.Users.FindAsync(user.Value);
        if (dbUser == null) throw new DataNotFoundException("user", user.Value.ToString());

        // Exactly what SaveUser does to the row, collections included: they are not loaded yet, so the empty ones the
        // mapping writes change nothing.
        AdaptPreservingSignInState(user, dbUser);

        // Then the grants, loaded into the collection the mapping left and diffed in place: an unchanged permission writes
        // nothing, so the grant record (PermissionGrantRecorder) sees real changes only.
        await dbContext.Entry(dbUser).Collection(u => u.Permissions).LoadAsync();
        var desired = await dbContext.Permissions.Where(p => permissionIds.Contains(p.Id)).ToListAsync();
        PermissionsService.ApplyPermissionDiff(dbUser.Permissions, desired);

        // One save, so one transaction: the user and its grants commit together or not at all.
        await dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Maps an edit onto the row, then puts back what only the security-key operations write (S60 "Account states",
    /// threat case 12): the sign-in method, the enrolment flag, and the date that revokes sessions. Whatever the edit
    /// holds, a key account stays a key account. <c>UserEditPreservesSignInStateTest</c> sends a body that tries.
    /// </summary>
    private static void AdaptPreservingSignInState(User edit, User row)
    {
        var method = row.SignInMethod;
        var enrolmentRequired = row.SecurityKeyEnrolmentRequired;
        var lastPasswordChange = row.LastPasswordChangeDate;

        edit.Adapt(row);

        row.SignInMethod = method;
        row.SecurityKeyEnrolmentRequired = enrolmentRequired;
        row.LastPasswordChangeDate = lastPasswordChange;
    }

    public String GetUserName(int id)
    {
        var user = GetUserById(id);
        if (user == null)
        {
            throw new DataNotFoundException("user", id.ToString());
        }
        return user.Name;
    }

    public void DeleteUser(int userId)
    {
        using var dbContext = _dalService!.GetContext();
        var dbUser = dbContext?.Users?.Find(userId);

        if (dbUser == null)
        {
            throw new DataNotFoundException("user", userId.ToString());
        }
        
        dbContext?.Users?.Remove(dbUser);
        dbContext?.SaveChanges();


    }

    // List all active users
    public async Task<List<UserListing>> ListActiveUsersAsync()
    {
        var list = new List<UserListing>();
        
        await using var dbContext = _dalService!.GetContext();
        var usersQueriable =  dbContext?.Users?
            .Where(u => u.Enabled == true);
            //.ToListAsync()!;
        
        if (usersQueriable == null) return list;
        
        var users = await usersQueriable.ToListAsync();
        
        foreach (var user in users)
        {
            var ul = new UserListing
            {
                Id = user.Value,
                Name = user.Name,
                Username = user.Login
            };
            list.Add(ul);
        }
        
        return list;
    }
    
    public List<string> GetUserPermissions(int userId)
    {
        return AsyncHelper.RunSync(async () => await GetUserPermissionsAsync(userId));
    }

    public async Task<List<string>> GetUserPermissionsAsync(int userId)
    {
        var user = await GetUserByIdAsync(userId);
        if (user == null)
        {
            throw new UserNotFoundException("The user was not found");
        }

        return await permissionsService.GetUserPermissionsAsync(user);
    }

    public User CreateUser(User user)
    {
        using var dbContext = _dalService!.GetContext();
        
        
        var dbUser = dbContext?.Users?.Find(user.Value);
        
        if(dbUser != null) throw new DataAlreadyExistsException("local", "user", user.Value.ToString(), "User already exists");

        //var username = Encoding.UTF8.GetString(user.Username);

        user.Login = user.Login.ToLower();

        
        foreach (var per in user.Permissions)
        {
            dbContext!.Permissions.Update(per);
        }
       
        
        var newUser = dbContext?.Users?.Add(user);

        if (newUser == null) throw new Exception("Unknown error creating user");
        
        dbContext?.SaveChanges();

        return newUser!.Entity;
    }

    public bool CheckPasswordComplexity(string password)
    {
        return Tools.Security.PasswordTools.CheckPasswordComplexity(password);
    }

}