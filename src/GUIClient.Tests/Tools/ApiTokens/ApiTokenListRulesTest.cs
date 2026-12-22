using System;
using ClientServices.Interfaces;
using GUIClient.Tools.ApiTokens;
using JetBrains.Annotations;
using Model.Findings;
using Xunit;
using static GUIClient.Tests.Tools.ApiTokens.ApiTokenTestSupport;

namespace GUIClient.Tests.Tools.ApiTokens;

/// <summary>
/// The list's rules (T592, S77 "List"): Rotate and Revoke disabled with the reason as their tooltip (IX-4 blocked
/// action), the empty and error states as text rather than a blank grid, the status bar's counts and the time a rotation
/// lets the old token keep working.
/// </summary>
[TestSubject(typeof(ApiTokenListRules))]
public class ApiTokenListRulesTest
{
    [Fact]
    public void TestRotateNeedsAPermissionAndASelection()
    {
        Assert.Equal(ApiTokenText.NoPermission, ApiTokenListRules.RotateBlock(Token(), canManage: false));
        Assert.Equal(ApiTokenText.SelectATokenToRotate, ApiTokenListRules.RotateBlock(null, canManage: true));
        Assert.Null(ApiTokenListRules.RotateBlock(Token(), canManage: true));
    }

    [Fact]
    public void TestRotateIsBlockedWithTheServersOwnReasons()
    {
        var rotated = Token();
        rotated.ReplacedByTokenId = 9;

        Assert.Equal(ApiTokenText.SystemToken,
            ApiTokenListRules.RotateBlock(Token(scopes: ApiTokenScopes.PluginsSync), true));
        Assert.Equal(ApiTokenText.RevokedCannotRotate,
            ApiTokenListRules.RotateBlock(Token(state: ApiTokenState.Revoked), true));
        Assert.Equal(ApiTokenText.BindingLostCannotRotate,
            ApiTokenListRules.RotateBlock(Token(state: ApiTokenState.EntityDeleted), true));
        Assert.Equal(ApiTokenText.AlreadyRotated, ApiTokenListRules.RotateBlock(rotated, true));
    }

    /// <summary>A legacy token is rotated into a delegated one, and an expired one may be replaced: neither is blocked.</summary>
    [Fact]
    public void TestALegacyOrExpiredTokenMayBeRotated()
    {
        Assert.Null(ApiTokenListRules.RotateBlock(Token(legacy: true), true));
        Assert.Null(ApiTokenListRules.RotateBlock(Token(state: ApiTokenState.Expired), true));
    }

    [Fact]
    public void TestRevokeIsBlockedOnlyWithoutPermissionSelectionOrWhenAlreadyRevoked()
    {
        Assert.Equal(ApiTokenText.NoPermission, ApiTokenListRules.RevokeBlock(Token(), canManage: false));
        Assert.Equal(ApiTokenText.SelectATokenToRevoke, ApiTokenListRules.RevokeBlock(null, true));
        Assert.Equal(ApiTokenText.AlreadyRevoked, ApiTokenListRules.RevokeBlock(Token(state: ApiTokenState.Revoked), true));

        // S57: revoking the plugin-sync token is allowed — it forces a replacement.
        Assert.Null(ApiTokenListRules.RevokeBlock(Token(scopes: ApiTokenScopes.PluginsSync), true));
    }

    [Theory]
    [InlineData(ApiTokenListMode.Own, false, false, 0, false, ApiTokenListNotice.NoPermission)]
    [InlineData(ApiTokenListMode.Own, true, true, 0, false, ApiTokenListNotice.LoadFailed)]
    [InlineData(ApiTokenListMode.Own, true, false, 0, false, ApiTokenListNotice.NoTokens)]
    [InlineData(ApiTokenListMode.All, true, false, 0, false, ApiTokenListNotice.NoTokens)]
    [InlineData(ApiTokenListMode.All, true, false, 0, true, ApiTokenListNotice.NoMatch)]
    [InlineData(ApiTokenListMode.Own, true, false, 0, true, ApiTokenListNotice.NoMatch)]
    [InlineData(ApiTokenListMode.All, true, false, 3, true, ApiTokenListNotice.None)]
    public void TestTheListSaysWhyItIsEmpty(ApiTokenListMode mode, bool canManage, bool loadFailed, int count,
        bool filtered, ApiTokenListNotice expected)
    {
        Assert.Equal(expected, ApiTokenListRules.Notice(mode, canManage, loadFailed, count, filtered));
    }

    [Fact]
    public void TestTheNoticesReadAsTheSpecWordsThem()
    {
        Assert.Equal("No token matches these filters.", English(ApiTokenListRules.NoticeKey(ApiTokenListNotice.NoMatch)!));
        Assert.StartsWith("Your profile does not allow", English(ApiTokenListRules.NoticeKey(ApiTokenListNotice.NoPermission)!));
        Assert.DoesNotContain("CI", English(ApiTokenListRules.NoticeKey(ApiTokenListNotice.NoTokens)!));
        Assert.Null(ApiTokenListRules.NoticeKey(ApiTokenListNotice.LoadFailed));
    }

    [Fact]
    public void TestTheStatusBarCountsTokensAndThoseExpiringSoon()
    {
        var summary = ApiTokenListRules.Summary(
            [Token(1), Token(2, ApiTokenState.ExpiringSoon), Token(3, ApiTokenState.ExpiringSoon)], English);

        Assert.Equal("3 tokens · 2 expiring within 14 days", summary);
    }

    [Fact]
    public void TestTheOldTokenWorksUntilTheEarlierOfItsExpiryAndTheOverlap()
    {
        var token = Token();
        Assert.Equal(Now.AddHours(24), ApiTokenListRules.RotationOverlapEnd(token, Now, 24));

        token.ExpiresAt = Now.AddHours(2);
        Assert.Equal(Now.AddHours(2), ApiTokenListRules.RotationOverlapEnd(token, Now, 24));

        Assert.Equal(Now, ApiTokenListRules.RotationOverlapEnd(Token(), Now, 0));
    }
}
