using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Auditing;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.RiskIndex;
using ServerServices.Interfaces;
using ServerServices.RiskIndex.Read;
using Xunit;

namespace ServerServices.Tests.RiskIndex;

/// <summary>
/// T463 (S40 §11.4.1): the exceptional regime of the first profile. The grant counts only when made directly to the user
/// and read from the database; it opens for the first profile alone; it never changes the committee's own path; and every
/// approval and publication under it leaves an explicit entry that the audit retention does not purge.
/// </summary>
public partial class RiskIndexProfilesServiceTest
{
    private const int ExceptionHolder = 80, RoleHolder = 81, ExceptionRole = 107, ExceptionPermissionId = 950;

    private const string Why = "Implantação: o comitê de risco de TI ainda não foi instalado.";

    private IRiskIndexReadService Read => GetService<IRiskIndexReadService>();

    /// <summary>The key seeded (as <c>Data/122.sql</c> does), a user holding it directly and one holding it through a role.</summary>
    private void SeedExceptionalRegime() => SeedUnscoped(ctx =>
    {
        var view = ctx.Permissions.Single(p => p.Key == RiskIndexPermissions.View);
        var key = new Permission { Id = ExceptionPermissionId, Key = ExceptionalPublishPermission.PermissionKey, Name = "x", Description = "" };
        ctx.Permissions.Add(key);
        ctx.Roles.Add(new Role { Value = ExceptionRole, Name = "Implantation", Permissions = [view, key] });
        ctx.Users.AddRange(NewUser(ExceptionHolder, PlainRole, [view, key]), NewUser(RoleHolder, ExceptionRole));
    });

    /// <summary>A direct grant of the key to <paramref name="user"/>, made by <paramref name="actor"/>'s session.</summary>
    private Task GrantExceptionDirectlyAsync(int user, int actor = OtherAdmin) => AsActorAsync(actor, async () =>
    {
        await using var db = _dal.GetContext();
        var target = await db.Users.Include(u => u.Permissions).SingleAsync(u => u.Value == user);
        target.Permissions.Add(await db.Permissions.SingleAsync(p => p.Id == ExceptionPermissionId));
        await db.SaveChangesAsync();
    });

    private static RiskIndexExceptionalApproveRequest Exceptional(string justification = Why) => new(justification);

