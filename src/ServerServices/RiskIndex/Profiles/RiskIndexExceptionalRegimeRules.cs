using System.Globalization;
using DAL.Auditing;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.RiskIndex;
using ServerServices.RiskIndex.Read;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.RiskIndex.Profiles;

/// <summary>
/// The exceptional regime of the first profile (S40 §11.4.1; T463), shared by the profile service (approval, publication)
/// and by <c>RiskIndexReadService.SetPublicationAsync</c>. Every rule here reads the database, never the token: the grant is
/// <c>permission_to_user</c> only, and "no profile was ever approved" is read outside the caller's entity scope.
/// </summary>
internal static class RiskIndexExceptionalRegimeRules
{
    /// <summary>
    /// The first-profile predicate: the exception was used (<see cref="RiskIndexSettingKeys.ExceptionUsed"/>), or some
    /// profile was ever approved — it carries an approval date, or is (or was) active. Unscoped, so a caller's scope can
    /// neither hide an approved profile nor reveal one. A read only: the approval's own save claims the sentinel.
    /// </summary>
    public static async Task<bool> AnyProfileApprovedAsync(IDalService dalService, CancellationToken ct)
    {
        await using var db = dalService.GetContext(withIdentity: false, bypassEntityScope: true);
        return await db.Settings.AsNoTracking().AnyAsync(s => s.Name == RiskIndexSettingKeys.ExceptionUsed, ct) ||
               await db.RiskIndexProfiles.AsNoTracking().AnyAsync(p => p.ApprovedAt != null ||
                   p.Status == RiskIndexProfileStatus.Active || p.Status == RiskIndexProfileStatus.Retired, ct);
    }

    /// <summary>Stages the insert of a sentinel row in <paramref name="db"/>'s save (see <see cref="SaveClaimingAsync"/>).</summary>
    public static void StageClaim(NRDbContext db, string sentinel, string value) =>
        db.Settings.Add(new Setting { Name = sentinel, Value = value });

