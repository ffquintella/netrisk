using System;
using System.Threading.Tasks;
using Model.Plugins;

namespace GUIClient.Tools.Plugins;

public enum PluginWindowAdmissionResult
{
    Open,

    /// <summary>The catalogue does not offer the window, or not any more.</summary>
    NotOffered,

    /// <summary>The window reads incidents and the user's face was not verified.</summary>
    FaceNotVerified
}

/// <summary>
/// Whether a plugin window may open (S79 D4.3, D3.6, T617): it is offered to this user and, when it reads incidents, the
/// face is verified first, as the Incidents module does. Proven by <c>PluginWindowAdmissionTest</c>. A convenience on this
/// side: the server asks for the same at every read (<c>PluginDataReaderTest</c>).
/// </summary>
public static class PluginWindowAdmission
{
    public static async Task<PluginWindowAdmissionResult> DecideAsync(PluginUiWindowView? window, Func<Task<bool>> verifyFace)
    {
        if (window is null) return PluginWindowAdmissionResult.NotOffered;
        if (window.ReadsIncidents && !await verifyFace()) return PluginWindowAdmissionResult.FaceNotVerified;
        return PluginWindowAdmissionResult.Open;
    }
}
