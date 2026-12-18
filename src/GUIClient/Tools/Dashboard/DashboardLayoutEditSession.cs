using System;
using System.Collections.Generic;
using GUIClient.Models.Dashboard;
using Model.Authentication;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// One customise-mode session (S61 §6.2): the layout it opened with, the one being edited, and an undo history that
/// lasts until the layout is saved, discarded or restored to the default. No I/O: saving is the caller's, which then
/// calls <see cref="Reset"/> with what the server stored.
/// </summary>
public sealed class DashboardLayoutEditSession
{
    private readonly Stack<(DashboardLayout Layout, string? Subject)> _undo = new();

    public DashboardLayoutEditSession(DashboardLayout original, AuthenticatedUserInfo? user)
    {
        Original = original ?? throw new ArgumentNullException(nameof(original));
        Current = original;
        User = user;
    }

    public DashboardLayout Original { get; private set; }

    public DashboardLayout Current { get; private set; }

    public AuthenticatedUserInfo? User { get; }

    /// <summary>Whether leaving now would lose changes (§6.2: closing or switching module asks first).</summary>
    public bool IsDirty => !Current.Equals(Original);

    public bool CanUndo => _undo.Count > 0;

    public DashboardEditResult Add(string type, IReadOnlyDictionary<string, string>? settings = null, int? insertAt = null) =>
        Apply(DashboardLayoutEditor.Add(Current, type, User, settings, insertAt), subject: null);

    public DashboardEditResult Remove(string panelId) => Apply(DashboardLayoutEditor.Remove(Current, panelId), panelId);

    public DashboardEditResult MoveBy(string panelId, int delta) => Apply(DashboardLayoutEditor.MoveBy(Current, panelId, delta), panelId);

    public DashboardEditResult MoveTo(string panelId, int index) => Apply(DashboardLayoutEditor.MoveTo(Current, panelId, index), panelId);

    public DashboardEditResult MoveToInsertionPoint(string panelId, int insertionIndex) =>
        Apply(DashboardLayoutEditor.MoveToInsertionPoint(Current, panelId, insertionIndex), panelId);

    public DashboardEditResult Resize(string panelId, DashboardPanelSize size) =>
        Apply(DashboardLayoutEditor.Resize(Current, panelId, size), panelId);

    public DashboardEditResult StepSize(string panelId, int steps) => Apply(DashboardLayoutEditor.StepSize(Current, panelId, steps), panelId);

    public DashboardEditResult Configure(string panelId, string key, string? value) =>
        Apply(DashboardLayoutEditor.Configure(Current, panelId, key, value), panelId);

    /// <summary>Runs a keyboard command (<see cref="DashboardEditKeys"/>) against the focused panel.</summary>
    public DashboardEditResult Execute(DashboardEditCommand command, string? focusedPanelId)
    {
        if (command == DashboardEditCommand.Undo) return Undo();
        if (command == DashboardEditCommand.None) return new DashboardEditResult(Current, DashboardEditOutcome.Unchanged, focusedPanelId);
        if (focusedPanelId is null) return new DashboardEditResult(Current, DashboardEditOutcome.PanelNotFound, null);

        return command switch
        {
            DashboardEditCommand.MoveBefore => MoveBy(focusedPanelId, -1),
            DashboardEditCommand.MoveAfter => MoveBy(focusedPanelId, 1),
            DashboardEditCommand.Larger => StepSize(focusedPanelId, 1),
            DashboardEditCommand.Smaller => StepSize(focusedPanelId, -1),
            DashboardEditCommand.Remove => Remove(focusedPanelId),
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, null)
        };
    }

    /// <summary>Takes back the last change; focus returns to the panel it concerned when that panel is there again.</summary>
    public DashboardEditResult Undo()
    {
        if (_undo.Count == 0) return new DashboardEditResult(Current, DashboardEditOutcome.Unchanged, null);
        var (layout, subject) = _undo.Pop();
        Current = layout;
        return new DashboardEditResult(Current, DashboardEditOutcome.Changed, Current.IndexOf(subject) >= 0 ? subject : null);
    }

    /// <summary>[Cancel]: back to the layout the session opened with.</summary>
    public void Discard()
    {
        Current = Original;
        _undo.Clear();
    }

    /// <summary>After a save (what the server stored) or a confirmed [Restore default] (the resolved default): a fresh start.</summary>
    public void Reset(DashboardLayout layout)
    {
        Original = layout ?? throw new ArgumentNullException(nameof(layout));
        Current = layout;
        _undo.Clear();
    }

    private DashboardEditResult Apply(DashboardEditResult result, string? subject)
    {
        if (!result.IsChanged) return result;
        _undo.Push((Current, subject ?? result.FocusPanelId));
        Current = result.Layout;
        return result;
    }
}
