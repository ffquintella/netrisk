using System;
using System.Globalization;
using System.Linq;
using ClientServices.Interfaces;
using GUIClient.Tools.ApiTokens;
using JetBrains.Annotations;
using Model.Entities;
using Model.Findings;
using Xunit;
using static GUIClient.Tests.Tools.ApiTokens.ApiTokenTestSupport;

namespace GUIClient.Tests.Tools.ApiTokens;

/// <summary>
/// The issue dialog's form (T592, S77 "Issue dialog"): which scopes it offers and why one is disabled, the permissions a
/// chosen scope locks in, global scope and the entity binding, the expiry ceiling, what keeps Issue disabled (each said
/// as a sentence) and the request it sends.
/// </summary>
[TestSubject(typeof(ApiTokenIssueForm))]
public class ApiTokenIssueFormTest
{
    private static readonly DateTime Today = new(2026, 12, 22);

    private static ApiTokenIssueForm Form(ApiTokenListMode mode = ApiTokenListMode.Own, bool global = false,
        params string[] keys)
    {
        var form = new ApiTokenIssueForm(mode, English, () => Today);
        form.Load(Catalog(), Delegable(global, keys.Length == 0 ? ["hosts", "hosts_create", "asset"] : keys));
        return form;
    }

    private static void Choose(ApiTokenIssueForm form, params string[] scopes)
    {
        foreach (var name in scopes) form.Scopes.Single(s => s.Name == name).IsSelected = true;
    }

    private static ApiTokenIssueForm Valid(ApiTokenListMode mode = ApiTokenListMode.Own, bool global = false)
    {
        var form = Form(mode, global);
        form.Name = "cmdb-sync";
        Choose(form, ApiTokenScopes.HostsRead);
        return form;
    }

    [Fact]
    public void TestOnlyScopesOfferedAtIssuanceAreListedWithTheirLocalizedDescription()
    {
        var form = Form();

        Assert.DoesNotContain(form.Scopes, s => s.Name is ApiTokenScopes.RisksRead or ApiTokenScopes.PluginsSync);
        Assert.Equal(English("ApiTokenScopeHostsReadDesc"), form.Scopes.Single(s => s.Name == ApiTokenScopes.HostsRead).Description);
    }

    [Fact]
    public void TestAFreshFormSaysWhatIsMissingAndExpiresOnTheDefaultLifetime()
    {
        var form = Form();

        Assert.False(form.IsValid);
        Assert.Contains(English("TokenNeedsANameMSG"), form.Problems);
        Assert.Contains(English("TokenNeedsAScopeMSG"), form.Problems);
        Assert.Equal(Today.AddDays(90), form.ExpiryDate!.Value.Date);
    }

    /// <summary>
    /// T719 (S82 D10): <c>entities:move</c> only widens <c>entities:write</c>, so choosing it alone keeps Issue disabled and
    /// says which scope it needs; choosing <c>entities:write</c> too clears it. The server refuses the same request.
    /// </summary>
    [Fact]
    public void TestTheMoveScopeNeedsTheWriteScope()
    {
        var form = Form(keys: ["asset", EntityPermissions.Manage]);
        form.Name = "cmdb-mover";
        var problem = string.Format(CultureInfo.CurrentCulture, English("ApiTokenScopeNeedsScopeMSG"), "entities:move",
            ApiTokenScopes.EntitiesWrite);

        Choose(form, "entities:move");
        Assert.False(form.IsValid);
        Assert.Contains(problem, form.Problems);
        Assert.Equal(English("ApiTokenScopeEntitiesMoveDesc"), form.Scopes.Single(s => s.Name == "entities:move").Description);

        Choose(form, ApiTokenScopes.EntitiesWrite);
        Assert.DoesNotContain(problem, form.Problems);
        Assert.True(form.IsValid);
    }

