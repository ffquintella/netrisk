using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>
/// T611 (S79 D3.6): the rule behind <c>RequireValidFaceIdTransaction</c>, now one function the API's policy and the plugin
/// data reader both ask. Each condition is removed on its own from a principal that otherwise passes.
/// </summary>
[TestSubject(typeof(FaceIdTransactionCheck))]
public class FaceIdTransactionCheckTest
{
    private static readonly Guid Transaction = Guid.NewGuid();

    private readonly IFaceIDService _faceId = Substitute.For<IFaceIDService>();

    public FaceIdTransactionCheckTest()
    {
        _faceId.IsFaceIDPluginEnabled().Returns(true);
        _faceId.IsUserEnabledAsync(7).Returns(true);
        _faceId.UserHasFaceSetAsync(7).Returns(true);
        _faceId.GetUserOpenTransactionsAsync(7).Returns([new BiometricTransaction { TransactionId = Transaction }]);
    }

    private static ClaimsPrincipal User(string? sid = "7", string? transaction = null)
    {
        var claims = new List<Claim>();
        if (sid is not null) claims.Add(new Claim(ClaimTypes.Sid, sid));
        if (transaction is not null) claims.Add(new Claim(FaceIdTransactionCheck.TransactionClaim, transaction));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private Task<bool> Passes(ClaimsPrincipal user) => FaceIdTransactionCheck.IsSatisfiedAsync(user, _faceId);

    [Fact]
    public async Task AUserWithAnOpenTransactionPasses() => Assert.True(await Passes(User(transaction: Transaction.ToString())));

    [Fact]
    public async Task WithTheFaceIdPluginOffNobodyIsAsked()
    {
        _faceId.IsFaceIDPluginEnabled().Returns(false);
        Assert.True(await Passes(User(sid: null)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a number")]
    [InlineData("8")]
    public async Task ThePrincipalMustNameTheUserTheTransactionIsOf(string? sid) =>
        Assert.False(await Passes(User(sid, Transaction.ToString())));

    [Fact]
    public async Task AUserNotEnabledForFaceIdFails()
    {
        _faceId.IsUserEnabledAsync(7).Returns(false);
        Assert.False(await Passes(User(transaction: Transaction.ToString())));
    }

    [Fact]
    public async Task AUserWithNoFaceEnrolledFails()
    {
        _faceId.UserHasFaceSetAsync(7).Returns(false);
        Assert.False(await Passes(User(transaction: Transaction.ToString())));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task TheClaimMustNameAnOpenTransaction(string? transaction) => Assert.False(await Passes(User(transaction: transaction)));

    [Fact]
    public async Task ATransactionThatIsNoLongerOpenFails()
    {
        _faceId.GetUserOpenTransactionsAsync(7).Returns([]);
        Assert.False(await Passes(User(transaction: Transaction.ToString())));

        _faceId.GetUserOpenTransactionsAsync(7).Returns((List<BiometricTransaction>)null!);
        Assert.False(await Passes(User(transaction: Transaction.ToString())));
    }
}
