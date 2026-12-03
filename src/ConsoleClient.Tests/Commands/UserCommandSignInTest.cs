using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConsoleClient.Commands;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using Model.DTO;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Interfaces;
using ServerServices.Security;
using Spectre.Console;
using Xunit;

namespace ConsoleClient.Tests.Commands;

/// <summary>
/// S60 T443: <c>user changePwd</c> writes through <c>UsersService.ChangePassword</c> (sessions revoked, key accounts
/// refused), and <c>user resetSignIn</c> is the break-glass that prints an enrolment code once, as the console actor.
/// </summary>
[TestSubject(typeof(UserCommand))]
public class UserCommandSignInTest
{
    private const string Code = "ABCDEFGHJKMNPQRSTVWX";
    private static readonly UserListing Kim = new() { Id = 7, Name = "Kim [admin]" };

    private readonly IUsersService _users = Substitute.For<IUsersService>();
    private readonly ISecurityKeyAccountService _accounts = Substitute.For<ISecurityKeyAccountService>();
    private readonly StringWriter _out = new();
    private readonly UserCommand _command;

    public UserCommandSignInTest()
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(_out)
        });
        console.Profile.Width = 400;
        _command = new UserCommand(_users, Substitute.For<IPermissionsService>(), Substitute.For<IRolesService>(),
            _accounts) { Console = console };
    }

    // ---------------------------------------------------------------- changePwd

    [Fact]
    public void TestChangePwdWritesThroughTheServiceThatRevokesSessions()
    {
        _users.ChangePassword(7, "N3w-password!").Returns(true);

        Assert.Equal(0, _command.ChangePassword(Kim, "N3w-password!"));

        _users.Received(1).ChangePassword(7, "N3w-password!");
        _users.DidNotReceiveWithAnyArgs().SaveUser(default!);
        Assert.Contains("sessions are revoked", _out.ToString());
        Assert.Contains("Kim [admin]", _out.ToString());
    }

    [Fact]
    public void TestChangePwdOnAKeyAccountIsRefusedAndPointsAtTheReset()
    {
        _users.ChangePassword(7, Arg.Any<string>()).Throws(new PasswordNotAcceptedException(7));

        Assert.Equal(1, _command.ChangePassword(Kim, "whatever"));

        Assert.Contains("signs in with a security key", _out.ToString());
        Assert.Contains("user resetSignIn", _out.ToString());
        _users.DidNotReceiveWithAnyArgs().SaveUser(default!);
    }

    /// <summary>[R] Review finding 7: a federated account is refused with the server's reason and a non-zero exit, not a crash.</summary>
    [Fact]
    public void TestChangePwdOnAFederatedAccountIsRefusedWithTheReason()
    {
        _users.ChangePassword(7, Arg.Any<string>()).Throws(new RuleBrokenException(
            "A federated account's password belongs to its identity provider [saml].",
            ServerServices.Services.UsersService.FederatedPasswordRule));

        Assert.Equal(1, _command.ChangePassword(Kim, "whatever"));

        Assert.Contains("Refused: A federated account's password belongs to its identity provider [saml].", _out.ToString());
        _users.DidNotReceiveWithAnyArgs().SaveUser(default!);
    }

    [Fact]
    public void TestChangePwdThatTheServiceCouldNotWriteFails()
    {
        _users.ChangePassword(7, Arg.Any<string>()).Returns(false);

        Assert.Equal(-1, _command.ChangePassword(Kim, "whatever"));
        Assert.Contains("could not be changed", _out.ToString());
    }

    // ---------------------------------------------------------------- resetSignIn

    [Fact]
    public async Task TestResetSignInRunsAsTheConsoleAndPrintsTheCodeOnce()
    {
        _accounts.ResetSignInAsync(7, Arg.Any<SecurityKeyActor>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new SecurityKeyEnrolmentCodeIssued
            {
                UserId = 7, Code = Code, ValidForMinutes = 60, ExpiresAtUtc = new DateTime(2026, 12, 3, 13, 0, 0, DateTimeKind.Utc)
            });

        var logged = await CaptureLogAsync(async () => Assert.Equal(0, await _command.ResetSignInAsync(Kim)));

        await _accounts.Received(1).ResetSignInAsync(7, SecurityKeyActor.Console, null, Arg.Any<CancellationToken>());
        var printed = _out.ToString();
        Assert.Single(printed.Split(Code).Skip(1));
        Assert.Contains("Valid for 60 minutes", printed);
        Assert.NotEmpty(logged);
        Assert.All(logged, line => Assert.DoesNotContain(Code, line));
    }

    [Fact]
    public async Task TestResetSignInOfAFederatedAccountIsRefusedWithTheServerMessage()
    {
        _accounts.ResetSignInAsync(7, Arg.Any<SecurityKeyActor>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new RuleBrokenException("A federated account [saml] signs in at its provider.",
                ISecurityKeyAccountService.FederatedAccountRule));

        Assert.Equal(1, await _command.ResetSignInAsync(Kim));
        Assert.Contains("Refused: A federated account [saml] signs in at its provider.", _out.ToString());
    }

    [Fact]
    public async Task TestResetSignInOfAnUnknownAccountIsNotFound()
    {
        _accounts.ResetSignInAsync(7, Arg.Any<SecurityKeyActor>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DataNotFoundException("users", "7"));

        Assert.Equal(1, await _command.ResetSignInAsync(Kim));
        Assert.Contains("was not found", _out.ToString());
    }

    [Fact]
    public async Task TestNullUsersAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => _command.ChangePassword(null!, "x"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _command.ResetSignInAsync(null!));
    }

    private static readonly SemaphoreSlim LogGate = new(1, 1);

    /// <summary>Swaps Serilog's static logger for one that records the rendered lines, then restores it.</summary>
    private static async Task<List<string>> CaptureLogAsync(Func<Task> act)
    {
        await LogGate.WaitAsync();
        var previous = Log.Logger;
        var sink = new RecordingSink();
        try
        {
            Log.Logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
            await act();
            return sink.Lines.ToList();
        }
        finally
        {
            Log.Logger = previous;
            LogGate.Release();
        }
    }

    private sealed class RecordingSink : ILogEventSink
    {
        public List<string> Lines { get; } = [];

        public void Emit(LogEvent logEvent)
        {
            lock (Lines) Lines.Add(logEvent.RenderMessage() + " " + logEvent.Exception);
        }
    }
}
