using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Yubico.YubiKey;
using Yubico.YubiKey.Fido2;
using Yubico.YubiKey.Fido2.Commands;
using Yubico.YubiKey.Fido2.Cose;

namespace GUIClient.Tools.SecurityKeys.Ctap;

/// <summary>
/// <see cref="ISecurityKeyAuthenticator"/> over Yubico's .NET SDK (Yubico.YubiKey, Apache-2.0), which speaks CTAP2 over
/// USB HID on Windows, macOS and Linux. It drives YubiKeys only: the SDK enumerates Yubico devices. On Windows raw FIDO
/// HID needs an elevated process, so an unelevated one is refused up front with its own message. Not unit-testable without
/// a key: only <see cref="Classify"/> is, and the ceremonies were not observed with a physical key (T446 follow-up).
/// </summary>
public sealed class YubicoSecurityKeyAuthenticator(ILogger? logger = null) : ISecurityKeyAuthenticator
{
    private readonly ILogger _logger = logger ?? Log.Logger;

    public Task<SecurityKeyAssertion> GetAssertionAsync(SecurityKeyAssertionRequest request, ISecurityKeyPrompts prompts,
        CancellationToken cancellationToken) =>
        RunAsync(prompts, cancellationToken, session =>
        {
            // S60 D2: the PIN first, so the assertion carries UV whatever the key would do on its own.
            session.VerifyPin(PinUvAuthTokenPermissions.GetAssertion, request.RpId);

            var parameters = new GetAssertionParameters(new RelyingParty(request.RpId), request.ClientDataHash);
            foreach (var id in request.AllowCredentialIds) parameters.AllowCredential(new CredentialId { Id = id });

            var assertions = session.GetAssertions(parameters);
            if (assertions.Count == 0) throw new SecurityKeyException(SecurityKeyFailure.NoCredentials);

            // A key holding several accounts for this server answers with each; a browser would ask which. The first is
            // taken, and the server decides whether that account may sign in.
            var first = assertions[0];
            return new SecurityKeyAssertion(first.CredentialId.Id.ToArray(),
                first.AuthenticatorData.EncodedAuthenticatorData.ToArray(), first.Signature.ToArray(),
                first.User?.Id.ToArray());
        });

    public Task<SecurityKeyAttestation> MakeCredentialAsync(SecurityKeyCredentialRequest request,
        ISecurityKeyPrompts prompts, CancellationToken cancellationToken) =>
        RunAsync(prompts, cancellationToken, session =>
        {
            session.VerifyPin(PinUvAuthTokenPermissions.MakeCredential, request.RpId);

            var user = new UserEntity(request.UserId) { Name = request.UserName, DisplayName = request.UserDisplayName };
            var relyingParty = new RelyingParty(request.RpId) { Name = request.RpName };

            // The server's preference order, as a browser passes it; the key takes the first it supports.
            var parameters = new MakeCredentialParameters(relyingParty, user, "public-key",
                (CoseAlgorithmIdentifier)request.Algorithms[0]) { ClientDataHash = request.ClientDataHash };
            foreach (var algorithm in request.Algorithms.Skip(1))
                parameters.AddAlgorithm("public-key", (CoseAlgorithmIdentifier)algorithm);
            foreach (var id in request.ExcludeCredentialIds) parameters.ExcludeCredential(new CredentialId { Id = id });

            // Discoverable: the sign-in is usernameless (S60 D1).
            parameters.AddOption("rk", true);

            var made = session.MakeCredential(parameters);
            var credentialId = made.AuthenticatorData.CredentialId?.Id.ToArray()
                               ?? throw new SecurityKeyException(SecurityKeyFailure.DeviceError, "No credential id.");

            return new SecurityKeyAttestation(credentialId, made.Format,
                made.AuthenticatorData.EncodedAuthenticatorData.ToArray(), made.EncodedAttestationStatement.ToArray());
        });

    /// <summary>
    /// Finds exactly one FIDO2 key, opens its session with the dialog as the key collector, and runs
    /// <paramref name="operation"/> on a pool thread (the SDK blocks while the key waits for a touch).
    /// </summary>
    private Task<T> RunAsync<T>(ISecurityKeyPrompts prompts, CancellationToken cancellationToken,
        Func<Fido2Session, T> operation) =>
        Task.Run(() =>
        {
            if (OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess)
                throw new SecurityKeyException(SecurityKeyFailure.ElevationRequired);

            var collector = new KeyCollector(prompts, cancellationToken);
            try
            {
                var device = SingleKey();
                using var session = new Fido2Session(device);
                session.KeyCollector = collector.Collect;

                // User verification is required (S60 D2): a key with no PIN cannot give it.
                if (session.AuthenticatorInfo.GetOptionValue(AuthenticatorOptions.clientPin) != OptionValue.True)
                    throw new SecurityKeyException(SecurityKeyFailure.PinNotSet);

                cancellationToken.ThrowIfCancellationRequested();
                return operation(session);
            }
            catch (SecurityKeyException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failure = Classify(ex);
                // The type and the CTAP status only: neither the PIN nor any challenge reaches a log line.
                _logger.Warning("Security key operation failed ({Failure}): {Type} {Status}", failure, ex.GetType().Name,
                    (ex as Fido2Exception)?.Status);
                throw new SecurityKeyException(failure, ex.GetType().Name, ex);
            }
            finally
            {
                collector.Dispose();
            }
        }, CancellationToken.None);

