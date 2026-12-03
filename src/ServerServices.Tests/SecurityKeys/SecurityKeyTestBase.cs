using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using Microsoft.Extensions.Configuration;
using Model.Authentication.SecurityKeys;
using NSubstitute;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using ServerServices.Tests.ServiceTests;
using ILogger = Serilog.ILogger;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// The S60 part-2 services wired by hand over one in-memory store, so each test controls the configuration, the clock,
/// the mail sink and the session revocations it asserts on. Ceremonies run through fido2-net-lib with a
/// <see cref="SoftwareAuthenticator"/>; nothing here observes a real key or a browser.
/// </summary>
public abstract class SecurityKeyTestBase : InMemoryServiceTestBase
{
    protected const int AdminRole = 40, PlainRole = 41;
    protected const string Password = "correct horse";
    protected const string Address = "10.1.2.3";

    /// <summary>Password account, not an administrator.</summary>
    protected const int Pat = 1;

    /// <summary>Password-account administrator.</summary>
    protected const int Ada = 2;

    /// <summary>Key-account administrator (gets a confirmed key through <see cref="EnrolAsync"/> in tests that need one).</summary>
    protected const int Kim = 3;

    /// <summary>Federated (SAML) account.</summary>
    protected const int Sam = 4;

    /// <summary>A second password account.</summary>
    protected const int Bob = 5;

    protected readonly StoppedClock Clock = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    protected readonly EmailMock Email = new();
    protected readonly ITokenRevocationService Revocations = Substitute.For<ITokenRevocationService>();
    protected readonly SecurityKeyCodeSessions CodeSessions = new();
    protected readonly KeySignInStore SignInStore = new();
    protected readonly EnrolmentTicketStore TicketStore = new();
    protected readonly Dictionary<string, string?> Settings = new(StringComparer.OrdinalIgnoreCase);
    protected readonly ILoginAttemptTracker Attempts;

    protected SecurityKeyTestBase()
    {
        Attempts = new LoginAttemptTracker(Serilog.Core.Logger.None, Clock);

        Seed(ctx =>
        {
            ctx.Roles.Add(new Role { Value = AdminRole, Name = "administrators", Admin = true });
            ctx.Roles.Add(new Role { Value = PlainRole, Name = "analysts" });
            ctx.Users.AddRange(
                NewUser(Pat, "pat"),
                NewUser(Ada, "ada", u => u.RoleId = AdminRole),
                NewUser(Kim, "kim", u => u.RoleId = AdminRole),
                NewUser(Sam, "sam", u => u.Type = "saml"),
                NewUser(Bob, "bob", u => u.Lang = "pt"));
        });
    }

    private static User NewUser(int id, string login, Action<User>? shape = null)
    {
        var user = new User
        {
            Value = id, Login = login, Name = $"{login} name", Email = $"{login}@x.test", Type = "local", Enabled = true,
            RoleId = PlainRole, Lang = "en", Salt = "s",
            Password = Encoding.UTF8.GetBytes(BCrypt.Net.BCrypt.HashPassword(Password, 4))
        };
        shape?.Invoke(user);
        return user;
    }

    protected IConfiguration Configuration => new ConfigurationBuilder().AddInMemoryCollection(Settings).Build();

    protected IDalService Dal => GetService<IDalService>();

    private ILogger Log => GetService<ILogger>();

    protected ISecurityKeyEventWriter Events => new SecurityKeyEventWriter(Dal);

    protected ISecurityKeyMetadataService Metadata { get; set; } = Substitute.For<ISecurityKeyMetadataService>();

    protected WebAuthnService WebAuthn() => new(Log, Dal, Configuration, Events, Metadata);

    protected SignInGate Gate() => new(Dal, Configuration, Attempts);

    protected SecurityKeyAccountService Accounts() =>
        new(Dal, Events, Log, Configuration, Revocations, CodeSessions, Clock, Email, GetService<ILinksService>());

    protected KeySignInService SignIn(KeySignInStore? store = null) =>
        new(store ?? SignInStore, WebAuthn(), Gate(), Events, Accounts(), Dal, Configuration, Clock, Log);

    protected EnrolmentTicketService Tickets() =>
        new(TicketStore, WebAuthn(), Accounts(), GetService<IUsersService>(), Gate(), CodeSessions, Dal, Configuration,
            Clock, Log);

    protected User Stored(int id)
    {
        using var db = OpenContext();
        return db.Users.Single(u => u.Value == id);
    }

    protected List<WebAuthnCredential> Keys(int userId)
    {
        using var db = OpenContext();
        return db.WebAuthnCredentials.Where(c => c.UserId == userId).OrderBy(c => c.Id).ToList();
    }

    protected List<SecurityKeyEvent> EventsOf(int? userId = null)
    {
        using var db = OpenContext();
        return db.SecurityKeyEvents.Where(e => userId == null || e.UserId == userId).OrderBy(e => e.Id).ToList();
    }

    protected List<SecurityKeyEventType> EventTypes(int? userId = null) => EventsOf(userId).Select(e => e.EventType).ToList();

    protected void ClearEvents()
    {
        using var db = OpenContext();
        db.SecurityKeyEvents.RemoveRange(db.SecurityKeyEvents);
        db.SaveChanges();
    }

    protected static TicketRequester Self(int userId, bool admin = false, bool enrolmentOnly = false,
        RequesterSession? session = null) => new(userId, admin, enrolmentOnly, session);

    /// <summary>Registers and confirms a key for <paramref name="userId"/> through the ceremonies, as the page would.</summary>
    protected async Task<(SoftwareAuthenticator Key, int RowId)> EnrolAsync(int userId, int? requesterId = null,
        RequesterSession? session = null)
    {
        var requester = requesterId ?? userId;
        var actor = new SecurityKeyActor(requester, Stored(requester).Login);
        var key = new SoftwareAuthenticator();
        var service = WebAuthn();

        var options = await service.BeginRegistrationAsync(userId, actor, "test key");
        var registered = await service.CompleteRegistrationAsync(options.CeremonyId, key.Register(options.OptionsJson));
        if (!registered.Success) throw new InvalidOperationException(registered.Error);

        var confirm = await service.BeginConfirmationAssertionAsync(registered.Credential!.Id);
        var confirmed = await service.CompleteAssertionAsync(confirm.CeremonyId, key.Assert(confirm.OptionsJson, userId));
        if (!confirmed.Success) throw new InvalidOperationException(confirmed.Error);

        await Accounts().ConfirmKeyAsync(registered.Credential.Id, actor, session, Address);
        return (key, registered.Credential.Id);
    }

    /// <summary>A ticket on the page, driven stage by stage; returns the last step.</summary>
    protected async Task<EnrolmentTicketStep> DriveTicketAsync(string ticket, SoftwareAuthenticator newKey, int targetId,
        SoftwareAuthenticator? requesterKey = null, int? requesterId = null)
    {
        var tickets = Tickets();
        var step = await tickets.AdvanceAsync(ticket, null, "page key", Address);

        if (step.Stage == EnrolmentTicketStage.Proof)
            step = await tickets.AdvanceAsync(ticket, requesterKey!.Assert(step.OptionsJson!, requesterId!.Value), null,
                Address);

        if (step.Stage != EnrolmentTicketStage.Register) return step;
        step = await tickets.AdvanceAsync(ticket, newKey.Register(step.OptionsJson!), "page key", Address);

        if (step.Stage != EnrolmentTicketStage.Confirm) return step;
        return await tickets.AdvanceAsync(ticket, newKey.Assert(step.OptionsJson!, targetId), null, Address);
    }
}
