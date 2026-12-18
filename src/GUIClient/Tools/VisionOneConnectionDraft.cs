using DAL.Entities;
using Model.Integrations;

namespace GUIClient.Tools;

/// <summary>
/// The Vision One connection editor's draft (S40 §6.9, S61 §5.4, T450). A save sends the whole draft and the server
/// copies every editable field from it, so a field left out here is reset by any desktop save, not kept.
/// Avalonia-free so <c>GUIClient.Tests</c> compiles it directly.
/// </summary>
public static class VisionOneConnectionDraft
{
    /// <summary>
    /// A new connection: inventory and vulnerabilities on; tags, posture, attack surface and Workbench off, as the
    /// server's column defaults are, since each needs a credit or an API permission the tenant may lack.
    /// </summary>
    public static TrendMicroConnection New() => new()
    {
        Name = "",
        Region = "us",
        BaseUrl = "",
        Enabled = true,
        SyncIntervalHours = 24,
        SyncVulnerabilities = true,
        SyncRiskScores = true,
        SyncCustomTags = false,
        SyncPosture = false,
        SyncAttackSurfaceObjects = false,
        SyncWorkbenchAlerts = false
    };

    /// <summary>
    /// The editor's copy of a stored connection: every field a save may change, so saving untouched writes back what
    /// was stored. The API key is write-only and travels separately.
    /// </summary>
    public static TrendMicroConnection FromView(TrendMicroConnectionView view) => new()
    {
        Id = view.Id,
        Name = view.Name,
        Region = view.Region,
        BaseUrl = view.BaseUrl,
        EntityId = view.EntityId,
        Enabled = view.Enabled,
        SyncIntervalHours = view.SyncIntervalHours,
        SyncVulnerabilities = view.SyncVulnerabilities,
        SyncRiskScores = view.SyncRiskScores,
        VirtualPatchClosesFinding = view.VirtualPatchClosesFinding,
        PushExemptions = view.PushExemptions,
        SyncCustomTags = view.SyncCustomTags,
        SyncPosture = view.SyncPosture,
        SyncAttackSurfaceObjects = view.SyncAttackSurfaceObjects,
        SyncWorkbenchAlerts = view.SyncWorkbenchAlerts,
        // No control on this form (T282): carried so a save keeps the policy the API set.
        EntityRestampPolicy = view.EntityRestampPolicy
    };
}
