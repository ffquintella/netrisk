using System.Text.RegularExpressions;

namespace GUIClient.Tools;

/// <summary>
/// What the fix-request dialog's answer means: whether a record is created, whether an e-mail goes out and to whom.
/// Pure, so the "extra-system requests send nothing" rule is testable without Avalonia.
/// </summary>
public sealed record FixRequestPlan(bool IsValid, bool SendToTeam, string Destination, bool SendEmail)
{
    private static readonly Regex EmailPattern = new(@"^([\w\.\-]+)@([\w\-]+)((\.(\w){2,3})+)$", RegexOptions.Compiled);

    /// <summary>The answer to a dialog that is missing its manual destination: nothing may be created.</summary>
    public static readonly FixRequestPlan Invalid = new(false, false, string.Empty, false);

    /// <summary>
    /// Automatic (<paramref name="sendToAll"/>) mails the fix team; manual mails <paramref name="sendTo"/> and is invalid
    /// without it; external (made outside the system) records the request and mails nobody, whatever else was filled in.
    /// </summary>
    public static FixRequestPlan Resolve(bool isExternal, bool? sendToAll, string? sendTo)
    {
        if (isExternal) return new FixRequestPlan(true, false, string.Empty, false);
        if (sendToAll == true) return new FixRequestPlan(true, true, string.Empty, true);
        return string.IsNullOrEmpty(sendTo) ? Invalid : new FixRequestPlan(true, false, sendTo, true);
    }

    /// <summary>Whether the destination field is acceptable: only a manual request needs (a valid) one.</summary>
    public static bool IsDestinationAcceptable(bool isManual, string? destination) =>
        !isManual || (!string.IsNullOrWhiteSpace(destination) && EmailPattern.IsMatch(destination));
}