    /// <summary>A scope whose permission the owner lacks is shown disabled with the reason, not hidden (S77).</summary>
    [Fact]
    public void TestAScopeTheOwnerCannotUseIsDisabledWithTheReason()
    {
        var form = Form(keys: ["hosts"]);
        var write = form.Scopes.Single(s => s.Name == ApiTokenScopes.HostsWrite);

        Assert.False(write.IsAvailable);
        Assert.Contains("hosts:write", write.UnavailableReason);
        Assert.Contains("hosts_create", write.UnavailableReason);

        write.IsSelected = true;
        Assert.False(write.IsSelected);
    }

    [Fact]
    public void TestAChosenScopeLocksInTheKeysItNeeds()
    {
        var form = Valid();
        Choose(form, ApiTokenScopes.HostsWrite);

        Assert.Equal(["hosts", "hosts_create"], form.Permissions.Select(p => p.Key));
        Assert.All(form.Permissions, p => Assert.True(p.IsLocked));
        Assert.Contains("hosts:read", form.Permissions.Single(p => p.Key == "hosts").NeededBy);
        Assert.Contains("hosts:write", form.Permissions.Single(p => p.Key == "hosts").NeededBy);
        Assert.Equal(["hosts", "hosts_create"], form.BuildRequest(Today.AddHours(9)).Permissions);
    }

    [Fact]
    public void TestTheExpiryMustBeChosenInTheFutureAndWithinTheCeiling()
    {
        var form = Valid();

        form.ExpiryDate = null;
        Assert.Contains(English("ApiTokenExpiryRequiredMSG"), form.Problems);

        form.ExpiryDate = Today;
        Assert.Contains(English("ApiTokenExpiryInPastMSG"), form.Problems);

        form.ExpiryDate = Today.AddDays(181);
        Assert.Contains(string.Format(English("ApiTokenExpiryTooFarMSG"), 180), form.Problems);

        form.ExpiryDate = Today.AddDays(180);
        Assert.True(form.IsValid, string.Join("; ", form.Problems));
    }

    /// <summary>The chosen date at the time of day it is now: on the ceiling's day it is the ceiling, never past it.</summary>
    [Fact]
    public void TestTheRequestExpiresOnTheChosenDayAtTheCurrentTime()
    {
        var form = Valid();
        form.ExpiryDate = Today.AddDays(180);
        var now = Today.AddHours(9).AddMinutes(30);

        var expires = form.BuildRequest(now).ExpiresAt!.Value;

        Assert.Equal(DateTimeKind.Utc, expires.Kind);
        // Across a daylight-saving change the local day-and-time may land an hour past now + 180 days: it is held there.
        var ceiling = now.ToUniversalTime().AddDays(180);
        var chosen = now.AddDays(180).ToUniversalTime();
        Assert.Equal(chosen < ceiling ? chosen : ceiling, expires);
    }

    [Fact]
    public void TestGlobalScopeIsOfferedOnlyWhenDelegableAndUnbound()
    {
        Assert.False(Valid(global: false).IsGlobalScopeOffered);

        var form = Valid(global: true);
        Assert.True(form.IsGlobalScopeOffered);
        form.GlobalScope = true;
        Assert.Contains(GlobalScopePermission.PermissionKey, form.BuildRequest(Today).Permissions!);

        form.NoBinding = false;
        form.SelectedEntity = new ApiTokenEntityChoice(12, "Application A");
        Assert.False(form.IsGlobalScopeOffered);
        Assert.DoesNotContain(GlobalScopePermission.PermissionKey, form.BuildRequest(Today).Permissions!);
    }

    [Fact]
    public void TestABindingNeedsAnEntityAndIsSent()
    {
        var form = Valid();
        form.NoBinding = false;
        Assert.Contains(English("ApiTokenBindingRequiredMSG"), form.Problems);

        form.SelectedEntity = new ApiTokenEntityChoice(12, "Application A");
        Assert.True(form.IsValid);
        Assert.Equal(12, form.BuildRequest(Today).EntityId);

        form.NoBinding = true;
        Assert.Null(form.BuildRequest(Today).EntityId);
    }

