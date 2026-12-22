using System;
using Model.Findings;

namespace GUIClient.Tools.ApiTokens;

/// <summary>
/// The one-time secret's life on the desktop (T592, S77 "Secret dialog"). It is moved out of the service's answer when
/// the dialog opens — the <see cref="IssuedApiToken"/> keeps an empty string — lives only here while the dialog is open,
/// and <see cref="Release"/> drops it when the dialog closes. Done waits for the acknowledgement; closing without it asks
/// first. A .NET string cannot be zeroed, so "dropped" means no reference is kept, which S77 accepts and states.
/// </summary>
public sealed class ApiTokenSecretState
{
    public ApiTokenSecretState(IssuedApiToken issued)
    {
        ArgumentNullException.ThrowIfNull(issued);
        Secret = issued.Secret;
        issued.Secret = string.Empty;
        Name = issued.Name;
        KeyId = issued.KeyId;
        ReplacedTokenExpiresAt = issued.ReplacedTokenExpiresAt;
    }

    public string Secret { get; private set; }

    public string Name { get; }

    public string KeyId { get; }

    /// <summary>For a rotation: when the token it replaced stops working.</summary>
    public DateTime? ReplacedTokenExpiresAt { get; }

    /// <summary>The "I have stored this token in a safe place" box.</summary>
    public bool Acknowledged { get; set; }

    public bool IsReleased { get; private set; }

    public bool CanFinish => Acknowledged && !IsReleased;

    /// <summary>Whether closing now must ask first: the token works either way, but cannot be shown again.</summary>
    public bool NeedsCloseConfirmation => !Acknowledged && !IsReleased;

    /// <summary>Drops the secret. Called once the dialog is closing; afterwards nothing asks and nothing finishes.</summary>
    public void Release()
    {
        Secret = string.Empty;
        IsReleased = true;
    }
}
