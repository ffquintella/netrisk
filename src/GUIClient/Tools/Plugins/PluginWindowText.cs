using System.Collections.Generic;
using System.Linq;
using Model.Plugins;

namespace GUIClient.Tools.Plugins;

/// <summary>
/// The host's own sentence for every way a plugin window's query can end without data (S79 D4.6, T618). The server's and
/// the plugin's words are never shown for a failure. <see cref="ComputedKeys"/> is what the resource test checks.
/// </summary>
public static class PluginWindowText
{
    private const string NotOfferedKey = "PluginWindowNotOfferedMSG";
    private const string UnreachableKey = "PluginWindowUnreachableMSG";

    private static readonly IReadOnlyDictionary<string, string> Refusals = new Dictionary<string, string>
    {
        [PluginQueryError.NotOffered] = NotOfferedKey,
        [PluginQueryError.UnknownSource] = NotOfferedKey,
        [PluginQueryError.InvalidInput] = "PluginWindowInvalidInputMSG",
        [PluginQueryError.RateLimited] = "PluginWindowRateLimitedMSG",
        // A refusal with no body of ours, such as one the authorization policy gave.
        ["403"] = NotOfferedKey,
        ["429"] = "PluginWindowRateLimitedMSG"
    };

    private static readonly IReadOnlyDictionary<string, string> FilterKeys = new Dictionary<string, string>
    {
        ["VaultPluginFieldRequiredMSG"] = "PluginFilterRequiredMSG",
        ["VaultPluginFieldTooLongMSG"] = "PluginFilterTooLongMSG",
        ["VaultPluginFieldNotNumberMSG"] = "PluginFilterNotNumberMSG",
        ["VaultPluginFieldNotOfferedMSG"] = "PluginFilterNotOfferedMSG"
    };

    public static IReadOnlyList<string> ComputedKeys { get; } =
    [
        .. Refusals.Values.Concat(FilterKeys.Values).Distinct(), UnreachableKey, OutcomeKey(PluginQueryOutcome.Unavailable)!,
        OutcomeKey(PluginQueryOutcome.Failed)!, OutcomeKey(PluginQueryOutcome.TimedOut)!, "PluginFilterNotDateMSG"
    ];

    /// <summary>Null for an answer that has data to show.</summary>
    public static string? OutcomeKey(PluginQueryOutcome outcome) => outcome switch
    {
        PluginQueryOutcome.Ok => null,
        PluginQueryOutcome.Unavailable => "PluginWindowUnavailableMSG",
        PluginQueryOutcome.TimedOut => "PluginWindowTimedOutMSG",
        _ => "PluginWindowFailedMSG"
    };

    public static string RefusalKey(string code) => Refusals.TryGetValue(code, out var key) ? key : UnreachableKey;

    /// <summary>The shared field rules speak of a vault; a window's filter says the same without it.</summary>
    public static string FilterKey(string key) => FilterKeys.TryGetValue(key, out var own) ? own : key;
}
