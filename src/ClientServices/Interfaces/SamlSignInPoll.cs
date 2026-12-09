namespace ClientServices.Interfaces;

/// <summary>Where a desktop SAML sign-in stands, as one poll of <c>/Authentication/AppSAMLToken</c> saw it.</summary>
public enum SamlSignInState
{
    /// <summary>Not approved yet, or nothing to collect: keep waiting.</summary>
    Pending = 0,

    /// <summary>A session was issued and stored.</summary>
    SignedIn = 1,

    /// <summary>T495: the identity provider's sign-in is done and the account's security key must now answer.</summary>
    SecondFactorRequired = 2,

    /// <summary>The server answered in a way this client cannot use; waiting longer will not help.</summary>
    Failed = 3
}

/// <summary>One poll's answer. <see cref="SecondFactorTicket"/> is a single-use credential: never logged.</summary>
public sealed record SamlSignInPoll(SamlSignInState State, string? SecondFactorTicket = null)
{
    public static readonly SamlSignInPoll Pending = new(SamlSignInState.Pending);
    public static readonly SamlSignInPoll SignedIn = new(SamlSignInState.SignedIn);
    public static readonly SamlSignInPoll Failed = new(SamlSignInState.Failed);

    public static SamlSignInPoll SecondFactor(string ticket) => new(SamlSignInState.SecondFactorRequired, ticket);
}
