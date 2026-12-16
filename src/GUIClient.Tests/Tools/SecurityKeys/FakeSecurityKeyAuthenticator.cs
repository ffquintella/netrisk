using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Tools.SecurityKeys;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// A software stand-in for the CTAP2 layer: a P-256 key that signs what the flow hands it and reports the flags a test
/// sets. It is not a key and not CTAP2: it proves what the flows send and check, not that a YubiKey answers.
/// </summary>
internal sealed class FakeSecurityKeyAuthenticator : ISecurityKeyAuthenticator, IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private uint _counter;

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(16);
    public byte[] UserHandle { get; set; } = Encoding.UTF8.GetBytes("7");
    public bool UserVerified { get; set; } = true;

    /// <summary>Signs for this relying party whatever it is asked for, as a misbehaving device would.</summary>
    public string? RelyingPartyOverride { get; set; }

    public SecurityKeyFailure? Fails { get; set; }

    /// <summary>Called inside each operation, as the SDK calls the key collector.</summary>
    public Func<ISecurityKeyPrompts, CancellationToken, Task>? Interaction { get; set; }

    public List<SecurityKeyAssertionRequest> Assertions { get; } = [];
    public List<SecurityKeyCredentialRequest> Registrations { get; } = [];

    public async Task<SecurityKeyAssertion> GetAssertionAsync(SecurityKeyAssertionRequest request,
        ISecurityKeyPrompts prompts, CancellationToken cancellationToken)
    {
        Assertions.Add(request);
        await InteractAsync(prompts, cancellationToken);

        var authData = AuthenticatorData(request.RpId, attested: false);
        var signed = new byte[authData.Length + request.ClientDataHash.Length];
        authData.CopyTo(signed, 0);
        request.ClientDataHash.CopyTo(signed, authData.Length);
        return new SecurityKeyAssertion(CredentialId, authData,
            _key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence), UserHandle);
    }

    public async Task<SecurityKeyAttestation> MakeCredentialAsync(SecurityKeyCredentialRequest request,
        ISecurityKeyPrompts prompts, CancellationToken cancellationToken)
    {
        Registrations.Add(request);
        await InteractAsync(prompts, cancellationToken);

        // "none" attestation: an empty CBOR map as the statement.
        return new SecurityKeyAttestation(CredentialId, "none", AuthenticatorData(request.RpId, attested: true), [0xA0]);
    }

    private async Task InteractAsync(ISecurityKeyPrompts prompts, CancellationToken cancellationToken)
    {
        if (Interaction != null) await Interaction(prompts, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (Fails is { } failure) throw new SecurityKeyException(failure);
    }

    private byte[] AuthenticatorData(string relyingPartyId, bool attested)
    {
        var flags = (byte)(0x01 | (UserVerified ? 0x04 : 0) | (attested ? 0x40 : 0));
        var data = new List<byte>(SHA256.HashData(Encoding.UTF8.GetBytes(RelyingPartyOverride ?? relyingPartyId)))
        {
            flags
        };
        var counter = ++_counter;
        data.AddRange([(byte)(counter >> 24), (byte)(counter >> 16), (byte)(counter >> 8), (byte)counter]);
        if (attested)
        {
            data.AddRange(new byte[16]);
            data.AddRange([0, (byte)CredentialId.Length]);
            data.AddRange(CredentialId);
        }

        return data.ToArray();
    }

    public void Dispose() => _key.Dispose();
}

/// <summary>Prompts that answer at once: a PIN, a swap, and a record of what the flow asked for.</summary>
internal sealed class ScriptedPrompts : ISecurityKeyPrompts
{
    public List<SecurityKeyCeremonyStage> Stages { get; } = [];
    public bool SwapAnswer { get; set; } = true;
    public int SwapsAsked { get; private set; }

    public void StageChanged(SecurityKeyCeremonyStage stage) => Stages.Add(stage);

    public Task<string?> RequestPinAsync(SecurityKeyPinRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<string?>("123456");

    public void TouchRequested()
    {
    }

    public void TouchCompleted()
    {
    }

    public Task<bool> ConfirmKeySwapAsync(CancellationToken cancellationToken)
    {
        SwapsAsked++;
        return Task.FromResult(SwapAnswer);
    }
}
