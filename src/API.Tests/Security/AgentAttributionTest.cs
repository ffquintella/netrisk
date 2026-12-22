using System.Collections.Generic;
using System.Security.Claims;
using DAL.Context;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Model.Agents;
using Model.Findings;
using ServerServices.Security;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T591 (S77 threat model, repudiation): a write made with an API token is recorded as its owner via the token's key id,
/// <c>"&lt;login&gt; via api token &lt;keyId&gt;"</c>, whatever agent header the request carries. The key id is read only
/// from a token identity, so no other scheme can claim one. [R] tests were seen failing; the others pin what already held.
/// </summary>
[TestSubject(typeof(AgentAttribution))]
public class AgentAttributionTest
{
    private const string KeyId = "0123456789abcdef";
    private const string Registration = "Qm9vdHN0cmFwSWQxMjM0NQ";

    private static HttpContext Request(string login, string authenticationType, string? keyId, string? agentHeader)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, login), new(ClaimTypes.Sid, "1") };
        if (keyId is not null) claims.Add(new Claim(ApiTokenClaims.KeyIdClaimType, keyId));

        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType)) };
        if (agentHeader is not null) http.Request.Headers[AgentContextHeader.Name] = agentHeader;
        return http;
    }

    /// <summary>[R] A token request is recorded via its key id, and an agent header on it is ignored for the actor.</summary>
    [Fact]
    public void TestATokenRequestIsRecordedViaItsKeyId()
    {
        Assert.Equal("ana via api token " + KeyId,
            AgentAttribution.AuditActor(Request("ana", ApiTokenClaims.SchemeName, KeyId, null)));
        Assert.Equal("ana via api token " + KeyId,
            AgentAttribution.AuditActor(Request("ana", ApiTokenClaims.SchemeName, KeyId, Registration)));
    }

    /// <summary>A key id claim on any other identity is ignored: a person's request stays the person, or via their agent.</summary>
    [Fact]
    public void TestAKeyIdOutsideATokenIdentityIsIgnored()
    {
        Assert.Equal("ana", AgentAttribution.AuditActor(Request("ana", "Bearer", KeyId, null)));
        Assert.Equal("ana via agent " + Registration, AgentAttribution.AuditActor(Request("ana", "Bearer", KeyId, Registration)));
    }

    /// <summary>A malformed key id is not written into the trail; the login alone is.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("NOT-HEX")]
    [InlineData("0123456789abcdef via agent x")]
    public void TestAMalformedKeyIdLeavesTheLogin(string keyId)
    {
        Assert.Equal("ana", AgentAttribution.AuditActor(Request("ana", ApiTokenClaims.SchemeName, keyId, null)));
    }

    /// <summary>[R] The login is kept whole within the column; the annotation is what gets cut.</summary>
    [Fact]
    public void TestTheLoginIsKeptWholeWithinTheColumn()
    {
        var login = new string('a', 60);

        var actor = AgentAttribution.AuditActor(Request(login, ApiTokenClaims.SchemeName, KeyId, null));

        Assert.Equal(64, actor.Length);
        Assert.StartsWith(login, actor);
    }

    /// <summary>An anonymous request is the system, key id or not.</summary>
    [Fact]
    public void TestAnAnonymousRequestIsTheSystem()
    {
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ApiTokenClaims.KeyIdClaimType, KeyId)]));

        Assert.Equal(AuditableContext.SystemActor, AgentAttribution.AuditActor(http));
    }
}
