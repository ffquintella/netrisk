using System;
using System.Linq;
using System.Reflection;
using System.Text;
using GUIClient.Tools.ApiTokens;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.ApiTokens;

/// <summary>
/// The secret dialog's clipboard clear (T592, S77 "Secret dialog"): after 60 seconds the clipboard is emptied only if it
/// still holds the secret — something the user copied since is left alone — and the guard can tell without keeping the
/// secret, so the dialog may drop it on close while the timer still runs.
/// </summary>
[TestSubject(typeof(SecretClipboardGuard))]
public class SecretClipboardGuardTest
{
    private const string Secret = "nrk_0123456789abcdef_ExampleSecretValueForTestsOnly";

    [Fact]
    public void TestItClearsOnlyWhatItCopied()
    {
        var guard = new SecretClipboardGuard();
        guard.Remember(Secret);

        Assert.True(guard.StillHolds(Secret));
        Assert.False(guard.StillHolds("something the user copied since"));
        Assert.False(guard.StillHolds(Secret + " "));
        Assert.False(guard.StillHolds(null));
        Assert.False(guard.StillHolds(string.Empty));
    }

    [Fact]
    public void TestBeforeACopyOrAfterForgettingItHoldsNothing()
    {
        var guard = new SecretClipboardGuard();
        Assert.False(guard.StillHolds(Secret));

        guard.Remember(Secret);
        guard.Forget();
        Assert.False(guard.StillHolds(Secret));
    }

    [Fact]
    public void TestTheClearRunsAfterSixtySeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), SecretClipboardGuard.ClearAfter);
    }

    /// <summary>What it keeps is a keyed fingerprint: neither the secret nor its bytes, nor an unkeyed hash of it.</summary>
    [Fact]
    public void TestTheGuardKeepsNoCopyOfTheSecret()
    {
        var guard = new SecretClipboardGuard();
        guard.Remember(Secret);

        var secretBytes = Encoding.UTF8.GetBytes(Secret);
        var plainHash = System.Security.Cryptography.SHA256.HashData(secretBytes);
        foreach (var field in typeof(SecretClipboardGuard).GetFields(BindingFlags.Instance | BindingFlags.NonPublic |
                                                                      BindingFlags.Public))
        {
            switch (field.GetValue(guard))
            {
                case string text:
                    Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
                    break;
                case byte[] bytes:
                    Assert.False(bytes.SequenceEqual(secretBytes), $"{field.Name} holds the secret's bytes");
                    Assert.False(bytes.SequenceEqual(plainHash), $"{field.Name} holds an unkeyed hash of the secret");
                    break;
            }
        }
    }
}
