using System;
using System.Collections.Generic;
using System.Linq;
using Model.Plugins;

namespace GUIClient.Tools.Plugins;

/// <summary>
/// How Admin → Plugins words the plugins without a manifest (S79 D2.9, T619): what <c>plugins_require_manifest</c>
/// would do to each before it is on, and what it did after. The setting takes effect on a load pass, so a plugin still
/// running with it on is said to be running, not refused. <see cref="ComputedKeys"/> is what the resource test checks.
/// </summary>
public static class PluginManifestPolicyText
{
    public enum PolicyEffect
    {
        WouldBeRefused,
        RefusedAtReload,
        Refused,
        NotLoaded
    }

    public static PolicyEffect Effect(bool requireManifest, bool isLoaded) => (requireManifest, isLoaded) switch
    {
        (false, true) => PolicyEffect.WouldBeRefused,
        (true, true) => PolicyEffect.RefusedAtReload,
        (true, false) => PolicyEffect.Refused,
        (false, false) => PolicyEffect.NotLoaded
    };

    public static string EffectKey(PolicyEffect effect) => $"PluginManifestPolicy{effect}";

    public static string HintKey(bool requireManifest) => requireManifest ? "PluginManifestPolicyOnMSG" : "PluginManifestPolicyOffMSG";

    public static IReadOnlyList<PluginWithoutManifestRow> Rows(PluginsWithoutManifestView view, Func<string, string> localize) =>
        view.Plugins.Select(p => new PluginWithoutManifestRow(p.Name, p.Version ?? string.Empty, p.PackageName,
            localize(EffectKey(Effect(view.RequireManifest, p.IsLoaded))))).ToList();

    public static IReadOnlyList<string> ComputedKeys =>
        [..Enum.GetValues<PolicyEffect>().Select(EffectKey), HintKey(true), HintKey(false)];
}

/// <summary>One plugin without a manifest, already in the reader's language.</summary>
public sealed record PluginWithoutManifestRow(string Name, string Version, string Package, string Status);