    private static IYubiKeyDevice SingleKey()
    {
        var keys = YubiKeyDevice.FindByTransport(Transport.HidFido).ToList();
        return keys.Count switch
        {
            0 => throw new SecurityKeyException(SecurityKeyFailure.NoKey),
            1 => keys[0],
            _ => throw new SecurityKeyException(SecurityKeyFailure.MoreThanOneKey)
        };
    }

    /// <summary>What the SDK's exceptions mean to the user. Pure, so it is tested without a key.</summary>
    public static SecurityKeyFailure Classify(Exception exception) => exception switch
    {
        SecurityKeyException known => known.Failure,
        OperationCanceledException => SecurityKeyFailure.Cancelled,
        TimeoutException => SecurityKeyFailure.Timeout,
        Fido2Exception fido => fido.Status switch
        {
            CtapStatus.PinInvalid or CtapStatus.PinAuthInvalid => SecurityKeyFailure.PinInvalid,
            CtapStatus.PinBlocked => SecurityKeyFailure.PinBlocked,
            CtapStatus.PowerCycleRequired => SecurityKeyFailure.PinAuthBlocked,
            CtapStatus.PinNotSet or CtapStatus.PinRequired => SecurityKeyFailure.PinNotSet,
            CtapStatus.NoCredentials => SecurityKeyFailure.NoCredentials,
            CtapStatus.CredentialExcluded => SecurityKeyFailure.AlreadyRegistered,
            CtapStatus.UserActionTimeout or CtapStatus.ActionTimeout => SecurityKeyFailure.Timeout,
            CtapStatus.KeepAliveCancel or CtapStatus.OperationDenied => SecurityKeyFailure.Cancelled,
            CtapStatus.UvBlocked or CtapStatus.UvInvalid => SecurityKeyFailure.NotUserVerified,
            CtapStatus.UnsupportedAlgorithm or CtapStatus.UnsupportedOption or CtapStatus.InvalidOption
                => SecurityKeyFailure.Unsupported,
            _ => SecurityKeyFailure.DeviceError
        },
        // The SDK's answer to a PIN the key refused once its own retries were spent.
        System.Security.SecurityException => SecurityKeyFailure.PinInvalid,
        NotSupportedException => SecurityKeyFailure.Unsupported,
        UnauthorizedAccessException when OperatingSystem.IsWindows() => SecurityKeyFailure.ElevationRequired,
        _ => SecurityKeyFailure.DeviceError
    };

    /// <summary>The SDK's key collector, answered by the dialog: the PIN, the touch prompt and a cancel during the touch.</summary>
    private sealed class KeyCollector(ISecurityKeyPrompts prompts, CancellationToken cancellationToken) : IDisposable
    {
        private CancellationTokenRegistration _touchCancel;

        public bool Collect(KeyEntryData data)
        {
            switch (data.Request)
            {
                case KeyEntryRequest.VerifyFido2Pin:
                {
                    // Runs on the ceremony's pool thread, so waiting for the dialog blocks nothing the UI needs.
                    var pin = prompts.RequestPinAsync(new SecurityKeyPinRequest(data.RetriesRemaining, data.IsRetry),
                        cancellationToken).GetAwaiter().GetResult();
                    if (pin == null) return false;

                    // CTAP2 PINs are UTF-8 in Normalization Form C; the bytes are wiped once handed over.
                    var bytes = Encoding.UTF8.GetBytes(pin.Normalize(NormalizationForm.FormC));
                    try
                    {
                        data.SubmitValue(bytes);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(bytes);
                    }

                    return true;
                }
                case KeyEntryRequest.TouchRequest or KeyEntryRequest.VerifyFido2Uv:
                {
                    prompts.TouchRequested();
                    var signal = data.SignalUserCancel;
                    _touchCancel.Dispose();
                    if (signal != null) _touchCancel = cancellationToken.Register(() => signal());
                    return true;
                }
                case KeyEntryRequest.Release:
                    _touchCancel.Dispose();
                    prompts.TouchCompleted();
                    return true;
                default:
                    return false;
            }
        }

        public void Dispose() => _touchCancel.Dispose();
    }
}