    /// <summary>
    /// Saves a change that staged the insert of <paramref name="sentinel"/>. <c>settings.name</c> is the PRIMARY KEY, so of
    /// two saves racing past the same check one collides and its whole transaction rolls back; that loser gets
    /// <paramref name="taken"/>. A revision conflict is <paramref name="onConcurrency"/>; any other failure is rethrown.
    /// </summary>
    public static async Task SaveClaimingAsync(NRDbContext db, string sentinel, Func<RiskIndexException> taken,
        Func<RiskIndexException>? onConcurrency, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException) when (onConcurrency is not null)
        {
            throw onConcurrency();
        }
        catch (Exception ex) when (ex is not DbUpdateConcurrencyException and not OperationCanceledException)
        {
            // MariaDB reports the collision as a DbUpdateException (1062 on PRIMARY), the in-memory provider otherwise; the
            // sentinel being there now, whoever wrote it, is what makes this save the loser. Anything else is rethrown.
            if (await db.Settings.AsNoTracking().AnyAsync(s => s.Name == sentinel, ct)) throw taken();
            throw;
        }
    }

    public static RiskIndexException Unavailable() =>
        RiskIndexException.Conflict(RiskIndexErrors.ExceptionUnavailable,
            "A profile has already been approved: the exceptional regime was for the first profile only.");

    public static RiskIndexException PublicationSpent() =>
        RiskIndexException.Conflict(RiskIndexErrors.ExceptionPublicationSpent,
            "This profile was already published by exception, or the committee has since set its publication: any further " +
            "change of its publication is the committee's.");

    /// <summary>
    /// Whether the exception profile's one publication is spent: its sentinel, or its retention-exempt explicit entry
    /// (which a sentinel removed by hand would not erase).
    /// </summary>
    public static async Task<bool> PublicationSpentAsync(NRDbContext db, int profileId, CancellationToken ct) =>
        await db.Settings.AsNoTracking().AnyAsync(s => s.Name == RiskIndexSettingKeys.ExceptionPublicationSpent(profileId), ct) ||
        await db.AuditLogs.AsNoTracking().AnyAsync(a => a.EntityType == RetainedAuditEntries.ProfileEntityType &&
            a.EntityId == profileId && a.Field == RetainedAuditEntries.ExceptionalPublicationField, ct);

    /// <summary>
    /// The committee's side of the once-only rule: when its change of the publication meets an exception profile in force,
    /// the same save spends that profile's exceptional publication. Returns the staged sentinel, or null.
    /// </summary>
    public static async Task<string?> StageCommitteeSpendAsync(NRDbContext db, int committeeUserId, CancellationToken ct)
    {
        var active = await ActiveAsync(db, ct);
        if (active is null || !RiskIndexExceptionalRegime.IsExceptionGrantSource(active.ApprovalGrantSource)) return null;
        var sentinel = RiskIndexSettingKeys.ExceptionPublicationSpent(active.Id);
        if (await db.Settings.AsNoTracking().AnyAsync(s => s.Name == sentinel, ct)) return null;
        StageClaim(db, sentinel, Stamp("committee", committeeUserId));
        return sentinel;
    }

    /// <summary>What a sentinel row says: who claimed it, and when (UTC).</summary>
    public static string Stamp(string what, int userId) =>
        $"{what} by user {userId.ToString(CultureInfo.InvariantCulture)} at {DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)}";

    private static Task<RiskIndexProfile?> ActiveAsync(NRDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return db.RiskIndexProfiles.AsNoTracking()
            .Where(p => p.Status == RiskIndexProfileStatus.Active && (p.RetiredAt == null || p.RetiredAt > now))
            .OrderByDescending(p => p.EffectiveFrom).ThenByDescending(p => p.Version).FirstOrDefaultAsync(ct);
    }

    /// <summary>Whether the user holds <c>risk_index_exceptional_publish</c> as a direct grant.</summary>
    public static Task<bool> HoldsGrantAsync(IDalService dalService, int userId, CancellationToken ct) =>
        RiskIndexExplicitPermission.HeldDirectlyAsync(dalService, userId, RiskIndexPermissions.ExceptionalPublish, ct);

    public static async Task RequireGrantAsync(IDalService dalService, int userId, CancellationToken ct)
    {
        if (await HoldsGrantAsync(dalService, userId, ct)) return;
        throw RiskIndexException.Forbidden(RiskIndexErrors.ExceptionGrantRequired,
            "risk_index_exceptional_publish must be granted to you directly; a role, the administrator flag or a token " +
            "claim does not count.");
    }

    /// <summary>
    /// The approver's justification, trimmed: mandatory, at most the regime's bound, and safe to quote in the audit text
    /// (<see cref="RiskIndexExceptionalRegime.IsAcceptableJustification"/>).
    /// </summary>
    public static string Justification(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw RiskIndexException.BadRequest(RiskIndexErrors.JustificationRequired,
                "An approval without the rite gives its justification.");
        if (trimmed.Length > RiskIndexExceptionalRegime.MaxJustificationLength)
            throw RiskIndexException.BadRequest(RiskIndexErrors.JustificationTooLong,
                $"The justification is at most {RiskIndexExceptionalRegime.MaxJustificationLength} characters.");
        return RiskIndexExceptionalRegime.IsAcceptableJustification(trimmed)
            ? trimmed
            : throw RiskIndexException.BadRequest(RiskIndexErrors.JustificationInvalid,
                "The justification is one line of text with a letter or a digit, and no control or invisible formatting " +
                "character.");
    }

    /// <summary>A name as the audit text quotes it: every control, format or line-separator character becomes U+FFFD.</summary>
    public static string Neutralised(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
            builder.Append(RiskIndexExceptionalRegime.IsUnsafeInAuditText(rune) ? System.Text.Rune.ReplacementChar : rune);
        return builder.ToString();
    }

    /// <summary>"Name (user #id)": who acted, as the audit entry names them.</summary>
    public static async Task<string> UserLabelAsync(NRDbContext db, int? userId, CancellationToken ct)
    {
        if (userId is not { } id) return "an unknown user";
        var name = await db.Users.AsNoTracking().Where(u => u.Value == id).Select(u => u.Name).FirstOrDefaultAsync(ct);
        var number = id.ToString(CultureInfo.InvariantCulture);
        return $"{(string.IsNullOrWhiteSpace(name) ? "#" + number : Neutralised(name.Trim()))} (user #{number})";
    }

    public static string ApprovalText(RiskIndexProfile profile, string approver, string justification) =>
        $"Profile v{profile.Version.ToString(CultureInfo.InvariantCulture)} \"{Neutralised(profile.Name)}\" approved WITHOUT the approval " +
        "rite, under the exceptional regime of the first profile (S40 §11.4.1): no segregation-of-duties checks, no committee " +
        $"decision or minutes, no Board reference. Approved by {approver}. Justification: {justification}";

    public static string PublicationText(RiskIndexProfile profile, string approver, string publisher) =>
        $"Profile v{profile.Version.ToString(CultureInfo.InvariantCulture)} \"{Neutralised(profile.Name)}\", approved WITHOUT the approval " +
        $"rite by {approver}, published without a committee decision, under the exceptional regime of the first profile " +
        $"(S40 §11.4.1), by {publisher}.";

    /// <summary>
    /// Adds the explicit entry to <paramref name="db"/>'s save: the profile's trail, the acting user, and the correlation
    /// id the field-level rows of the same save carry. <see cref="RetainedAuditEntries"/> keeps it past the retention.
    /// </summary>
    public static void AddEntry(NRDbContext db, int profileId, string field, string text, int actorId)
    {
        var auditable = db as AuditableContext;
        var correlation = Guid.NewGuid().ToString("N")[..32];
        if (auditable is not null) auditable.AuditCorrelationId ??= correlation;
        db.AuditLogs.Add(new AuditLog
        {
            EntityType = RetainedAuditEntries.ProfileEntityType,
            EntityId = profileId,
            Field = field,
            NewValue = text,
            Action = AuditLogAction.Update,
            UserId = actorId,
            Actor = auditable?.AuditActor ?? AuditableContext.SystemActor,
            OccurredAt = DateTime.UtcNow,
            CorrelationId = auditable?.AuditCorrelationId ?? correlation
        });
    }

    /// <summary>
    /// Publishes the profile in force when it was approved under the exception and the caller holds the direct grant, with
    /// the explicit entry, the spent sentinel and a warning in one save. Null when either is false, so the committee's rule
    /// decides instead. Once only: a second exceptional publication, or one after the committee set the publication, is
    /// <c>exception_publication_spent</c>. <paramref name="profileId"/>, when given, must be that profile.
    /// </summary>
    public static async Task<RiskIndexPublicationDto?> TryPublishAsync(IDalService dalService, IRiskIndexReadCache cache,
        ILogger logger, int publisherId, int? profileId, CancellationToken ct)
    {
        await using var db = dalService.GetContext();
        var active = await ActiveAsync(db, ct);
        if (active is null || !RiskIndexExceptionalRegime.IsExceptionGrantSource(active.ApprovalGrantSource) ||
            (profileId is { } id && active.Id != id))
            return null;
        if (!await HoldsGrantAsync(dalService, publisherId, ct)) return null;
        if (await PublicationSpentAsync(db, active.Id, ct)) throw PublicationSpent();

        // Already published without a spent sentinel (a value set by hand): nothing changes, so nothing is recorded.
        if (await RiskIndexReadService.PublicationStateAsync(db, ct) == RiskIndexPublicationState.Published)
            return await RiskIndexReadService.PublicationAsync(db, ct);

        await RiskIndexReadService.StagePublicationAsync(db, RiskIndexSettingKeys.PublicationPublished, ct);
        var sentinel = RiskIndexSettingKeys.ExceptionPublicationSpent(active.Id);
        StageClaim(db, sentinel, Stamp("published by exception", publisherId));
        var approver = await UserLabelAsync(db, active.ApprovedById, ct);
        var publisher = await UserLabelAsync(db, publisherId, ct);
        AddEntry(db, active.Id, RetainedAuditEntries.ExceptionalPublicationField, PublicationText(active, approver, publisher),
            publisherId);
        await SaveClaimingAsync(db, sentinel, PublicationSpent, null, ct);

        cache.Clear();
        logger.Warning("Risk index profile v{Version} ({ProfileId}), approved WITHOUT the approval rite by user {ApproverId}, " +
                       "PUBLISHED without a committee decision by user {UserId} under the exceptional regime (S40 §11.4.1)",
            active.Version, active.Id, active.ApprovedById, publisherId);
        return await RiskIndexReadService.PublicationAsync(db, ct);
    }
}
