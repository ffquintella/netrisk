using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T611 (S79 D3.6): the <c>RequireValidFaceIdTransaction</c> policy still asks for a face after its rule moved to
/// <see cref="FaceIdTransactionCheck"/>, which the plugin data reader shares. Each condition of the rule has its own test in
/// <c>FaceIdTransactionCheckTest</c>; this one is about the policy being connected to it.
/// </summary>
[TestSubject(typeof(FaceIdTransactionCheck))]
public class FaceIdTransactionPolicyTest
{
    private static readonly Guid Transaction = Guid.NewGuid();

    private readonly IFaceIDService _faceId = Substitute.For<IFaceIDService>();

    public FaceIdTransactionPolicyTest()
    {
        _faceId.IsFaceIDPluginEnabled().Returns(true);
        _faceId.IsUserEnabledAsync(7).Returns(true);
        _faceId.UserHasFaceSetAsync(7).Returns(true);
        _faceId.GetUserOpenTransactionsAsync(7).Returns([new BiometricTransaction { TransactionId = Transaction }]);
    }

    private async Task<bool> Admits(string? transaction)
    {
        var type = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        var provider = (IAuthorizationPolicyProvider)Activator.CreateInstance(type,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(), _faceId,
            Substitute.For<IPluginsService>())!;
        var policy = await provider.GetPolicyAsync("RequireValidFaceIdTransaction");
        var requirement = Assert.Single(policy!.Requirements.OfType<AssertionRequirement>());

        var claims = new List<Claim> { new(ClaimTypes.Sid, "7") };
        if (transaction is not null) claims.Add(new Claim(FaceIdTransactionCheck.TransactionClaim, transaction));
        var context = new AuthorizationHandlerContext([requirement], new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")), null);
        await requirement.HandleAsync(context);
        return context.HasSucceeded;
    }

    [Fact]
    public async Task OnlyAnOpenTransactionOfTheUserPasses()
    {
        Assert.True(await Admits(Transaction.ToString()));
        Assert.False(await Admits(null));
        Assert.False(await Admits(Guid.NewGuid().ToString()));
    }

    [Fact]
    public async Task WithTheFaceIdPluginOffThePolicyAsksForNothing()
    {
        _faceId.IsFaceIDPluginEnabled().Returns(false);
        Assert.True(await Admits(null));
    }
}
