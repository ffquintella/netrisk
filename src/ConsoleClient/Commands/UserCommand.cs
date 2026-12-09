using System.Diagnostics.CodeAnalysis;
using System.Text;
using ConsoleClient.Commands.Settings;
using DAL.Entities;
using Model.DTO;
using Model.Exceptions;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Security;
using Spectre.Console;
using Spectre.Console.Cli;
using Tools;
using static BCrypt.Net.BCrypt;

namespace ConsoleClient.Commands;

public class UserCommand(IUsersService usersService, IPermissionsService permissionsService, IRolesService rolesService,
    ISecurityKeyAccountService securityKeyAccounts)
    : Command<UserSettings>
{
    private IUsersService UsersService { get; } = usersService;
    private IPermissionsService PermissionsService { get; } = permissionsService;
    private IRolesService RolesService { get; } = rolesService;
    private ISecurityKeyAccountService SecurityKeyAccounts { get; } = securityKeyAccounts;

    /// <summary>Where the operations write. The process console; a test hands in a recording one.</summary>
    public IAnsiConsole Console { get; init; } = AnsiConsole.Console;

    public override int Execute([NotNull] CommandContext context, [NotNull] UserSettings settings, CancellationToken cancellationToken)
    {
        if (context == null) throw new ArgumentNullException(nameof(context));
        if (settings == null) throw new ArgumentNullException(nameof(settings));
        
        switch (settings.Operation)
        {
            case "add":
                ExecuteAdd(context, settings);
                return 0;
            case "remove":
                ExecuteRemoveAsync(context, settings).GetAwaiter().GetResult();
                return 0;
            case "changePwd":
                return ChangePwdAsync(context, settings).GetAwaiter().GetResult();
            case "resetSignIn":
                return ExecuteResetSignInAsync(cancellationToken).GetAwaiter().GetResult();
            case "list":
                ExecuteListAsync(context, settings).GetAwaiter().GetResult();
                return 0;
            default:
                AnsiConsole.MarkupLine("[red]*** Invalid operation selected ***[/]");
                AnsiConsole.MarkupLine("[white] valid options are: add, remove, changePwd, resetSignIn, list [/]");
                return -1;
        }
            
    }

    private void ExecuteAdd(CommandContext context, UserSettings settings)
    {
        //var name = AnsiConsole.Ask<string>("New user [green]login[/]?");
        
        var login = AnsiConsole.Prompt(
            new TextPrompt<string>("New user [green]login[/]?")
                .ValidationErrorMessage("[red]This user already exists or the name is invalid![/]")
                .Validate(name =>
                {
                    var existingUser = UsersService.GetUser(name);
                    return existingUser == null;
                }));
        
        var name = AnsiConsole.Ask<string>("New user [green]full name[/]?");
        var email = AnsiConsole.Ask<string>("New user [green]E-mail[/]?");

        var userType = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("What is the user [green]type[/]?")
                .AddChoices(new[]
                {
                    "Local", "SAML"
                }));

        string password = RandomGenerator.RandomString(12);
        if (userType == "Local")
        {
            password = AnsiConsole.Prompt(
                new TextPrompt<string>("New user [blue]password[/]?")
                    .PromptStyle("green")
                    .ValidationErrorMessage("[red]That's not a valid password[/]")
                    .Validate(pwd =>
                    {
                        if(settings.IgnorePwdComplexity == true)
                            return true;
                        return UsersService.CheckPasswordComplexity(pwd);
                    })
                    .Secret()
            );
            
            AnsiConsole.Prompt(
                new TextPrompt<string>("Confirm user [blue]password[/]?")
                    .PromptStyle("green")
                    .ValidationErrorMessage("[red]Password does not match[/]")
                    .Validate(pwd =>
                    {
                        if(pwd == password)
                            return true;
                        return false;
                    })
                    .Secret()
            );
        }

        var roles = RolesService.GetRoles();
        
        
        var userRole = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("What is the user [green]role[/]?")
                .AddChoices( roles.Select(r=> r.Name).ToArray()));

        
        var admin = AnsiConsole.Confirm("Is this user Admin?", false);
        
        // Create a table
        var table = new Table();

        // Add some columns
        table.AddColumn("Variable");
        table.AddColumn(new TableColumn("Value").Centered());

        // Add some rows
        table.AddRow("Login", $"[teal]{login}[/]");
        table.AddRow("Name", $"[green]{name}[/]");
        table.AddRow("E-mail", $"[green]{email}[/]");
        table.AddRow("Type", $"[white]{userType}[/]");
        table.AddRow("Password", $"[white]***[/]"); 
        table.AddRow("Admin", $"[white]{admin.ToString()}[/]");
        table.AddRow("Role", $"[white]{userRole}[/]");

        // Render the table to the console
        AnsiConsole.Write(table);
        
        var cont = AnsiConsole.Confirm("Create this user?");

        if (cont)
        {
            var permissions = InitialPermissions(admin, PermissionsService);
            
            var role = roles.FirstOrDefault(r => r.Name == userRole);
            
            var user = new User()
            {
                //Username = Encoding.UTF8.GetBytes(login),
                Login = login,
                Name = name,
                Email = email,
                Enabled = true,
                Password = Encoding.UTF8.GetBytes(HashPassword(password, 15)),
                Admin = admin,
                Type = userType,
                Permissions = permissions,
                RoleId = role!.Value,
                LastPasswordChangeDate = DateTime.Today,
                ChangePassword = 0,
                MultiFactor = 0
            };
            
            UsersService.CreateUser(user);
        }


    }
    
    

    private async Task<int> ChangePwdAsync(CommandContext context, UserSettings settings)
    {
        var selectedUser = await PromptForActiveUserAsync("[green]change password[/]");

        var pwd = AnsiConsole.Prompt(
            new TextPrompt<string>("New user [blue]password[/]?")
                .PromptStyle("green")
                .ValidationErrorMessage("[red]That's not a valid password[/]")
                .Validate(pwd =>
                {
                    if(settings.IgnorePwdComplexity == true)
                        return true;
                    return UsersService.CheckPasswordComplexity(pwd);
                })
                .Secret()
        );

        return ChangePassword(selectedUser, pwd);
    }

    /// <summary>
    /// Writes the password through <see cref="IUsersService.ChangePassword"/> (S60 T443): the one method every password
    /// write reaches, so it moves <c>last_password_change_date</c>, which revokes the account's sessions, and refuses an
    /// account that signs in with a security key. It used to hash the password here and <c>SaveUser</c> the row, which
    /// did neither. 0 changed, 1 refused (a key account, or a federated one), -1 failed.
    /// </summary>
    public int ChangePassword(UserListing user, string password)
    {
        ArgumentNullException.ThrowIfNull(user);

        Console.MarkupLine($"Changing password for user [bold]{Markup.Escape(user.Name ?? string.Empty)}[/]");
        Log.Warning("Changing password for user {UserId}", user.Id);

        try
        {
            if (UsersService.ChangePassword(user.Id, password))
            {
                Console.MarkupLine("[green]Password changed; the account's open sessions are revoked.[/]");
                return 0;
            }

            Console.MarkupLine("[red]The password could not be changed.[/]");
            return -1;
        }
        catch (PasswordNotAcceptedException)
        {
            Console.MarkupLine("[red]This account signs in with a security key and has no password.[/] " +
                               "Use [bold]user resetSignIn[/] to issue an enrolment code instead.");
            return 1;
        }
        catch (RuleBrokenException ex)
        {
            // A federated (SAML) account: its password belongs to the identity provider.
            Log.Warning("Refused a password change for user {UserId}: {Rule}", user.Id, ex.RuleName);
            Console.MarkupLine($"[red]Refused:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private async Task<int> ExecuteResetSignInAsync(CancellationToken cancellationToken)
    {
        var selectedUser = await PromptForActiveUserAsync("[red]reset the sign-in of[/]");

        Console.MarkupLine($"This revokes every security key of [bold]{Markup.Escape(selectedUser.Name ?? string.Empty)}[/], " +
                           "ends the account's sessions and prints an enrolment code to register a new key.");
        if (!AnsiConsole.Confirm("Reset this account's sign-in?", false)) return 0;

        return await ResetSignInAsync(selectedUser, cancellationToken);
    }

    /// <summary>
    /// The break-glass (S60 T443): revokes the account's keys and prints an enrolment code, recorded as the actor
    /// <c>console</c>. The code is printed once and never logged. 0 reset, 1 refused.
    /// </summary>
    public async Task<int> ResetSignInAsync(UserListing user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        try
        {
            var issued = await SecurityKeyAccounts.ResetSignInAsync(user.Id, SecurityKeyActor.Console, null,
                cancellationToken);

            Log.Warning("Console reset of the security-key sign-in of user {UserId}", user.Id);
            Console.MarkupLine("[green]Every security key of the account is revoked and its sessions are ended.[/]");
            Console.MarkupLine($"Enrolment code: [bold]{Markup.Escape(issued.Code)}[/]");
            Console.MarkupLine($"Valid for {issued.ValidForMinutes} minutes, until {issued.ExpiresAtUtc:u}. It is shown " +
                               "only now: give it to the user out of band. With it they sign in with \"I have an " +
                               "enrolment code\" and register a new key.");
            return 0;
        }
        catch (RuleBrokenException ex)
        {
            Console.MarkupLine($"[red]Refused:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
        catch (DataNotFoundException)
        {
            Console.MarkupLine("[red]The user was not found.[/]");
            return 1;
        }
    }

    private async Task<UserListing> PromptForActiveUserAsync(string action)
    {
        AnsiConsole.MarkupLine("###############");
        AnsiConsole.MarkupLine("  Active users ");
        AnsiConsole.MarkupLine("---------------");
        var users = await UsersService.ListActiveUsersAsync();
        int i = 1;
        foreach (var user in users)
        {
            AnsiConsole.MarkupLine("{0} - [bold]User: {1}[/]", i, user.Name);
            i++;
        }

        var id = AnsiConsole.Prompt(
            new TextPrompt<int>($"Id to {action}?")
                .ValidationErrorMessage("[red]This id does not exists![/]")
                .Validate(id => id > 0 && id <= users.Count));

        return users[id - 1];
    }

    private async Task ExecuteRemoveAsync(CommandContext context, UserSettings settings)
    {        
        AnsiConsole.MarkupLine("###############");
        AnsiConsole.MarkupLine("  Active users ");
        AnsiConsole.MarkupLine("---------------");
        
        var users = await UsersService.ListActiveUsersAsync();
        int i = 1;
        foreach (var user in users)
        {
            AnsiConsole.MarkupLine("{0} - [bold]User: {1}[/]",i, user.Name);
            i++;
        }
        
        var id = AnsiConsole.Prompt(
            new TextPrompt<string>("Id to [red]remove[/]?")
                .ValidationErrorMessage("[red]This id does not exists![/]")
                .Validate(id =>
                {
                    var intId = int.Parse(id);
                    if (intId > 0 && intId <= users.Count)
                    {
                        return true;
                    }
                    return false;
                }));

        
        var selectedUser = users[int.Parse(id) - 1];
        
        Log.Warning("Attempting to remove user {0}", selectedUser.Name);
        
        UsersService.DeleteUser(selectedUser.Id);
    }
    
    private async Task ExecuteListAsync(CommandContext context, UserSettings settings)
    {
        AnsiConsole.MarkupLine("###############");
        AnsiConsole.MarkupLine("  Active users ");
        AnsiConsole.MarkupLine("---------------");
        
        var users = await UsersService.ListActiveUsersAsync();
        foreach (var user in users)
        {
            AnsiConsole.MarkupLine("[bold]User: {0}[/]", user.Name);
        }
    }

    /// <summary>
    /// The permissions a user created here starts with: every one for an administrator — except the third-line marker,
    /// which restricts rather than grants and would make the first administrator read-only (Stage 9.9, S50 R10) — and the
    /// defaults otherwise. <c>global_scope</c> is left out too (T410, S58): the administrator is global already, and a
    /// direct grant would keep them global after the admin flag is taken away. Nor <c>risk_index_exceptional_publish</c>
    /// (T463) or <c>risk_administrator</c> (T496): each is only ever a deliberate, direct grant.
    /// </summary>
    public static List<Permission> InitialPermissions(bool admin, IPermissionsService permissionsService) =>
        admin
            ? Model.DecisionCycle.ThirdLineAssurance.BulkGrantable(permissionsService.GetAllPermissions())
                .Where(p => Model.Entities.GlobalScopePermission.IsBulkGrantable(p.Key) &&
                            Model.Entities.ExceptionalPublishPermission.IsBulkGrantable(p.Key) &&
                            Model.Entities.RiskAdministratorPermission.IsBulkGrantable(p.Key)).ToList()
            : permissionsService.GetDefaultPermissions();
}
