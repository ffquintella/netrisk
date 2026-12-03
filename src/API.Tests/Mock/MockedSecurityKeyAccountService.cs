using System;
using System.Threading;
using System.Threading.Tasks;
using DAL.Enums;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using Model.Users;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;

namespace API.Tests.Mock;

/// <summary>
/// The security-key account operations (S60 T438) as the controller sees them: a known account it changes, a federated
/// one it refuses, and an unknown one it cannot find. The rules themselves are tested on the real service in
/// <c>ServerServices.Tests</c>; this double is for the HTTP contract.
/// </summary>
public static class MockedSecurityKeyAccountService
{
    public const int KnownUserId = 2;

    public const int FederatedUserId = 3;

    public static ISecurityKeyAccountService Create()
    {
        var service = Substitute.For<ISecurityKeyAccountService>();

        service.SetEnrolmentRequiredAsync(Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<SecurityKeyActor>(),
                Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var userId = call.ArgAt<int>(0);
                var required = call.ArgAt<bool>(1);
                var actor = call.ArgAt<SecurityKeyActor>(2);

                if (userId == FederatedUserId)
                    throw new RuleBrokenException("A federated account signs in at its identity provider.",
                        ISecurityKeyAccountService.FederatedAccountRule);

                if (required && actor.UserId == userId)
                    throw new RuleBrokenException("You cannot require a security key on your own account.",
                        ISecurityKeyAccountService.OwnAccountRule);

                if (userId != KnownUserId && actor.UserId != userId)
                    throw new DataNotFoundException("user", userId.ToString(),
                        new Exception($"User {userId} was not found."));

                return Task.FromResult(new SecurityKeySignInState
                {
                    UserId = userId,
                    SignInMethod = SignInMethod.Password,
                    EnrolmentRequired = required,
                    Changed = true
                });
            });

        service.RevokeKeyAsync(Arg.Any<int>(), Arg.Any<SecurityKeyActor>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(0) == KnownCredentialId
                ? Task.FromResult(new WebAuthnCredentialView
                {
                    Id = KnownCredentialId, UserId = KnownUserId, Name = "YubiKey 5C", RevokedAt = DateTime.UtcNow
                })
                : throw NotFound("webauthn_credentials", call.ArgAt<int>(0)));

        service.RenameOwnKeyAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<SecurityKeyActor>(),
                Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(1) == KnownCredentialId
                ? Task.FromResult(new WebAuthnCredentialView
                {
                    Id = KnownCredentialId, UserId = call.ArgAt<int>(0), Name = call.ArgAt<string?>(2) ?? string.Empty
                })
                : throw NotFound("webauthn_credentials", call.ArgAt<int>(1)));

        service.RemoveOwnKeyAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<SecurityKeyActor>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(1) switch
            {
                KnownCredentialId => Task.CompletedTask,
                LastCredentialId => throw new RuleBrokenException("This is the account's last security key.",
                    ISecurityKeyAccountService.LastKeyRule),
                _ => throw NotFound("webauthn_credentials", call.ArgAt<int>(1))
            });

        service.ReturnToPasswordAsync(Arg.Any<int>(), Arg.Any<SecurityKeyActor>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(0) switch
            {
                KnownUserId => Task.FromResult(new SecurityKeySignInState
                {
                    UserId = KnownUserId, SignInMethod = SignInMethod.Password, Changed = true
                }),
                FederatedUserId => throw Federated(),
                AdministratorUserId => throw new RuleBrokenException(
                    "An administrator cannot return to a password while the hardware policy is on.",
                    ISecurityKeyAccountService.AdministratorPolicyRule),
                _ => throw NotFound("user", call.ArgAt<int>(0))
            });

        service.IssueEnrolmentCodeAsync(Arg.Any<int>(), Arg.Any<SecurityKeyActor>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(0) switch
            {
                KnownUserId => Task.FromResult(new SecurityKeyEnrolmentCodeIssued
                {
                    UserId = KnownUserId, Code = IssuedCode, ValidForMinutes = 60,
                    ExpiresAtUtc = DateTime.UtcNow.AddMinutes(60)
                }),
                FederatedUserId => throw Federated(),
                _ => throw NotFound("user", call.ArgAt<int>(0))
            });

        return service;
    }

    public const int KnownCredentialId = 1;

    public const int LastCredentialId = 7;

    public const int AdministratorUserId = 4;

    public const string IssuedCode = "ABCDEFGHIJKLMNOPQRST";

    private static DataNotFoundException NotFound(string table, int id) =>
        new(table, id.ToString(), new Exception($"{table} {id} was not found."));

    private static RuleBrokenException Federated() =>
        new("A federated account signs in at its identity provider.", ISecurityKeyAccountService.FederatedAccountRule);
}
