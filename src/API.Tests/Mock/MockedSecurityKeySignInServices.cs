using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using Model.Authentication.SecurityKeys;
using Model.Exceptions;
using NSubstitute;
using ServerServices.Auth;

namespace API.Tests.Mock;

/// <summary>
/// The key sign-in as <c>SecurityKeyCeremonyController</c> sees it (S60 T432/T437): one valid code and verifier, one
/// valid enrolment code, a refusal (null) for everything else. The rules are tested on the real service.
/// </summary>
public static class MockedKeySignInService
{
    public const string ValidCode = "valid-code";

    public const string ValidEnrolmentCode = "ABCDEFGHIJKLMNOPQRST";

    /// <summary>T495: the one second-factor ticket the mock accepts; every other is the 400 the real service throws.</summary>
    public const string ValidSecondFactorTicket = "valid-second-factor-ticket";

    /// <summary>T446: the one native assertion the mock accepts; every other is the uniform refusal (null).</summary>
    public const string ValidAssertion = "{\"valid\":true}";

    /// <summary>T446: the options a native start answers with.</summary>
    public const string NativeOptions = "{\"challenge\":\"abc\",\"rpId\":\"netrisk.example\"}";

    public static readonly User KnownUser = new()
    {
        Value = 2, Login = "alice", Name = "Alice", Email = "alice@x.test", Type = "local", Enabled = true,
        Password = new byte[60]
    };

    public static IKeySignInService Create()
    {
        var service = Substitute.For<IKeySignInService>();

        service.Start(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(call =>
        {
            if (!KeySignInPkce.IsWellFormedChallenge(call.ArgAt<string?>(0)))
                throw new InvalidParameterException("codeChallenge", "The code challenge is not an S256 challenge.");
            if (call.ArgAt<string?>(1)?.StartsWith("http://127.0.0.1:") != true)
                throw new InvalidParameterException("redirectUri", "The redirect address is not allowed.");
            return new KeySignInStart("request-1", 300);
        });

        service.StartSecondFactor(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns(call => call.ArgAt<string?>(2) == ValidSecondFactorTicket
                ? new KeySignInStart("request-2", 300)
                : throw new InvalidParameterException("secondFactorTicket", "The ticket is unknown, expired or spent."));

        service.StartNativeAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (!KeySignInPkce.IsWellFormedChallenge(call.ArgAt<string?>(0)))
                    throw new InvalidParameterException("codeChallenge", "The code challenge is not an S256 challenge.");
                if (call.ArgAt<string?>(1) is { } ticket && ticket != ValidSecondFactorTicket)
                    throw new InvalidParameterException("secondFactorTicket", "The ticket is unknown, expired or spent.");
                return Task.FromResult<KeyNativeSignInStart?>(new KeyNativeSignInStart("request-3", NativeOptions, 300));
            });

        service.AssertNativeAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(call.ArgAt<string?>(1) == ValidAssertion
                ? new KeySignInGrant(KnownUser, false)
                : null));

        service.ExchangeAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(call.ArgAt<string?>(0) == ValidCode
                ? new KeySignInGrant(KnownUser, false)
                : null));

        service.RedeemEnrolmentCodeAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(call.ArgAt<string?>(0) == KnownUser.Login
                                             && call.ArgAt<string?>(1) == ValidEnrolmentCode
                ? new KeySignInGrant(KnownUser, true)
                : null));

        return service;
    }
}

/// <summary>
/// The sign-in gate as a controller sees it (T495: <c>AuthenticationController</c> asks it whether a SAML sign-in needs a
/// key): no account needs a second factor. Its rules are tested on the real gate (<c>SamlSecondFactorTest</c>,
/// <c>SignInGateParityTest</c>, and <c>SamlSignInFlowTest</c>, which registers a real one).
/// </summary>
public static class MockedSignInGate
{
    public static ServerServices.Security.ISignInGate Create() =>
        Substitute.For<ServerServices.Security.ISignInGate>();
}

/// <summary>Enrolment tickets as the controllers see them: one ticket for every accepted request.</summary>
public static class MockedEnrolmentTicketService
{
    public const string Ticket = "ticket-1";

    public static IEnrolmentTicketService Create()
    {
        var service = Substitute.For<IEnrolmentTicketService>();

        service.IssueAsync(Arg.Any<TicketRequester>(), Arg.Any<EnrolmentTicketRequest>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult((Ticket, 300)));

        service.AdvanceAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new EnrolmentTicketStep(EnrolmentTicketStage.Failed)));

        return service;
    }
}
