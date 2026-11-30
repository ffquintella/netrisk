using System;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Model.Exceptions;
using Model.Secrets;
using Serilog;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.Track4;

/// <summary>
/// Encryption of integration credentials (Track 4).
///
/// The two properties that matter: a stored value is not the plaintext token, and a value encrypted on
/// one installation cannot be silently read as an empty credential on another — the second is what
/// turns a restore-to-a-new-host into a clear "re-enter the token" rather than a puzzling 401 from the
/// provider.
/// </summary>
[TestSubject(typeof(SecretProtector))]
public class SecretProtectorTest
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();

    private static SecretProtector Protector(string rootSecret = "root-a") => new(Log, rootSecret);

    [Fact]
    public void ProtectThenUnprotectRoundTrips()
    {
        var protector = Protector();

        var ciphertext = protector.Protect("https://hooks.slack.com/services/T0/B0/xyz");

        Assert.NotNull(ciphertext);
        Assert.DoesNotContain("hooks.slack.com", ciphertext);
        Assert.Equal("https://hooks.slack.com/services/T0/B0/xyz", protector.Unprotect(ciphertext));
    }

    [Fact]
    public void ProtectedValuesAreTagged()
    {
        var protector = Protector();

        var ciphertext = protector.Protect("token");

        Assert.True(protector.LooksProtected(ciphertext));
        Assert.False(protector.LooksProtected("token"));
        Assert.False(protector.LooksProtected(null));
    }

    /// <summary>
    /// A vault reference is stored in the clear, deliberately.
    ///
    /// Encrypting it would buy nothing — it names a secret, it is not one — and would cost the two
    /// things the design depends on: "which fields point at vault connection 3" would stop being a
    /// query, which is what makes refusing to delete a connection in use possible; and a database
    /// dump would no longer show at a glance which columns hold pointers rather than credentials.
    /// </summary>
    [Fact]
    public void AVaultReferenceIsStoredInTheClear()
    {
        var protector = Protector();
        var reference = SecretReference.Create(3, "db-prod", "password").ToString();

        Assert.Equal(reference, protector.Protect(reference));
        Assert.Equal(reference, protector.Unprotect(reference));
        Assert.False(protector.LooksProtected(reference));
    }

    [Fact]
    public void UnprotectingAReferenceDoesNotWarnAboutAnUnencryptedCredential()
    {
        // The warning exists for a pre-encryption row and says "re-save the connection to protect it".
        // Emitted for a vault reference it would be advice to do the wrong thing, on every read of
        // every vault-backed field.
        var messages = new System.Collections.Generic.List<string>();

        var logger = new LoggerConfiguration()
            .WriteTo.Sink(new CollectingSink(messages))
            .CreateLogger();

        var protector = new SecretProtector(logger, "root-a");

        protector.Unprotect(SecretReference.Create(1, "s").ToString());

        Assert.Empty(messages);

        // The same protector still warns for a genuinely unencrypted value, so the check above is not
        // passing because the sink is broken.
        protector.Unprotect("plain-token");
        Assert.Single(messages);
    }

    /// <summary>Captures rendered log messages, so a test can assert on what was and was not logged.</summary>
    private sealed class CollectingSink(System.Collections.Generic.List<string> messages)
        : Serilog.Core.ILogEventSink
    {
        public void Emit(Serilog.Events.LogEvent logEvent) =>
            messages.Add(logEvent.RenderMessage());
    }

    [Fact]
    public void ProtectIsIdempotent()
    {
        var protector = Protector();

        var once = protector.Protect("token");

        // Re-encrypting on every save would mean an update that does not touch the token has to decrypt
        // it first, and a form that round-trips a redacted placeholder would encrypt the placeholder.
        Assert.Equal(once, protector.Protect(once));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void EmptyInputIsNull(string? input)
    {
        var protector = Protector();

        Assert.Null(protector.Protect(input));
        Assert.Null(protector.Unprotect(input));
    }

    [Fact]
    public void AnUnprotectedStoredValueIsReadThroughUnchanged()
    {
        var protector = Protector();

        // What lets an upgrade read connections written before encryption existed. The service logs a
        // warning; returning null instead would make every pre-upgrade connection fail with an empty
        // credential.
        Assert.Equal("plain-token", protector.Unprotect("plain-token"));
    }

    [Fact]
    public void AValueFromAnotherInstallationIsRefusedWithAnActionableError()
    {
        var ciphertext = Protector("root-a").Protect("token");

        var thrown = Assert.Throws<SecretProtectionException>(() => Protector("root-b").Unprotect(ciphertext));

        // The message has to name the remedy: the value has to be re-entered, not repaired.
        Assert.Contains("re-enter", thrown.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DifferentRootSecretsProduceDifferentCiphertext()
    {
        Assert.NotEqual(Protector("root-a").Protect("token"), Protector("root-b").Protect("token"));
    }

    // ---- Track 7 milestone 7.4.2: the format moved from unauthenticated CBC to AES-GCM ----

    /// <summary>
    /// Finding NR-2026-011. The old format keyed AES-CBC on <c>SHA256(passphrase)</c> with an IV of
    /// <c>MD5(passphrase)</c>, so the IV never varied and the same credential always encrypted to the
    /// same bytes. Anyone with read access to the table could therefore tell which connections shared
    /// a token without decrypting anything.
    /// </summary>
    [Fact]
    public void ProtectingTheSameSecretTwiceProducesDifferentCiphertext()
    {
        var protector = Protector();

        var first = protector.Protect("shared-token");
        var second = protector.Protect("shared-token");

        Assert.NotEqual(first, second);
        Assert.Equal("shared-token", protector.Unprotect(first));
        Assert.Equal("shared-token", protector.Unprotect(second));
    }

    [Fact]
    public void NewValuesAreWrittenInTheAuthenticatedV2Format()
    {
        Assert.StartsWith("enc:v2:", Protector().Protect("token"));
    }

    /// <summary>
    /// An installation upgrading in place has v1 rows in the database. They must keep decrypting, or
    /// the upgrade silently breaks every configured integration.
    /// </summary>
    [Fact]
    public void LegacyV1CiphertextStillDecrypts()
    {
        var legacy = "enc:v1:" + Tools.Criptography.AES.Encrypt("legacy-token", LegacyPassphrase("root-a"));

        Assert.Equal("legacy-token", Protector().Unprotect(legacy));
    }

    /// <summary>
    /// Saving a connection whose credential is still v1 rewrites it as v2, which is what retires the
    /// weak format without an offline migration step.
    /// </summary>
    [Fact]
    public void ProtectingALegacyValueUpgradesItToV2()
    {
        var legacy = "enc:v1:" + Tools.Criptography.AES.Encrypt("legacy-token", LegacyPassphrase("root-a"));

        var upgraded = Protector().Protect(legacy);

        Assert.StartsWith("enc:v2:", upgraded);
        Assert.Equal("legacy-token", Protector().Unprotect(upgraded));
    }

    /// <summary>
    /// A v1 value from a *different* installation must be left byte-for-byte alone. v1 is
    /// unauthenticated, so decrypting it here can succeed with garbage; re-encrypting that garbage
    /// would destroy a value that is still recoverable on its own host.
    /// </summary>
    [Fact]
    public void ProtectingAForeignLegacyValueLeavesItUntouched()
    {
        var foreign = "enc:v1:" + Tools.Criptography.AES.Encrypt("legacy-token", LegacyPassphrase("root-b"));

        Assert.Equal(foreign, Protector("root-a").Protect(foreign));
    }

    [Fact]
    public void LooksProtectedRecognisesBothFormats()
    {
        var protector = Protector();

        Assert.True(protector.LooksProtected("enc:v2:anything"));
        Assert.True(protector.LooksProtected("enc:v1:anything"));
        Assert.False(protector.LooksProtected("https://hooks.slack.com/x"));
    }

    /// <summary>
    /// The upgrade path. Until this release the key was derived from the JWT signing token; now it
    /// comes from the master key store. An installation that upgrades must keep reading what it
    /// already stored, so the old derivation survives as a decrypt-only fallback.
    /// </summary>
    [Fact]
    public void ReadsAValueEncryptedUnderASupersededKey()
    {
        var before = new SecretProtector(Log, "old-jwt-derived-root");
        var stored = before.Protect("jira-pat-abc");

        var after = new SecretProtector(Log, "new-master-key-root", "old-jwt-derived-root");

        Assert.Equal("jira-pat-abc", after.Unprotect(stored));
    }

    /// <summary>
    /// The fallback is read-only. A value that came back under the superseded key must be rewritten
    /// under the current one on the next save, or the fallback could never be retired.
    /// </summary>
    [Fact]
    public void ReSavingMigratesAValueOntoTheCurrentKey()
    {
        var before = new SecretProtector(Log, "old-jwt-derived-root");
        var stored = before.Protect("jira-pat-abc");

        var after = new SecretProtector(Log, "new-master-key-root", "old-jwt-derived-root");
        var migrated = after.Protect(after.Unprotect(stored));

        // Readable by a protector that has only the current key — i.e. the fallback is no longer
        // load-bearing for this value.
        Assert.Equal("jira-pat-abc", new SecretProtector(Log, "new-master-key-root").Unprotect(migrated));
    }

    /// <summary>
    /// A v1 value under the superseded key must not be "decrypted" by the current one. v1 is
    /// unauthenticated CBC, so the wrong key returns garbage rather than failing, and handing that
    /// to a provider is a 401 nobody can explain.
    /// </summary>
    [Fact]
    public void DoesNotReturnGarbageForALegacyValueUnderTheWrongCandidateKey()
    {
        var legacy = "enc:v1:" + Tools.Criptography.AES.Encrypt("vision-one-key", LegacyPassphrase("old-jwt-derived-root"));

        var withFallback = new SecretProtector(Log, "new-master-key-root", "old-jwt-derived-root");
        Assert.Equal("vision-one-key", withFallback.Unprotect(legacy));

        var withoutFallback = new SecretProtector(Log, "new-master-key-root");
        Assert.Throws<SecretProtectionException>(() => withoutFallback.Unprotect(legacy));
    }

    /// <summary>
    /// A value from a genuinely different installation still fails loudly. The fallback widens the
    /// set of keys tried; it must not turn "this is not ours" into silence.
    /// </summary>
    [Fact]
    public void StillRejectsAValueFromAnotherInstallation()
    {
        var foreign = new SecretProtector(Log, "some-other-install").Protect("token");

        var protector = new SecretProtector(Log, "new-master-key-root", "old-jwt-derived-root");

        Assert.Throws<SecretProtectionException>(() => protector.Unprotect(foreign));
    }

    // --- T405 (S57): two hosts mounting one externally managed key file --------------------------------------------

    /// <summary>One "host": a provider in managed mode over its own secrets folder holding <paramref name="key"/>.</summary>
    private static (SecretProtector Protector, string Folder) Host(string key)
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "netrisk-host-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "master.key"), key + "\n");

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?>
            {
                ["Secrets:MasterKeyManagedExternally"] = "true"
            })
            .Build();
        var provider = new ServerServices.Security.MasterKey.MasterKeyProvider(Log, configuration, folder,
            _ => throw new InvalidOperationException("a managed provider must not build the store chain"));

        return (new SecretProtector(Log, provider, NSubstitute.Substitute.For<ServerServices.Interfaces.IEnvironmentService>()),
            folder);
    }

    private static string RandomKey() =>
        Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    /// <summary>[R] What plugin sync depends on: the API encrypts, the job host decrypts, because both mount one file.</summary>
    [Fact]
    public void TheSameKeyFileDecryptsOnTwoHosts()
    {
        var key = RandomKey();
        var (api, apiFolder) = Host(key);
        var (jobHost, jobFolder) = Host(key);
        try
        {
            var ciphertext = api.Protect("nrk_abc_def");

            Assert.Equal("nrk_abc_def", jobHost.Unprotect(ciphertext));
        }
        finally
        {
            System.IO.Directory.Delete(apiFolder, recursive: true);
            System.IO.Directory.Delete(jobFolder, recursive: true);
        }
    }

    /// <summary>[R] A host holding another key gets a clean failure, never a plausible-looking value.</summary>
    [Fact]
    public void ADifferentKeyFileThrowsSecretProtectionException()
    {
        var (api, apiFolder) = Host(RandomKey());
        var (jobHost, jobFolder) = Host(RandomKey());
        try
        {
            var ciphertext = api.Protect("nrk_abc_def");

            Assert.Throws<SecretProtectionException>(() => jobHost.Unprotect(ciphertext));
        }
        finally
        {
            System.IO.Directory.Delete(apiFolder, recursive: true);
            System.IO.Directory.Delete(jobFolder, recursive: true);
        }
    }

    /// <summary>
    /// Mirrors <c>SecretProtector.DerivePassphrase</c>, so a test can produce a value in the old
    /// format without the production code exposing its key derivation.
    /// </summary>
    private static string LegacyPassphrase(string rootSecret) =>
        Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("netrisk.integrations.secret.v1|" + rootSecret)));
}
