namespace ServerServices.Security;

/// <summary>
/// How <c>user.last_password_change_date</c> ends sessions: the rule the JWT handler applies to every bearer token, and
/// the value the operations that must end every session write. One place, so the writer and the reader cannot drift.
/// </summary>
public static class SessionCutoff
{
    /// <summary>
    /// How long before <c>last_password_change_date</c> a token may have been issued and still be accepted (Track 7
    /// milestone 7.3.2): the token is minted and the row written in different requests, on clocks that may differ.
    /// </summary>
    public const int ToleranceSeconds = 30;

    /// <summary>
    /// Seconds past the operation the cut-off also covers: a renewal whose bearer was checked just before the
    /// operation committed, and that is minted just after it.
    /// </summary>
    public const int InFlightMarginSeconds = 1;

    /// <summary>Whether a token issued at <paramref name="issuedAtUtc"/> is refused by the account's last change.</summary>
    public static bool IsRevoked(DateTime issuedAtUtc, DateTime lastPasswordChangeUtc) =>
        lastPasswordChangeUtc != default && issuedAtUtc < lastPasswordChangeUtc.AddSeconds(-ToleranceSeconds);

    /// <summary>
    /// The value that ends <b>every</b> session issued up to <paramref name="nowUtc"/>, with no tolerance (S60 review
    /// finding 2). <c>iat</c> is whole seconds, so the cut-off is the next whole second plus the in-flight margin; the
    /// tolerance <see cref="IsRevoked"/> subtracts is added back, so the handler's one rule lands exactly on it.
    /// </summary>
    public static DateTime EndingEverySessionAt(DateTime nowUtc)
    {
        var utc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        var wholeSecond = new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        return wholeSecond.AddSeconds(1 + InFlightMarginSeconds + ToleranceSeconds);
    }
}
