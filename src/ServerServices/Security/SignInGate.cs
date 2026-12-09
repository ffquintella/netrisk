using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ServerServices.Interfaces;
using ServerServices.Services;

namespace ServerServices.Security;

/// <summary>The paths a principal is built on; each asks the same gate (S60 "The sign-in gate", threat case 14).</summary>
public enum SignInPath
{
    /// <summary>HTTP Basic: the desktop sign-in, the console client, scripts, and the risk portal form through the API.</summary>
    Password = 1,

    /// <summary>A bearer JWT, on every request, its renewal through <c>GET /Authentication/GetToken</c> included.</summary>
    Session = 2,

    /// <summary>The key sign-in (S60 part 2): a verified assertion has named the account.</summary>
    SecurityKey = 3,

    /// <summary>
    /// T495: the key asked after a SAML sign-in, bound to the account the identity provider named. Only a federated account
    /// takes this path, and a federated account never takes <see cref="SecurityKey"/>: its key is a second factor, never
    /// a credential on its own.
    /// </summary>
    FederatedSecondFactor = 4
}

/// <summary>Why the gate refused an account. Never shown to the caller: every refusal answers like a wrong credential.</summary>
public enum SignInRefusal
{
    None = 0,
    LockedOut = 1,
    Disabled = 2,

    /// <summary>The path does not match the account's <see cref="SignInMethod"/>: a password for a key account, or the reverse.</summary>
    WrongMethod = 3
}

/// <summary>The gate's answer for one account on one path.</summary>
/// <param name="MustEnrol">The principal must be marked enrolment-only (S60 D11); meaningful only when allowed.</param>
public sealed record SignInGateDecision(SignInRefusal Refusal, bool MustEnrol)
{
    public bool Allowed => Refusal == SignInRefusal.None;
}

/// <summary>
/// The account checks every sign-in path applies, in one place (S60 T432): the attempt throttle, Lockout, Enabled, the
/// sign-in method, and whether the account must enrol a security key. Called by the Basic and JWT handlers today and
/// by the key sign-in in part 2. <c>SignInGateParityTest</c> runs every account state through every path.
/// </summary>
public interface ISignInGate
{
    /// <summary>Whether an attempt may even be made: checked before any credential is verified. A null login is usernameless.</summary>
    LoginAttemptState CheckAttempt(string? login, string? clientAddress);

    /// <summary>Counts a failed credential presentation against the login (when known) and the address.</summary>
    LoginAttemptState RecordFailure(string? login, string? clientAddress);

    /// <summary>Clears the counters after a verified credential.</summary>
    void RecordSuccess(string? login, string? clientAddress);

    /// <summary>
    /// The account checks that need no read beyond the row, in order: Lockout, Enabled, the sign-in method for
    /// <paramref name="path"/>. Basic asks this before the password is compared and <see cref="MustEnrolAsync"/> after.
    /// </summary>
    SignInRefusal CheckAccount(User user, SignInPath path);

    /// <summary><see cref="CheckAccount"/>, then, when it passes, <see cref="MustEnrolAsync"/>.</summary>
    Task<SignInGateDecision> EvaluateAsync(User user, SignInPath path, CancellationToken cancellationToken = default);

    /// <summary>Whether the account must enrol a key (S60 "Account states"): computed from the live row on every call.</summary>
    Task<bool> MustEnrolAsync(User user, CancellationToken cancellationToken = default);