    private async Task<RiskIndexProfileDto> ApprovedByExceptionAsync()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();
        return await Service.ApproveByExceptionAsync(submitted.Id, Exceptional(), As(ExceptionHolder));
    }

    /// <summary>The value of a <c>settings</c> sentinel row, or null when the row is absent.</summary>
    private string? Sentinel(string name)
    {
        using var db = OpenContext();
        return db.Settings.AsNoTracking().Where(s => s.Name == name).Select(s => s.Value).SingleOrDefault();
    }

    private AuditLog[] Entries(string field)
    {
        using var db = OpenContext();
        return db.AuditLogs.AsNoTracking().Where(a => a.EntityType == nameof(RiskIndexProfile) && a.Field == field)
            .OrderBy(a => a.Id).ToArray();
    }

    // --- who may use it: the direct grant, read from the database --------------------------------------------------------

    /// <summary>The administrator flag passes the policy attribute, and approves nothing without the direct grant.</summary>
    [Fact]
    public async Task TestTheAdministratorFlagAloneIsRefused()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(submitted.Id, Exceptional(), As(AdminUser)));
        var regime = await Service.GetExceptionalRegimeAsync(As(AdminUser));

        Assert.Equal((403, RiskIndexErrors.ExceptionGrantRequired), (refusal.Status, refusal.Code));
        Assert.Equal(new RiskIndexExceptionalRegimeDto(false, false, false), regime);
        Assert.Equal(RiskIndexProfileStatus.PendingApproval, (await Service.GetAsync(submitted.Id)).Status);
    }

    /// <summary>A role's grant of the key — present in the token's claims — does not count.</summary>
    [Fact]
    public async Task TestARoleGrantOfTheKeyIsRefused()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();
        var caller = As(RoleHolder);
        Assert.True(caller.HoldsExplicitly(RiskIndexPermissions.ExceptionalPublish));

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(submitted.Id, Exceptional(), caller));

        Assert.Equal((403, RiskIndexErrors.ExceptionGrantRequired), (refusal.Status, refusal.Code));
        Assert.Equal(RiskIndexProfileStatus.PendingApproval, (await Service.GetAsync(submitted.Id)).Status);
    }

    /// <summary>A token that claims the key, with no grant in the database (a stale or forged claim), is refused.</summary>
    [Fact]
    public async Task TestATokenClaimWithoutTheDatabaseGrantIsRefused()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();
        _dal.ActingUserId = OtherAnalyst;
        var claimed = new RiskIndexCaller(OtherAnalyst, false,
            new HashSet<string> { RiskIndexPermissions.View, RiskIndexPermissions.ExceptionalPublish });

        var approve = await Refused(() => Service.ApproveByExceptionAsync(submitted.Id, Exceptional(), claimed));
        var publish = await Refused(() => Service.PublishByExceptionAsync(submitted.Id, claimed));

        Assert.Equal((403, RiskIndexErrors.ExceptionGrantRequired), (approve.Status, approve.Code));
        Assert.Equal((403, RiskIndexErrors.ExceptionGrantRequired), (publish.Status, publish.Code));
    }

    /// <summary>Without the key at all, the action refuses before reading anything (the attribute's twin).</summary>
    [Fact]
    public async Task TestACallerWithoutTheKeyIsNotPermitted()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(submitted.Id, Exceptional(), As(Approver)));

        Assert.Equal((403, RiskIndexErrors.NotPermitted), (refusal.Status, refusal.Code));
    }

    // --- what it does ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The direct grant approves the first profile with no minutes, no committee or Board reference and no approver role,
    /// marked as the exception and naming the approver; the regime then closes for everybody.
    /// </summary>
    [Fact]
    public async Task TestADirectGrantApprovesTheFirstProfileWithoutTheRite()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();
        Assert.Equal(new RiskIndexExceptionalRegimeDto(true, false, true), await Service.GetExceptionalRegimeAsync(As(ExceptionHolder)));

        var approved = await Service.ApproveByExceptionAsync(submitted.Id, Exceptional("  " + Why + "  "), As(ExceptionHolder));

        Assert.Equal((RiskIndexProfileStatus.Active, RiskIndexExceptionalRegime.GrantSource, $"user {ExceptionHolder}"),
            (approved.Status, approved.ApprovalGrantSource, approved.ApprovedBy));
        Assert.NotNull(approved.ApprovedAtUtc);
        Assert.NotNull(approved.EffectiveFrom);
        Assert.Equal("", approved.CommitteeDecisionRef);
        Assert.Null(approved.BoardApprovalRef);
        Assert.Empty(await Service.ListAttachmentsAsync(submitted.Id));

        var row = Assert.Single(await Service.ListAsync());
        Assert.Equal((RiskIndexExceptionalRegime.GrantSource, $"user {ExceptionHolder}", approved.ApprovedAtUtc),
            (row.ApprovalGrantSource, row.ApprovedBy, row.ApprovedAtUtc));
        Assert.Equal(new RiskIndexExceptionalRegimeDto(true, true, false), await Service.GetExceptionalRegimeAsync(As(ExceptionHolder)));
    }

    /// <summary>The segregation of duties is what the exception skips: even the draft's author may use it.</summary>
    [Fact]
    public async Task TestTheExceptionSkipsTheSegregationOfDuties()
    {
        SeedExceptionalRegime();
        await GrantExceptionDirectlyAsync(Author);
        var submitted = await SubmittedAsync();

        var approved = await Service.ApproveByExceptionAsync(submitted.Id, Exceptional(), As(Author));

        Assert.Equal((RiskIndexProfileStatus.Active, $"user {Author}"), (approved.Status, approved.ApprovedBy));
    }

    // --- only the first profile -----------------------------------------------------------------------------------------

    /// <summary>Once a profile was approved by exception, the next one is refused to the same holder.</summary>
    [Fact]
    public async Task TestASecondProfileIsRefusedAfterAnExceptionalApproval()
    {
        var first = await ApprovedByExceptionAsync();
        var second = await Service.CreateAsync(new RiskIndexProfileCreateRequest("v2", first.Id, null), As(Author));
        await CompletePreviewAsync(second.Id, Author);
        await Service.SubmitAsync(second.Id, new RiskIndexSubmitRequest("Second profile, after the pilot."), As(Author));

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(second.Id, Exceptional(), As(ExceptionHolder)));

        Assert.Equal((409, RiskIndexErrors.ExceptionUnavailable), (refusal.Status, refusal.Code));
        Assert.Equal(RiskIndexProfileStatus.PendingApproval, (await Service.GetAsync(second.Id)).Status);
    }

    /// <summary>A profile approved by the committee and since suspended still closes the regime: "ever approved" counts.</summary>
    [Fact]
    public async Task TestASecondProfileIsRefusedAfterARetiredCommitteeApproval()
    {
        SeedExceptionalRegime();
        var first = await SubmittedAsync();
        await AttachMinutesAsync(first.Id);
        await Service.ApproveAsync(first.Id, Approval(), As(Approver));
        await Service.RetireAsync(first.Id, new RiskIndexRetireRequest("Defect in τ", "CRTI 11"), As(Approver));
        var second = await Service.CreateAsync(new RiskIndexProfileCreateRequest("v2", first.Id, null), As(Author));
        await CompletePreviewAsync(second.Id, Author);
        await Service.SubmitAsync(second.Id, new RiskIndexSubmitRequest("Second profile, after the suspension."), As(Author));

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(second.Id, Exceptional(), As(ExceptionHolder)));

        Assert.Equal((409, RiskIndexErrors.ExceptionUnavailable), (refusal.Status, refusal.Code));
        Assert.False((await Service.GetExceptionalRegimeAsync(As(ExceptionHolder))).MayApprove);
    }

    // --- what it does not skip ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TestABlankJustificationIsRefused(string justification)
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(submitted.Id, Exceptional(justification), As(ExceptionHolder)));
        var missing = await Refused(() => Service.ApproveByExceptionAsync(submitted.Id, null!, As(ExceptionHolder)));

        Assert.Equal((400, RiskIndexErrors.JustificationRequired), (refusal.Status, refusal.Code));
        Assert.Equal(RiskIndexErrors.JustificationRequired, missing.Code);
    }

    [Fact]
    public async Task TestAnOverLongJustificationIsRefusedAndTheBoundIsAccepted()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(submitted.Id,
            Exceptional(new string('j', RiskIndexExceptionalRegime.MaxJustificationLength + 1)), As(ExceptionHolder)));
        Assert.Equal((400, RiskIndexErrors.JustificationTooLong), (refusal.Status, refusal.Code));

        var approved = await Service.ApproveByExceptionAsync(submitted.Id,
            Exceptional(new string('j', RiskIndexExceptionalRegime.MaxJustificationLength)), As(ExceptionHolder));
        Assert.Equal(RiskIndexProfileStatus.Active, approved.Status);
    }

    [Fact]
    public async Task TestOnlyAProfileAwaitingApprovalIsApprovedByException()
    {
        SeedExceptionalRegime();
        var draft = await Service.CreateAsync(new RiskIndexProfileCreateRequest("v1", null, RiskIndexPresets.Balanced), As(Author));

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(draft.Id, Exceptional(), As(ExceptionHolder)));
        var missing = await Refused(() => Service.ApproveByExceptionAsync(9999, Exceptional(), As(ExceptionHolder)));

        Assert.Equal((409, RiskIndexErrors.InvalidTransition), (refusal.Status, refusal.Code));
        Assert.Equal((404, RiskIndexErrors.ProfileNotFound), (missing.Status, missing.Code));
    }

    /// <summary>The S39 §12.4 validation is not skipped.</summary>
    [Fact]
    public async Task TestAnInvalidProfileIsRefused()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();
        SeedUnscoped(ctx => ctx.RiskIndexProfiles.Single(p => p.Id == submitted.Id).Parameters = "{ not json");

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(submitted.Id, Exceptional(), As(ExceptionHolder)));

        Assert.Equal((400, RiskIndexErrors.ProfileInvalid), (refusal.Status, refusal.Code));
        Assert.Equal(RiskIndexProfileStatus.PendingApproval, (await Service.GetAsync(submitted.Id)).Status);
    }

    // --- the committee's path is untouched ------------------------------------------------------------------------------

    /// <summary>
    /// The key changes nothing on <c>ApproveAsync</c>: the same checks, the same refusal without the committee's reference,
    /// and the same role-sourced approval — never a fall into the exception.
    /// </summary>
    [Fact]
    public async Task TestTheNormalApprovalIsUnchangedByTheKey()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();
        var without = await Service.GetApprovalEligibilityAsync(submitted.Id, As(Approver));
        await GrantExceptionDirectlyAsync(Approver);
        var with = await Service.GetApprovalEligibilityAsync(submitted.Id, As(Approver));
        Assert.Equal(without.Checks, with.Checks);
        Assert.Equal(without.GrantSource, with.GrantSource);

        var noReference = await Refused(() =>
            Service.ApproveAsync(submitted.Id, new RiskIndexApproveRequest(" ", "Board", false, null), As(Approver)));
        var holderOnly = await Refused(() => Service.ApproveAsync(submitted.Id, Approval(), As(ExceptionHolder)));
        Assert.Equal((400, RiskIndexErrors.CommitteeRefRequired), (noReference.Status, noReference.Code));
        Assert.Equal((403, RiskIndexErrors.NotPermitted), (holderOnly.Status, holderOnly.Code));

        await AttachMinutesAsync(submitted.Id);
        var approved = await Service.ApproveAsync(submitted.Id, Approval(), As(Approver));
        Assert.Equal(($"role:{ManagerRole}", "CRTI 2026-10, item 4"), (approved.ApprovalGrantSource, approved.CommitteeDecisionRef));
        Assert.Empty(Entries(RetainedAuditEntries.ExceptionalApprovalField));
    }

    // --- publication ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The holder publishes the exception profile without risk_index_approve, with its own explicit entry and the spent
    /// sentinel in the same save; a second exceptional publication, by either route, is refused.
    /// </summary>
    [Fact]
    public async Task TestTheHolderPublishesTheExceptionProfileOnce()
    {
        var approved = await ApprovedByExceptionAsync();

        var published = await Service.PublishByExceptionAsync(approved.Id, As(ExceptionHolder));
        var again = await Refused(() => Service.PublishByExceptionAsync(approved.Id, As(ExceptionHolder)));
        // The switch admits only a caller with risk_index_approve: an administrator holding the grant directly.
        await GrantExceptionDirectlyAsync(AdminUser);
        var viaSwitch = await Refused(() => Read.SetPublicationAsync(RiskIndexPublicationState.Published, As(AdminUser)));

        Assert.Equal(RiskIndexPublicationState.Published, published.State);
        Assert.Equal(RiskIndexPublicationState.Published, (await Read.GetPublicationAsync()).State);
        Assert.Equal((409, RiskIndexErrors.ExceptionPublicationSpent), (again.Status, again.Code));
        Assert.Equal((409, RiskIndexErrors.ExceptionPublicationSpent), (viaSwitch.Status, viaSwitch.Code));
        Assert.StartsWith("published by exception by user " + ExceptionHolder, Sentinel(RiskIndexSettingKeys.ExceptionPublicationSpent(approved.Id)));
        var entry = Assert.Single(Entries(RetainedAuditEntries.ExceptionalPublicationField));
        Assert.Equal((approved.Id, ExceptionHolder), (entry.EntityId, entry.UserId));
        Assert.Contains("WITHOUT the approval rite", entry.NewValue);
        Assert.Contains($"by user {ExceptionHolder} (user #{ExceptionHolder})", entry.NewValue);
    }

    /// <summary>The committee's approver is still refused: an exception profile carries no committee decision.</summary>
    [Fact]
    public async Task TestANormalApproverCannotPublishTheExceptionProfile()
    {
        await ApprovedByExceptionAsync();

        var refusal = await Refused(() => Read.SetPublicationAsync(RiskIndexPublicationState.Published, As(Approver)));

        Assert.Equal((409, RiskIndexErrors.NoApprovedProfile), (refusal.Status, refusal.Code));
        Assert.Equal(RiskIndexPublicationState.Shadow, (await Read.GetPublicationAsync()).State);
    }

    /// <summary>The holder is refused for a committee-approved profile, and when no profile is in force.</summary>
    [Fact]
    public async Task TestTheHolderCannotPublishANormalOrAbsentProfile()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();

        var absent = await Refused(() => Service.PublishByExceptionAsync(submitted.Id, As(ExceptionHolder)));
        await AttachMinutesAsync(submitted.Id);
        await Service.ApproveAsync(submitted.Id, Approval(), As(Approver));
        var normal = await Refused(() => Service.PublishByExceptionAsync(submitted.Id, As(ExceptionHolder)));

        Assert.Equal((409, RiskIndexErrors.NoApprovedProfile), (absent.Status, absent.Code));
        Assert.Equal((409, RiskIndexErrors.NotExceptionProfile), (normal.Status, normal.Code));
        Assert.Equal(RiskIndexPublicationState.Shadow, (await Read.GetPublicationAsync()).State);
    }

    /// <summary>A holder who also satisfies the committee's rule publishes a normal profile by that rule.</summary>
    [Fact]
    public async Task TestAHolderWhoIsAlsoTheCommitteePublishesANormalProfileByTheNormalRule()
    {
        SeedExceptionalRegime();
        await GrantExceptionDirectlyAsync(Approver);
        var submitted = await SubmittedAsync();
        await AttachMinutesAsync(submitted.Id);
        await Service.ApproveAsync(submitted.Id, Approval(), As(Approver));

        var published = await Read.SetPublicationAsync(RiskIndexPublicationState.Published, As(Approver));

        Assert.Equal(RiskIndexPublicationState.Published, published.State);
        Assert.Empty(Entries(RetainedAuditEntries.ExceptionalPublicationField));
    }

    /// <summary>
    /// The publication switch admits the direct grant for an exception profile (an administrator who holds it), and the
    /// administrator flag alone stays refused on both paths.
    /// </summary>
    [Fact]
    public async Task TestThePublicationSwitchAdmitsTheDirectGrantOnlyForAnExceptionProfile()
    {
        var approved = await ApprovedByExceptionAsync();

        var adminSwitch = await Refused(() => Read.SetPublicationAsync(RiskIndexPublicationState.Published, As(AdminUser)));
        var adminAction = await Refused(() => Service.PublishByExceptionAsync(approved.Id, As(AdminUser)));
        Assert.Equal((403, RiskIndexErrors.ApproverPermissionNotExplicit), (adminSwitch.Status, adminSwitch.Code));
        Assert.Equal((403, RiskIndexErrors.ExceptionGrantRequired), (adminAction.Status, adminAction.Code));

        await GrantExceptionDirectlyAsync(AdminUser);
        var published = await Read.SetPublicationAsync(RiskIndexPublicationState.Published, As(AdminUser));

        Assert.Equal(RiskIndexPublicationState.Published, published.State);
        Assert.Equal(AdminUser, Assert.Single(Entries(RetainedAuditEntries.ExceptionalPublicationField)).UserId);
    }

    /// <summary>Suspending and returning to the shadow stay the committee's: the key alone refuses both.</summary>
    [Fact]
    public async Task TestSuspensionAndShadowStayOnTheNormalRite()
    {
        var approved = await ApprovedByExceptionAsync();
        await Service.PublishByExceptionAsync(approved.Id, As(ExceptionHolder));

        var retire = await Refused(() =>
            Service.RetireAsync(approved.Id, new RiskIndexRetireRequest("Defect", "CRTI 11"), As(ExceptionHolder)));
        var shadow = await Refused(() => Read.SetPublicationAsync(RiskIndexPublicationState.Shadow, As(ExceptionHolder)));

        Assert.Equal((403, RiskIndexErrors.NotPermitted), (retire.Status, retire.Code));
        Assert.Equal((403, RiskIndexErrors.NotPermitted), (shadow.Status, shadow.Code));
        Assert.Equal(RiskIndexProfileStatus.Active, (await Service.GetAsync(approved.Id)).Status);
    }

    /// <summary>
    /// After the holder published, the committee returns the index to the shadow; the holder cannot override that by
    /// publishing again, by either route, and the committee's decision stands.
    /// </summary>
    [Fact]
    public async Task TestTheHolderCannotOverrideTheCommitteesShadow()
    {
        var approved = await ApprovedByExceptionAsync();
        await Service.PublishByExceptionAsync(approved.Id, As(ExceptionHolder));

        var shadow = await Read.SetPublicationAsync(RiskIndexPublicationState.Shadow, As(Approver));
        var action = await Refused(() => Service.PublishByExceptionAsync(approved.Id, As(ExceptionHolder)));
        await GrantExceptionDirectlyAsync(AdminUser);
        var viaSwitch = await Refused(() => Read.SetPublicationAsync(RiskIndexPublicationState.Published, As(AdminUser)));

        Assert.Equal(RiskIndexPublicationState.Shadow, shadow.State);
        Assert.Equal((409, RiskIndexErrors.ExceptionPublicationSpent), (action.Status, action.Code));
        Assert.Equal((409, RiskIndexErrors.ExceptionPublicationSpent), (viaSwitch.Status, viaSwitch.Code));
        Assert.Equal(RiskIndexPublicationState.Shadow, (await Read.GetPublicationAsync()).State);
        Assert.Single(Entries(RetainedAuditEntries.ExceptionalPublicationField));
    }

    /// <summary>
    /// The committee setting the publication of an exception profile before the holder ever published also spends it: the
    /// committee's change is recorded in the sentinel of that profile, in the same save.
    /// </summary>
    [Fact]
    public async Task TestTheCommitteesChangeBeforeTheHolderPublishesSpendsTheException()
    {
        var approved = await ApprovedByExceptionAsync();

        await Read.SetPublicationAsync(RiskIndexPublicationState.Shadow, As(Approver));
        var refusal = await Refused(() => Service.PublishByExceptionAsync(approved.Id, As(ExceptionHolder)));

        Assert.Equal((409, RiskIndexErrors.ExceptionPublicationSpent), (refusal.Status, refusal.Code));
        Assert.StartsWith("committee by user " + Approver, Sentinel(RiskIndexSettingKeys.ExceptionPublicationSpent(approved.Id)));
        Assert.Empty(Entries(RetainedAuditEntries.ExceptionalPublicationField));
        Assert.Equal(RiskIndexPublicationState.Shadow, (await Read.GetPublicationAsync()).State);
    }

    /// <summary>The committee's own path is unaffected: it publishes, shadows and republishes its profile, and writes no sentinel.</summary>
    [Fact]
    public async Task TestTheCommitteesPublicationOfItsProfileWritesNoSentinel()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();
        await AttachMinutesAsync(submitted.Id);
        await Service.ApproveAsync(submitted.Id, Approval(), As(Approver));

        await Read.SetPublicationAsync(RiskIndexPublicationState.Published, As(Approver));
        await Read.SetPublicationAsync(RiskIndexPublicationState.Shadow, As(Approver));
        var again = await Read.SetPublicationAsync(RiskIndexPublicationState.Published, As(Approver));

        Assert.Equal(RiskIndexPublicationState.Published, again.State);
        Assert.Null(Sentinel(RiskIndexSettingKeys.ExceptionPublicationSpent(submitted.Id)));
        Assert.Null(Sentinel(RiskIndexSettingKeys.ExceptionUsed));
    }

    // --- the first-profile guard under a race ---------------------------------------------------------------------------

    /// <summary>The approval claims the one-shot sentinel in the same save as the activation and the explicit entry.</summary>
    [Fact]
    public async Task TestTheApprovalClaimsTheSentinelInItsOwnSave()
    {
        var approved = await ApprovedByExceptionAsync();

        Assert.StartsWith($"profile {approved.Id} approved by exception by user {ExceptionHolder} at ",
            Sentinel(RiskIndexSettingKeys.ExceptionUsed));
    }

    /// <summary>The sentinel alone closes the regime: with it present and no profile approved, the approval is refused.</summary>
    [Fact]
    public async Task TestTheSentinelAloneClosesTheRegime()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();
        SeedUnscoped(ctx => ctx.Settings.Add(new Setting { Name = RiskIndexSettingKeys.ExceptionUsed, Value = "earlier" }));

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(submitted.Id, Exceptional(), As(ExceptionHolder)));

        Assert.Equal((409, RiskIndexErrors.ExceptionUnavailable), (refusal.Status, refusal.Code));
        Assert.Equal(new RiskIndexExceptionalRegimeDto(true, true, false), await Service.GetExceptionalRegimeAsync(As(ExceptionHolder)));
        Assert.Equal(RiskIndexProfileStatus.PendingApproval, (await Service.GetAsync(submitted.Id)).Status);
    }

    /// <summary>
    /// The race itself, interleaved by hand: a save that staged the sentinel after the read said "unused" loses to one that
    /// claimed it in between, and is mapped to exception_unavailable. That the loser's other writes roll back with it is
    /// MariaDB's transaction, proven in <c>RiskIndexExceptionalRegimeIntegrationTests</c>; this provider has none.
    /// </summary>
    [Fact]
    public async Task TestTheLoserOfARaceOnTheSentinelIsRefused()
    {
        SeedExceptionalRegime();
        Assert.False(await ServerServices.RiskIndex.Profiles.RiskIndexExceptionalRegimeRules.AnyProfileApprovedAsync(_dal, default));

        await using var loser = _dal.GetContext();
        ServerServices.RiskIndex.Profiles.RiskIndexExceptionalRegimeRules.StageClaim(loser, RiskIndexSettingKeys.ExceptionUsed, "loser");
        await using (var winner = _dal.GetContext())
        {
            ServerServices.RiskIndex.Profiles.RiskIndexExceptionalRegimeRules.StageClaim(winner, RiskIndexSettingKeys.ExceptionUsed, "winner");
            await winner.SaveChangesAsync();
        }

        var refusal = await Assert.ThrowsAsync<RiskIndexException>(() =>
            ServerServices.RiskIndex.Profiles.RiskIndexExceptionalRegimeRules.SaveClaimingAsync(loser,
                RiskIndexSettingKeys.ExceptionUsed, ServerServices.RiskIndex.Profiles.RiskIndexExceptionalRegimeRules.Unavailable,
                null, default));

        Assert.Equal((409, RiskIndexErrors.ExceptionUnavailable), (refusal.Status, refusal.Code));
        Assert.Equal("winner", Sentinel(RiskIndexSettingKeys.ExceptionUsed));
    }

    // --- the audit text cannot be forged --------------------------------------------------------------------------------

    /// <summary>A justification with a line break, a control, an invisible or a bidi character, or no letter or digit.</summary>
    [Theory]
    [InlineData("Implantação.\nApproved by the Board.")]
    [InlineData("Implantação.\r\nApproved by the Board.")]
    [InlineData("Implantação\tsem comitê")]
    [InlineData("Implantação\u2028Approved by the Board.")]
    [InlineData("Implanta\u200Bção sem comitê")]
    [InlineData("Implantação \u202Eétimoc mes")]
    [InlineData("Implantação\u0000")]
    [InlineData("....")]
    [InlineData("— — —")]
    public async Task TestAJustificationThatCouldForgeTheEntryIsRefused(string justification)
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();

        var refusal = await Refused(() => Service.ApproveByExceptionAsync(submitted.Id, Exceptional(justification), As(ExceptionHolder)));

        Assert.Equal((400, RiskIndexErrors.JustificationInvalid), (refusal.Status, refusal.Code));
        Assert.Equal(RiskIndexProfileStatus.PendingApproval, (await Service.GetAsync(submitted.Id)).Status);
        Assert.Null(Sentinel(RiskIndexSettingKeys.ExceptionUsed));
    }

    /// <summary>Plain text in any script, with accents written as combining marks, digits only or an emoji, is accepted.</summary>
    [Theory]
    [InlineData("Implantac\u0327a\u0303o sem comite\u0302")]
    [InlineData("2026")]
    [InlineData("Implantação 🚀 sem comitê")]
    public void TestOrdinaryTextIsAnAcceptableJustification(string justification) =>
        Assert.True(RiskIndexExceptionalRegime.IsAcceptableJustification(justification));

    /// <summary>The profile's name is not refused, but quoted with every control, format or separator character neutralised.</summary>
    [Fact]
    public async Task TestTheProfileNameIsNeutralisedInTheEntries()
    {
        SeedExceptionalRegime();
        var submitted = await SubmittedAsync();
        SeedUnscoped(ctx => ctx.RiskIndexProfiles.Single(p => p.Id == submitted.Id).Name = "Pilot\"\nApproved by the Board\u202E");

        await Service.ApproveByExceptionAsync(submitted.Id, Exceptional(), As(ExceptionHolder));
        await Service.PublishByExceptionAsync(submitted.Id, As(ExceptionHolder));

        foreach (var field in new[] { RetainedAuditEntries.ExceptionalApprovalField, RetainedAuditEntries.ExceptionalPublicationField })
        {
            var text = Assert.Single(Entries(field)).NewValue!;
            Assert.Contains("\"Pilot\"\uFFFDApproved by the Board\uFFFD\"", text);
            Assert.DoesNotContain('\n', text);
            Assert.DoesNotContain('\u202E', text);
        }
    }

    // --- the audit ------------------------------------------------------------------------------------------------------

    /// <summary>The explicit entry: the version, "WITHOUT the approval rite", who approved (name and id) and why.</summary>
    [Fact]
    public async Task TestTheApprovalWritesAnExplicitEntryNamingTheApprover()
    {
        var approved = await ApprovedByExceptionAsync();

        var entry = Assert.Single(Entries(RetainedAuditEntries.ExceptionalApprovalField));
        Assert.Equal((approved.Id, ExceptionHolder, AuditLogAction.Update), (entry.EntityId, entry.UserId, entry.Action));
        Assert.StartsWith($"Profile v{approved.Version} \"Pilot\" approved WITHOUT the approval rite", entry.NewValue);
        Assert.Contains($"Approved by user {ExceptionHolder} (user #{ExceptionHolder}).", entry.NewValue);
        Assert.EndsWith("Justification: " + Why, entry.NewValue);

        // The same save as the activation, and in the profile's history the product shows.
        using (var db = OpenContext())
            Assert.Contains(db.AuditLogs.AsNoTracking(), a => a.CorrelationId == entry.CorrelationId &&
                                                            a.Field == nameof(RiskIndexProfile.ApprovalGrantSource));
        Assert.Contains(await Service.GetHistoryAsync(approved.Id, 100, As(ExceptionHolder)), a => a.Id == entry.Id);
    }

    /// <summary>The retention purges the rest of the trail and keeps the two explicit entries (cf. the self-grant test).</summary>
    [Fact]
    public async Task TestTheExplicitEntriesOutliveTheAuditRetention()
    {
        var approved = await ApprovedByExceptionAsync();
        await Service.PublishByExceptionAsync(approved.Id, As(ExceptionHolder));

        Assert.True(await GetService<IAuditTrailService>().ApplyRetentionAsync(DateTime.UtcNow.AddYears(50)) > 0);

        using var db = OpenContext();
        Assert.Equal(new[] { RetainedAuditEntries.ExceptionalApprovalField, RetainedAuditEntries.ExceptionalPublicationField },
            db.AuditLogs.AsNoTracking().OrderBy(a => a.Id).Select(a => a.Field).ToArray());
        var profile = db.RiskIndexProfiles.AsNoTracking().Single(p => p.Id == approved.Id);
        Assert.Equal((RiskIndexExceptionalRegime.GrantSource, ExceptionHolder), (profile.ApprovalGrantSource, profile.ApprovedById));
    }

    /// <summary>Granting and revoking the key is recorded in <c>permission_grant_events</c>, with its author.</summary>
    [Fact]
    public async Task TestGrantingTheKeyIsRecordedWithItsAuthor()
    {
        SeedExceptionalRegime();
        await GrantExceptionDirectlyAsync(Approver, actor: OtherAdmin);
        await AsActorAsync(AdminUser, async () =>
        {
            await using var db = _dal.GetContext();
            (await db.Users.Include(u => u.Permissions).SingleAsync(u => u.Value == Approver)).Permissions.Clear();
            await db.SaveChangesAsync();
        });

        using var check = OpenContext();
        Assert.Equal(new (PermissionGrantAction, int?, int?)[]
            {
                (PermissionGrantAction.Grant, Approver, OtherAdmin), (PermissionGrantAction.Revoke, Approver, AdminUser)
            },
            check.PermissionGrantEvents.AsNoTracking()
                .Where(e => e.Kind == PermissionGrantKind.UserPermission && e.UserId == Approver &&
                            e.PermissionKey == ExceptionalPublishPermission.PermissionKey)
                .OrderBy(e => e.Id).Select(e => new { e.Action, e.UserId, e.ActorId }).AsEnumerable()
                .Select(e => (e.Action, e.UserId, e.ActorId)).ToArray());
    }
}
