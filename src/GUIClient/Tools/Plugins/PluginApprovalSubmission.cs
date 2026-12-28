using System;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Exceptions;
using Model.Plugins;

namespace GUIClient.Tools.Plugins;

/// <summary>What the security key gave for a challenge: the assertion, or the resource key of what went wrong.</summary>
/// <param name="MessageKey">Null with no assertion when the administrator cancelled, which needs no sentence.</param>
public sealed record PluginApprovalKeyAnswer(string? Assertion, string? MessageKey);

/// <summary>How a decision ended. Neither message with <c>Saved</c> false: the administrator cancelled the key dialog.</summary>
/// <param name="ServerMessage">The server's own sentence, shown as it is.</param>
/// <param name="MessageKey">A resource key of the host's.</param>
public sealed record PluginApprovalSubmissionResult(bool Saved, string? ServerMessage = null, string? MessageKey = null)
{
    public const string FailedKey = "PluginApprovalFailedMSG";
    public const string KeyRequiredKey = "PluginApprovalKeyRequiredMSG";
    public const string KeyRefusedKey = "PluginApprovalKeyRefusedMSG";

    public static PluginApprovalSubmissionResult Of(PluginApprovalResponse response) =>
        response.Success ? new PluginApprovalSubmissionResult(true) : Refused(response.Error);

    /// <summary>The two refusals about the key are said in the reader's language; any other is the server's sentence.</summary>
    public static PluginApprovalSubmissionResult Refused(PluginApprovalError? error) => error?.Code switch
    {
        PluginApprovalRefusedException.SecurityKeyRequired => new PluginApprovalSubmissionResult(false, MessageKey: KeyRequiredKey),
        PluginApprovalRefusedException.SecurityKeyProofRefused => new PluginApprovalSubmissionResult(false, MessageKey: KeyRefusedKey),
        _ when string.IsNullOrWhiteSpace(error?.Message) => new PluginApprovalSubmissionResult(false, MessageKey: FailedKey),
        _ => new PluginApprovalSubmissionResult(false, error.Message)
    };
}

/// <summary>
/// Sends an approval (S79 D2.4, T620): asks the server for the decision's challenge, has the administrator's security key
/// answer it, and sends the decision with the answer. It enforces nothing: a server that got no proof refuses.
/// </summary>
/// <param name="askKey">Runs the key ceremony over a challenge. It opens a window, so it is called on the caller's context.</param>
public sealed class PluginApprovalSubmission(IPluginsService plugins, Func<string, Task<PluginApprovalKeyAnswer>> askKey)
{
    public async Task<PluginApprovalSubmissionResult> SendAsync(int installationId, PluginApprovalDecision decision)
    {
        var asked = await plugins.BeginApprovalProofAsync(installationId, decision);
        if (asked.Challenge is not { } challenge) return PluginApprovalSubmissionResult.Refused(asked.Error);

        if (challenge.Required)
        {
            var answer = await askKey(challenge.OptionsJson ?? string.Empty);
            if (answer.Assertion is null) return new PluginApprovalSubmissionResult(false, MessageKey: answer.MessageKey);
            decision.Proof = new PluginApprovalProof { Id = challenge.ProofId ?? string.Empty, Assertion = answer.Assertion };
        }

        return PluginApprovalSubmissionResult.Of(await plugins.DecideApprovalAsync(installationId, decision));
    }
}