    /// <summary>
    /// T495: whether a SAML sign-in of this account opens no session until one of its keys answers a ceremony: a federated
    /// account holding a confirmed, unrevoked key. Always false for a local account (its key, if any, is its credential).
    /// </summary>
    Task<bool> RequiresSecondFactorAsync(User user, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class SignInGate : ISignInGate
{
    /// <summary>The existing setting; S60 makes it mean "every administrator in Password must enrol".</summary>
    public const string RequireHardwareFactorForAdminsKey = "authentication:requireHardwareFactorForAdmins";

    private readonly IDalService _dal;
    private readonly IConfiguration _configuration;
    private readonly ILoginAttemptTracker _attempts;

    public SignInGate(IDalService dal, IConfiguration configuration, ILoginAttemptTracker attempts)
    {
        _dal = dal;
        _configuration = configuration;
        _attempts = attempts;

        // The decoy a refused key-account password is compared against, made before the first request needs it.
        _ = Task.Run(PasswordComparisonDecoy.Warm);
    }

    public LoginAttemptState CheckAttempt(string? login, string? clientAddress) => _attempts.Check(login, clientAddress);

    public LoginAttemptState RecordFailure(string? login, string? clientAddress) =>
        _attempts.RegisterFailure(login, clientAddress);

    public void RecordSuccess(string? login, string? clientAddress) => _attempts.RegisterSuccess(login, clientAddress);

    public SignInRefusal CheckAccount(User user, SignInPath path)
    {
        ArgumentNullException.ThrowIfNull(user);

        if (user.Lockout == 1) return SignInRefusal.LockedOut;
        if (user.Enabled != true) return SignInRefusal.Disabled;
        return AcceptsMethod(user, path) ? SignInRefusal.None : SignInRefusal.WrongMethod;
    }

    public async Task<SignInGateDecision> EvaluateAsync(User user, SignInPath path,
        CancellationToken cancellationToken = default)
    {
        var refusal = CheckAccount(user, path);
        if (refusal != SignInRefusal.None) return new SignInGateDecision(refusal, false);

        return new SignInGateDecision(SignInRefusal.None, await MustEnrolAsync(user, cancellationToken));
    }

    /// <summary>
    /// A password only for a Password account and a key only for a SecurityKey account. A session is either: it was
    /// opened by one of them, and a switch ends the older sessions through <c>last_password_change_date</c>.
    /// T495: a federated account's key answers only after its identity provider's sign-in, never alone, whatever its row's
    /// method says.
    /// </summary>
    internal static bool AcceptsMethod(User user, SignInPath path) => path switch
    {
        SignInPath.Password => user.SignInMethod == SignInMethod.Password,
        SignInPath.SecurityKey => user.SignInMethod == SignInMethod.SecurityKey && !IsFederated(user),
        SignInPath.FederatedSecondFactor => IsFederated(user),
        SignInPath.Session => true,
        _ => false
    };

    public Task<bool> MustEnrolAsync(User user, CancellationToken cancellationToken = default) =>
        ComputeMustEnrolAsync(_dal, _configuration, user, cancellationToken);

    public Task<bool> RequiresSecondFactorAsync(User user, CancellationToken cancellationToken = default) =>
        ComputeRequiresSecondFactorAsync(_dal, user, cancellationToken);

    /// <summary>The rule behind <see cref="RequiresSecondFactorAsync"/>, shared with the enrolment ticket's proof table.</summary>
    public static async Task<bool> ComputeRequiresSecondFactorAsync(IDalService dal, User user,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        return IsFederated(user) && await HasConfirmedKeyAsync(dal, user.Value, cancellationToken);
    }

    /// <summary>
    /// The rule behind <see cref="MustEnrolAsync"/>, shared with the hardware-factor status so the two cannot disagree.
    /// </summary>
    public static async Task<bool> ComputeMustEnrolAsync(IDalService dal, IConfiguration configuration, User user,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        // D9 as revised by T495: the identity provider owns a federated account's credential, and a key is only ever its
        // second factor. Only an administrator's explicit requirement makes it enrol; the method rules and the
        // administrators' hardware policy below are about replacing a password, which a federated account does not have.
        if (IsFederated(user)) return user.SecurityKeyEnrolmentRequired;

        if (user.SecurityKeyEnrolmentRequired) return true;

        if (user.SignInMethod == SignInMethod.SecurityKey)
            return !await HasConfirmedKeyAsync(dal, user.Value, cancellationToken);

        return HardwareFactorRequiredForAdmins(configuration) && await IsAdministratorAsync(dal, user, cancellationToken);
    }

    public static bool IsFederated(User user) => string.Equals(user.Type, "saml", StringComparison.OrdinalIgnoreCase);

    public static bool HardwareFactorRequiredForAdmins(IConfiguration configuration) =>
        bool.TryParse(configuration[RequireHardwareFactorForAdminsKey]?.Trim(), out var on) && on;

    /// <summary>The account's own admin flag, or its role's: the rule <c>WebAuthnService</c> already reads the setting with.</summary>
    public static async Task<bool> IsAdministratorAsync(IDalService dal, User user, CancellationToken cancellationToken = default)
    {
        if (user.Admin) return true;
        if (user.RoleId <= 0) return false;

        await using var db = dal.GetContext(withIdentity: false, bypassEntityScope: true);
        return await db.Roles.AsNoTracking().AnyAsync(r => r.Value == user.RoleId && r.Admin, cancellationToken);
    }

    /// <summary>A key that answered its confirmation assertion and has not been revoked: only that one can sign in.</summary>
    private static async Task<bool> HasConfirmedKeyAsync(IDalService dal, int userId, CancellationToken cancellationToken)
    {
        await using var db = dal.GetContext(withIdentity: false, bypassEntityScope: true);
        return await db.WebAuthnCredentials.AsNoTracking()
            .AnyAsync(c => c.UserId == userId && c.ConfirmedAt != null && c.RevokedAt == null, cancellationToken);
    }
}
