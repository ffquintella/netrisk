using ClientServices.Interfaces;
using GUIClient.Tools;
using JetBrains.Annotations;
using Model.Authentication;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// The Users screen's "you cannot delete yourself" check. It compared the selection with the status code
/// <c>GetAuthenticatedUserInfo()</c> returns (0 on success), not with the signed-in account's id, so it never fired.
/// </summary>
[TestSubject(typeof(UserDeletionGuard))]
public class UserDeletionGuardTest
{
    private static IAuthenticationService SignedInAs(int? userId)
    {
        var authentication = Substitute.For<IAuthenticationService>();
        // 0 is "refreshed successfully", the value the old check mistook for an id.
        authentication.GetAuthenticatedUserInfo().Returns(0);
        authentication.AuthenticatedUserInfo.Returns(userId == null ? null : new AuthenticatedUserInfo { UserId = userId });
        return authentication;
    }

    /// <summary>[R] The signed-in account is recognised by its id.</summary>
    [Fact]
    public void TheSignedInAccountIsRecognisedByItsId() =>
        Assert.True(UserDeletionGuard.IsSignedInUser(SignedInAs(7), 7));

    [Fact]
    public void AnotherAccountIsNotTheSignedInOne() =>
        Assert.False(UserDeletionGuard.IsSignedInUser(SignedInAs(7), 8));

    /// <summary>[R] The status code of the refresh is never read as an id.</summary>
    [Fact]
    public void TheRefreshStatusIsNeverMistakenForAnId() =>
        Assert.False(UserDeletionGuard.IsSignedInUser(SignedInAs(7), 0));

    /// <summary>No signed-in identity known: the server's own refusal stays the guard.</summary>
    [Fact]
    public void AnUnknownIdentityMatchesNobody() =>
        Assert.False(UserDeletionGuard.IsSignedInUser(SignedInAs(null), 0));

    [Fact]
    public void TheInformationIsRefreshedBeforeItIsRead()
    {
        var authentication = SignedInAs(7);

        UserDeletionGuard.IsSignedInUser(authentication, 7);

        authentication.Received(1).GetAuthenticatedUserInfo();
    }
}
