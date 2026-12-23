using System.Linq;
using ClientServices.Interfaces;
using GUIClient.Tools.ApiTokens;
using JetBrains.Annotations;
using Model.Findings;
using Xunit;
using static GUIClient.Tests.Tools.ApiTokens.ApiTokenTestSupport;

namespace GUIClient.Tests.Tools.ApiTokens;

/// <summary>
/// A row of the list and the read-only detail under it (T592, S77 "List"): who the token acts as and who issued it, each
/// delegated permission and whether it is in effect, the last use, the legacy notice, and what Own mode leaves out.
/// </summary>
[TestSubject(typeof(ApiTokenDetail))]
public class ApiTokenDetailTest
{
    [Fact]
    public void TestTheHeadingNamesTheOwnerTheIssuerAndWhatItReplaces()
    {
        var token = Token();
        token.ReplacesTokenId = 77;

        var heading = ApiTokenDetail.For(token, ApiTokenListMode.All, English, Now).Heading;

        Assert.StartsWith("cmdb-sync", heading);
        Assert.Contains($"{English("ApiTokenActsAs")} svc-cmdb", heading);
        Assert.Contains($"{English("ApiTokenIssuedBy")} admin", heading);
        Assert.Contains($"{English("ApiTokenReplaces")} 77", heading);
    }

    [Fact]
    public void TestADormantPermissionIsShownAsNotInEffect()
    {
        var token = Token();
        token.DelegatedPermissions = ["hosts", "global_scope"];
        token.EffectivePermissions = ["hosts"];
        token.DormantPermissions = ["global_scope"];

        var lines = ApiTokenDetail.For(token, ApiTokenListMode.Own, English, Now).Permissions;

        Assert.Equal(["hosts", "global_scope"], lines.Select(l => l.Key));
        Assert.True(lines[0].InEffect);
        Assert.Null(lines[0].Note);
        Assert.False(lines[1].InEffect);
        Assert.Equal(English("ApiTokenDormantMSG"), lines[1].Note);
    }

    [Fact]
    public void TestALegacyTokenCarriesTheNoticeInsteadOfAPermissionList()
    {
        var detail = ApiTokenDetail.For(Token(legacy: true), ApiTokenListMode.All, English, Now);

        Assert.True(detail.IsLegacy);
        Assert.Equal(English("ApiTokenLegacyMSG"), detail.LegacyNotice);
        Assert.Empty(detail.Permissions);

        Assert.False(ApiTokenDetail.For(Token(), ApiTokenListMode.All, English, Now).IsLegacy);
    }

    [Fact]
    public void TestTheLastUseNamesTheAddressOrSaysNeverUsed()
    {
        Assert.Equal(English("ApiTokenNeverUsed"), ApiTokenDetail.For(Token(), ApiTokenListMode.Own, English, Now).Usage);

        var used = Token();
        used.LastUsedAt = Now.AddDays(-4);
        used.LastUsedIp = "192.0.2.25";
        var usage = ApiTokenDetail.For(used, ApiTokenListMode.Own, English, Now).Usage;

        Assert.Contains(English("ApiTokenLastUsedFrom"), usage);
        Assert.Contains("192.0.2.25", usage);
    }

    /// <summary>Own mode shows no per-token rate limit (S77 "List").</summary>
    /// <summary>T596: both modes show the networks a token is accepted from, so its owner sees the restriction too.</summary>
    [Theory]
    [InlineData(ApiTokenListMode.Own)]
    [InlineData(ApiTokenListMode.All)]
    public void TestARestrictedTokenListsItsAllowedNetworks(ApiTokenListMode mode)
    {
        var token = Token();
        token.AllowedNetworks = ["192.0.2.0/24", "2001:db8::/32"];

        var detail = ApiTokenDetail.For(token, mode, English, Now);

        Assert.True(detail.HasNetworks);
        Assert.Equal("Accepted only from: 192.0.2.0/24, 2001:db8::/32", detail.Networks);
    }

    [Fact]
    public void TestAnUnrestrictedTokenShowsNoNetworkLine()
    {
        var detail = ApiTokenDetail.For(Token(), ApiTokenListMode.All, English, Now);

        Assert.False(detail.HasNetworks);
        Assert.Null(detail.Networks);
    }

    [Fact]
    public void TestOnlyTheAdministrationShowsTheRateLimit()
    {
        var token = Token();
        token.RateLimitPerMinute = 120;

        Assert.Null(ApiTokenDetail.For(token, ApiTokenListMode.Own, English, Now).RateLimit);
        Assert.Equal($"{English("ApiTokenRateLimit")}: 120", ApiTokenDetail.For(token, ApiTokenListMode.All, English, Now).RateLimit);
    }

    [Fact]
    public void TestTheSystemTokenNotesTheForcedReplacementOnRevoke()
    {
        Assert.Equal(English("ApiTokenSystemRevokedMSG"),
            ApiTokenDetail.For(Token(scopes: ApiTokenScopes.PluginsSync), ApiTokenListMode.All, English, Now).SystemNote);
        Assert.Null(ApiTokenDetail.For(Token(), ApiTokenListMode.All, English, Now).SystemNote);
    }

    // ---------------------------------------------------------------- the row

    [Fact]
    public void TestARowReadsAsTheGridShowsIt()
    {
        var token = Token(scopes: [ApiTokenScopes.HostsRead, ApiTokenScopes.HostsWrite]);
        token.EntityName = "Application A";

        var row = new ApiTokenRow(token, English, Now);

        Assert.Equal("hosts:read, hosts:write", row.ScopesText);
        Assert.Equal("Application A", row.EntityText);
        Assert.Equal("svc-cmdb", row.OwnerText);
        Assert.Equal(English("ApiTokenStateActive"), row.StateText);
        Assert.True(row.Look.IsSuccess);
        Assert.Equal(token.ExpiresAt!.Value.ToLocalTime().ToString("d"), row.ExpiresText);
    }

    [Fact]
    public void TestAnUnboundRowWithoutExpiryShowsDashAndNoExpiry()
    {
        var token = Token();
        token.ExpiresAt = null;

        var row = new ApiTokenRow(token, English, Now);

        Assert.Equal("—", row.EntityText);
        Assert.Equal(English("ApiTokenNoExpiry"), row.ExpiresText);
    }
}
