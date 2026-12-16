using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using Model.Users;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// Drives <see cref="SecurityKeysRestService"/> (S60, T440) over <see cref="StubRestBackend"/>: every route, verb and
/// body, and how each refusal the key routes answer reaches a screen.
/// </summary>
[TestSubject(typeof(SecurityKeysRestService))]
public class SecurityKeysRestServiceTest : BaseServiceTest
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly StubRestBackend _backend = new();
    private readonly ISecurityKeysService _service;

    public SecurityKeysRestServiceTest()
    {
        _service = ResolveWith<ISecurityKeysService>(_backend);
    }

    private static WebAuthnCredentialView Key(int id, string name = "YubiKey") => new()
    {
        Id = id, UserId = 7, Name = name, CreatedAt = new DateTime(2026, 12, 3), ConfirmedAt = new DateTime(2026, 12, 3)
    };

    private static T Body<T>(RecordedRequest request) => JsonSerializer.Deserialize<T>(request.Body, Json)!;

    private static object RuleRefusal(string rule) => new { error = rule, message = "Refused for a reason." };

    // ---------------------------------------------------------------- reads

    [Fact]
    public async Task TestGetMyKeysAsyncReadsTheCallersKeysWithoutRevokedOnes()
    {
        _backend.OnGet("/WebAuthn/credentials", new List<WebAuthnCredentialView> { Key(1), Key(2, "Backup") });

        var keys = await _service.GetMyKeysAsync();

        Assert.Equal(new[] { "YubiKey", "Backup" }, keys.ConvertAll(k => k.Name));
        Assert.Equal("GET /WebAuthn/credentials?includeRevoked=false", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestGetMyKeysAsyncAsksForRevokedKeysWhenTold()
    {
        _backend.OnGet("/WebAuthn/credentials", new List<WebAuthnCredentialView>());

        await _service.GetMyKeysAsync(includeRevoked: true);

        Assert.Equal("?includeRevoked=true", _backend.LastRequest.Query);
    }

    [Fact]
    public async Task TestGetUserKeysAsyncReadsAnotherUsersKeys()
    {
        _backend.OnGet("/WebAuthn/credentials/user/9", new List<WebAuthnCredentialView> { Key(4) });

        var keys = await _service.GetUserKeysAsync(9);

        Assert.Single(keys);
        Assert.Equal("/WebAuthn/credentials/user/9", _backend.LastRequest.Path);
    }

    [Fact]
    public async Task TestGetUserKeysAsyncRaisesTheRefusalOfANonAdministrator()
    {
        _backend.OnStatus(Method.Get, "/WebAuthn/credentials/user/9", HttpStatusCode.Forbidden);

        var refused = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.GetUserKeysAsync(9));

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task TestGetMyStatusAsyncAndGetUserStatusAsync()
    {
        _backend.OnGet("/WebAuthn/status", new HardwareFactorStatus { UserId = 7, RegisteredAuthenticators = 2 });
        _backend.OnGet("/WebAuthn/status/9", new HardwareFactorStatus { UserId = 9, Required = true });

        Assert.Equal(2, (await _service.GetMyStatusAsync()).RegisteredAuthenticators);
        Assert.True((await _service.GetUserStatusAsync(9)).Required);
    }

    [Fact]
    public async Task TestAReadThatAnswersAnEmptyBodyIsRefusedRatherThanReadAsNothing()
    {
        _backend.On(Method.Get, "/WebAuthn/credentials", "");

        await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.GetMyKeysAsync());
    }

    [Fact]
    public async Task TestAReadThatAnswersAnHtmlPageIsReportedAsUnreadable()
    {
        _backend.OnContent(Method.Get, "/WebAuthn/status", "<html>proxy</html>", "text/html");

        await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.GetMyStatusAsync());
    }

    [Fact]
    public async Task TestAServerErrorIsACommunicationFailure()
    {
        _backend.OnStatus(Method.Get, "/WebAuthn/credentials", HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetMyKeysAsync());
    }

    [Fact]
    public async Task TestATransportFailureIsACommunicationFailure()
    {
        _backend.OnTransportFailure(Method.Get, "/WebAuthn/status");

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetMyStatusAsync());
    }

    // ---------------------------------------------------------------- enrolment ticket

    [Fact]
    public async Task TestRequestEnrolmentTicketAsyncSendsTheProofAndReturnsThePage()
    {
        _backend.OnPost("/WebAuthn/enrolment-tickets",
            new EnrolmentTicketResponse { Url = "https://api.test/Authentication/key/page#t=abc", ExpiresInSeconds = 300 });

        var ticket = await _service.RequestEnrolmentTicketAsync(new EnrolmentTicketRequest
        {
            UserId = 9, CurrentPassword = "pw", EnrolmentCode = "ABCD"
        });

        Assert.Equal("https://api.test/Authentication/key/page#t=abc", ticket.Url);
        Assert.Equal(300, ticket.ExpiresInSeconds);
        var sent = Body<EnrolmentTicketRequest>(_backend.LastRequest);
        Assert.Equal((9, "pw", "ABCD"), (sent.UserId, sent.CurrentPassword, sent.EnrolmentCode));
        Assert.Equal("POST", _backend.LastRequest.Method);
    }

    [Fact]
    public async Task TestARefusedProofIsItsOwnException()
    {
        _backend.OnPost("/WebAuthn/enrolment-tickets",
            new { error = SecurityKeyProofRefusedException.Rule, message = SecurityKeyProofRefusedException.UniformMessage },
            HttpStatusCode.Forbidden);

        await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() =>
            _service.RequestEnrolmentTicketAsync(new EnrolmentTicketRequest { CurrentPassword = "wrong" }));
    }

    [Fact]
    public async Task TestAForbiddenThatIsNoProofRefusalKeepsItsStatus()
    {
        _backend.OnStatus(Method.Post, "/WebAuthn/enrolment-tickets", HttpStatusCode.Forbidden);

        var refused = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            _service.RequestEnrolmentTicketAsync(new EnrolmentTicketRequest { UserId = 9 }));

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task TestATicketForAFederatedAccountIsTheBrokenRule()
    {
        _backend.OnPost("/WebAuthn/enrolment-tickets", RuleRefusal("security_key_federated_account"),
            HttpStatusCode.UnprocessableEntity);

        var broken = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            _service.RequestEnrolmentTicketAsync(new EnrolmentTicketRequest()));

        Assert.Equal("security_key_federated_account", broken.RuleName);
    }

    [Fact]
    public async Task TestRequestEnrolmentTicketAsyncRefusesANullRequest() =>
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.RequestEnrolmentTicketAsync(null!));

    [Fact]
    public async Task TestANativeTicketRequestSaysSoAndReturnsTheTicket()
    {
        _backend.OnPost("/WebAuthn/enrolment-tickets", new EnrolmentTicketResponse { Ticket = "t-1", ExpiresInSeconds = 300 });

        var ticket = await _service.RequestEnrolmentTicketAsync(new EnrolmentTicketRequest { Native = true });

        Assert.Equal("t-1", ticket.Ticket);
        Assert.True(Body<EnrolmentTicketRequest>(_backend.LastRequest).Native);
    }

    [Fact]
    public async Task TestAdvanceEnrolmentTicketAsyncSendsTheStepAndReadsTheNext()
    {
        _backend.OnPost("/WebAuthn/enrolment-tickets/advance", new SecurityKeyTicketStep
        {
            Stage = "confirm", OptionsJson = "{}", AccountName = "Pat"
        });

        var step = await _service.AdvanceEnrolmentTicketAsync(new EnrolmentTicketAdvanceRequest
        {
            Ticket = "t-1", Response = "{\"id\":\"x\"}", Name = "desk key"
        });

        Assert.Equal(("confirm", "{}", "Pat"), (step.Stage, step.OptionsJson, step.AccountName));
        var sent = Body<EnrolmentTicketAdvanceRequest>(_backend.LastRequest);
        Assert.Equal(("t-1", "{\"id\":\"x\"}", "desk key"), (sent.Ticket, sent.Response, sent.Name));
    }

    [Fact]
    public async Task TestARefusedAdvanceKeepsItsStatus()
    {
        _backend.OnStatus(Method.Post, "/WebAuthn/enrolment-tickets/advance", HttpStatusCode.Unauthorized);

        var refused = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            _service.AdvanceEnrolmentTicketAsync(new EnrolmentTicketAdvanceRequest { Ticket = "t" }));

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task TestAdvanceEnrolmentTicketAsyncRefusesANullRequest() =>
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.AdvanceEnrolmentTicketAsync(null!));

    // ---------------------------------------------------------------- own keys

    [Fact]
    public async Task TestRenameMyKeyAsyncSendsTheName()
    {
        _backend.OnPut("/WebAuthn/credentials/4/name", Key(4, "Office key"));

        var renamed = await _service.RenameMyKeyAsync(4, "Office key");

        Assert.Equal("Office key", renamed.Name);
        Assert.Equal("Office key", Body<SecurityKeyRenameRequest>(_backend.LastRequest).Name);
    }

    [Fact]
    public async Task TestRenamingAKeyThatIsNotTheCallersIsNotFound()
    {
        _backend.OnStatus(Method.Put, "/WebAuthn/credentials/4/name", HttpStatusCode.NotFound);

        var refused = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.RenameMyKeyAsync(4, "x"));

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    [Fact]
    public async Task TestRemoveMyKeyAsyncDeletesIt()
    {
        _backend.OnDelete("/WebAuthn/credentials/4", true);

        await _service.RemoveMyKeyAsync(4);

        Assert.True(_backend.Sent(Method.Delete, "/WebAuthn/credentials/4"));
    }

    [Fact]
    public async Task TestRemovingTheLastKeyIsTheBrokenRule()
    {
        _backend.OnDelete("/WebAuthn/credentials/4", RuleRefusal("security_key_last_key"), HttpStatusCode.UnprocessableEntity);

        var broken = await Assert.ThrowsAsync<RuleBrokenException>(() => _service.RemoveMyKeyAsync(4));

        Assert.Equal("security_key_last_key", broken.RuleName);
        Assert.Equal("Refused for a reason.", broken.Message);
    }

    // ---------------------------------------------------------------- administrator

    [Fact]
    public async Task TestRevokeKeyAsyncRevokes()
    {
        _backend.OnPost("/WebAuthn/credentials/4/revoke", Key(4));

        var revoked = await _service.RevokeKeyAsync(4);

        Assert.Equal(4, revoked.Id);
        Assert.Equal("POST /WebAuthn/credentials/4/revoke", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestRevokingAnUnknownKeyIsNotFound()
    {
        _backend.OnStatus(Method.Post, "/WebAuthn/credentials/4/revoke", HttpStatusCode.NotFound);

        var refused = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.RevokeKeyAsync(4));

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    [Fact]
    public async Task TestSetEnrolmentRequiredAsyncSendsTheFlag()
    {
        _backend.OnPut("/Users/9/security-key/enrolment-required",
            new SecurityKeySignInState { UserId = 9, EnrolmentRequired = true, Changed = true });

        var state = await _service.SetEnrolmentRequiredAsync(9, true);

        Assert.True(state.EnrolmentRequired);
        Assert.True(Body<SecurityKeyEnrolmentRequiredRequest>(_backend.LastRequest).Required);
    }

    [Fact]
    public async Task TestRequiringAKeyOnOnesOwnAccountIsTheBrokenRule()
    {
        _backend.OnPut("/Users/7/security-key/enrolment-required", RuleRefusal("security_key_enrolment_own_account"),
            HttpStatusCode.UnprocessableEntity);

        var broken = await Assert.ThrowsAsync<RuleBrokenException>(() => _service.SetEnrolmentRequiredAsync(7, true));

        Assert.Equal("security_key_enrolment_own_account", broken.RuleName);
    }

    [Fact]
    public async Task TestReturnToPasswordAsync()
    {
        _backend.OnPost("/Users/9/security-key/return-to-password",
            new SecurityKeySignInState { UserId = 9, SignInMethod = SignInMethod.Password, Changed = true });

        var state = await _service.ReturnToPasswordAsync(9);

        Assert.Equal(SignInMethod.Password, state.SignInMethod);
    }

    [Fact]
    public async Task TestReturningAnAdministratorToAPasswordUnderThePolicyIsTheBrokenRule()
    {
        _backend.OnPost("/Users/9/security-key/return-to-password", RuleRefusal("security_key_administrator_policy"),
            HttpStatusCode.UnprocessableEntity);

        var broken = await Assert.ThrowsAsync<RuleBrokenException>(() => _service.ReturnToPasswordAsync(9));

        Assert.Equal("security_key_administrator_policy", broken.RuleName);
    }

    [Fact]
    public async Task TestReturnToPasswordForAnUnknownUserIsNotFound()
    {
        _backend.OnStatus(Method.Post, "/Users/9/security-key/return-to-password", HttpStatusCode.NotFound);

        var refused = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.ReturnToPasswordAsync(9));

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    [Fact]
    public async Task TestIssueEnrolmentCodeAsyncReturnsTheCodeOnce()
    {
        _backend.OnPost("/Users/9/security-key/enrolment-code", new SecurityKeyEnrolmentCodeIssued
        {
            UserId = 9, Code = "ABCDEFGHIJKLMNOPQRST", ValidForMinutes = 60, ExpiresAtUtc = new DateTime(2026, 12, 3, 13, 0, 0)
        });

        var issued = await _service.IssueEnrolmentCodeAsync(9);

        Assert.Equal("ABCDEFGHIJKLMNOPQRST", issued.Code);
        Assert.Equal(60, issued.ValidForMinutes);
        Assert.Equal("POST /Users/9/security-key/enrolment-code", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestIssuingACodeForAFederatedAccountIsTheBrokenRule()
    {
        _backend.OnPost("/Users/9/security-key/enrolment-code", RuleRefusal("security_key_federated_account"),
            HttpStatusCode.UnprocessableEntity);

        var broken = await Assert.ThrowsAsync<RuleBrokenException>(() => _service.IssueEnrolmentCodeAsync(9));

        Assert.Equal("security_key_federated_account", broken.RuleName);
    }

    [Fact]
    public async Task TestAWriteThatFailsInTransportIsACommunicationFailure()
    {
        _backend.OnTransportFailure(Method.Post, "/Users/9/security-key/enrolment-code");

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.IssueEnrolmentCodeAsync(9));
    }
}
