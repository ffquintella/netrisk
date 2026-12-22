using System.Linq;
using System.Reflection;
using GUIClient.Tools.ApiTokens;
using JetBrains.Annotations;
using Material.Icons;
using Model.Findings;
using Model.Plugins;
using Xunit;
using static GUIClient.Tests.Tools.ApiTokens.ApiTokenTestSupport;

namespace GUIClient.Tests.Tools.ApiTokens;

/// <summary>
/// How a token's state reads in the list (T592, S77 "List"): an icon whose shape and class carry the tone and a localized
/// word beside it, never colour alone (ui-standard §2.6); legacy and the plugin-sync token named as such.
/// </summary>
[TestSubject(typeof(ApiTokenStatePresentation))]
public class ApiTokenStatePresentationTest
{
    [Theory]
    [InlineData(ApiTokenState.Active, ApiTokenStateTone.Success, "ApiTokenStateActive")]
    [InlineData(ApiTokenState.ExpiringSoon, ApiTokenStateTone.Caution, "ApiTokenStateExpiringSoon")]
    [InlineData(ApiTokenState.Expired, ApiTokenStateTone.Error, "ApiTokenStateExpired")]
    [InlineData(ApiTokenState.Revoked, ApiTokenStateTone.Error, "ApiTokenStateRevoked")]
    [InlineData(ApiTokenState.OwnerDisabled, ApiTokenStateTone.Error, "ApiTokenStateOwnerDisabled")]
    [InlineData(ApiTokenState.EntityDeleted, ApiTokenStateTone.Error, "ApiTokenStateEntityDeleted")]
    public void TestEachStateHasItsToneAndWord(ApiTokenState state, ApiTokenStateTone tone, string key)
    {
        var look = ApiTokenStatePresentation.For(Token(state: state), Now);

        Assert.Equal(tone, look.Tone);
        Assert.Equal(key, look.LabelKey);
    }

    [Fact]
    public void TestEveryToneHasADistinctIconShapeAndADefinedClass()
    {
        var looks = new[] { ApiTokenState.Active, ApiTokenState.ExpiringSoon, ApiTokenState.Revoked }
            .Select(s => ApiTokenStatePresentation.For(Token(state: s), Now)).ToList();

        Assert.Equal(3, looks.Select(l => l.Icon).Distinct().Count());
        Assert.Equal(["successIcon", "cautionIcon", "errorIcon"], looks.Select(l => l.IconClass));
    }

    [Fact]
    public void TestAUsableLegacyTokenIsNamedLegacy()
    {
        var look = ApiTokenStatePresentation.For(Token(legacy: true), Now);

        Assert.Equal(ApiTokenStateTone.Caution, look.Tone);
        Assert.Equal(ApiTokenText.StateLegacy, look.LabelKey);
    }

    [Fact]
    public void TestARevokedLegacyTokenIsRevokedNotLegacy()
    {
        Assert.Equal(ApiTokenText.StateRevoked,
            ApiTokenStatePresentation.For(Token(state: ApiTokenState.Revoked, legacy: true), Now).LabelKey);
    }

    [Fact]
    public void TestThePluginSyncTokenIsNamedSystemByScopeOrName()
    {
        var byScope = Token(scopes: ApiTokenScopes.PluginsSync);
        var byName = Token(name: PluginSyncToken.TokenName);

        Assert.True(ApiTokenStatePresentation.IsSystemToken(byScope));
        Assert.True(ApiTokenStatePresentation.IsSystemToken(byName));
        Assert.False(ApiTokenStatePresentation.IsSystemToken(Token()));
        Assert.Equal(ApiTokenText.StateSystem, ApiTokenStatePresentation.For(byScope, Now).LabelKey);
    }

    /// <summary>An older API sends no state: it is worked out from the dates rather than shown as Active.</summary>
    [Fact]
    public void TestWithoutAStateItIsWorkedOutFromTheDates()
    {
        var revoked = Token(state: null);
        revoked.RevokedAt = Now.AddHours(-1);
        var soon = Token(state: null);
        soon.ExpiresAt = Now.AddDays(3);

        Assert.Equal(ApiTokenText.StateRevoked, ApiTokenStatePresentation.For(revoked, Now).LabelKey);
        Assert.Equal(ApiTokenText.StateExpiringSoon, ApiTokenStatePresentation.For(soon, Now).LabelKey);
    }

    /// <summary>
    /// Every key the token screens' logic names exists, with a value, in all three resource files — the keys are passed
    /// through a localizer function here, which <c>LocalizationCoverageTest</c>'s <c>Localizer["…"]</c> scan cannot see.
    /// </summary>
    [Fact]
    public void TestEveryKeyTheTokenScreensNameIsInAllThreeResourceFiles()
    {
        var keys = typeof(ApiTokenText).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true, FieldType.Name: "String" }).Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        Assert.True(keys.Count > 40, "ApiTokenText is not being read");

        var missing = (from file in ResourceFiles from key in keys where !Declares(file, key) select $"{file}: {key}")
            .ToList();
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    /// <summary>The catalogue's description keys, which wave B (T587) left out of the resource files.</summary>
    [Fact]
    public void TestEveryScopeDescriptionKeyIsInAllThreeResourceFiles()
    {
        var missing = (from file in ResourceFiles
            from scope in ApiTokenScopeCatalog.Entries
            where !Declares(file, scope.DescriptionKey)
            select $"{file}: {scope.DescriptionKey}").ToList();

        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }
}
