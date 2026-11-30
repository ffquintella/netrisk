using System.Diagnostics.CodeAnalysis;
using System.Text;
using ConsoleClient.Commands.Settings;
using DAL.Entities;
using Serilog;
using ServerServices.Interfaces;
using Spectre.Console;
using Spectre.Console.Cli;
using Tools;
using static BCrypt.Net.BCrypt;

namespace ConsoleClient.Commands;

public class UserCommand(IUsersService usersService, IPermissionsService permissionsService, IRolesService rolesService)
    : Command<UserSettings>
{
    private IUsersService UsersService { get; } = usersService;
    private IPermissionsService PermissionsService { get; } = permissionsService;
    private IRolesService RolesService { get; } = rolesService;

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
                ChangePwdAsync(context, settings).GetAwaiter().GetResult();
                return 0;
            case "list":
                ExecuteListAsync(context, settings).GetAwaiter().GetResult();
                return 0;
            default:
                AnsiConsole.MarkupLine("[red]*** Invalid operation selected ***[/]");
                AnsiConsole.MarkupLine("[white] valid options are: add, remove, changePwd,  list [/]");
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
    
    

    private async Task ChangePwdAsync(CommandContext context, UserSettings settings)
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
            new TextPrompt<string>("Id to [green]change password[/]?")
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
        
        var selectedUser = users[int.Parse(id) - 1];

        var userFull = UsersService.GetUserById(selectedUser.Id);
        
        userFull!.Password = Encoding.UTF8.GetBytes(HashPassword(pwd, 15));
        
        AnsiConsole.MarkupLine("Changing password for user [bold]{0}[/]", selectedUser.Name);
        
        Log.Warning("Changing password for user {0}", selectedUser.Name);
        
        UsersService.SaveUser(userFull);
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
    /// direct grant would keep them global after the admin flag is taken away.
    /// </summary>
    public static List<Permission> InitialPermissions(bool admin, IPermissionsService permissionsService) =>
        admin
            ? Model.DecisionCycle.ThirdLineAssurance.BulkGrantable(permissionsService.GetAllPermissions())
                .Where(p => Model.Entities.GlobalScopePermission.IsBulkGrantable(p.Key)).ToList()
            : permissionsService.GetDefaultPermissions();
}