    [Fact]
    public void TestOnlyTheAdministrationNamesTheOwner()
    {
        var own = Valid();
        own.SelectedOwner = new ApiTokenOwnerChoice(9, "svc-cmdb");
        Assert.Null(own.BuildRequest(Today).ActsAsUserId);

        var all = Valid(ApiTokenListMode.All);
        all.SelectedOwner = null;
        Assert.Contains(English("ApiTokenOwnerRequiredMSG"), all.Problems);
        all.SelectedOwner = new ApiTokenOwnerChoice(9, "svc-cmdb");
        Assert.Equal(9, all.BuildRequest(Today).ActsAsUserId);
    }

    /// <summary>The handler re-checks (IX-4): an invalid form never becomes a request, whatever the button said.</summary>
    [Fact]
    public void TestAnInvalidFormBuildsNoRequest()
    {
        Assert.Throws<InvalidOperationException>(() => Form().BuildRequest(Today));
    }

    [Fact]
    public void TestTheNameIsTrimmedAndTheScopesSentInCatalogueOrder()
    {
        var form = Valid();
        form.Name = "  cmdb-sync  ";
        Choose(form, ApiTokenScopes.EntitiesRead);

        var request = form.BuildRequest(Today);

        Assert.Equal("cmdb-sync", request.Name);
        Assert.Equal([ApiTokenScopes.EntitiesRead, ApiTokenScopes.HostsRead], request.Scopes);
    }

    /// <summary>Choosing another owner reloads what may be delegated: a scope they cannot use is unchosen, not kept.</summary>
    [Fact]
    public void TestReloadingForAnotherOwnerDropsAScopeTheyCannotUse()
    {
        var form = Valid();
        Choose(form, ApiTokenScopes.HostsWrite);

        form.Load(Catalog(), Delegable(false, "hosts"));

        Assert.False(form.Scopes.Single(s => s.Name == ApiTokenScopes.HostsWrite).IsSelected);
        Assert.True(form.Scopes.Single(s => s.Name == ApiTokenScopes.HostsRead).IsSelected);
        Assert.Equal(["hosts"], form.Permissions.Select(p => p.Key));
    }

    [Fact]
    public void TestTheCeilingHintNamesThePolicy()
    {
        Assert.Equal(string.Format(English("ApiTokenExpiryTooFarMSG"), 180), Form().ExpiryHint);
    }

    // ---------------------------------------------------------------- "This token will be able to"

    [Fact]
    public void TestThePreviewListsEachScopeTheReachAndTheExpiry()
    {
        var form = Valid();
        form.OwnerName = "Service CMDB";
        Choose(form, ApiTokenScopes.HostsWrite);

        var lines = form.PreviewLines;

        Assert.Equal(English("ApiTokenScopeHostsReadDesc"), lines[0]);
        Assert.Equal(English("ApiTokenScopeHostsWriteDesc"), lines[1]);
        Assert.Equal(string.Format(English("ApiTokenPreviewOwnerScopeMSG"), "Service CMDB"), lines[2]);
        Assert.Equal(string.Format(English("ApiTokenPreviewNothingElseMSG"), Today.AddDays(90).ToString("d")), lines[3]);
    }

    [Fact]
    public void TestThePreviewNamesTheBoundEntityOrTheGlobalReach()
    {
        var bound = Valid(global: true);
        bound.NoBinding = false;
        bound.SelectedEntity = new ApiTokenEntityChoice(12, "Application A");
        Assert.Contains(string.Format(English("ApiTokenPreviewBoundMSG"), "Application A"), bound.PreviewLines);

        var global = Valid(global: true);
        global.GlobalScope = true;
        Assert.Contains(English("ApiTokenPreviewGlobalMSG"), global.PreviewLines);
    }

    [Fact]
    public void TestWithoutAScopeThePreviewIsEmpty()
    {
        Assert.Empty(Form().PreviewLines);
    }
}
