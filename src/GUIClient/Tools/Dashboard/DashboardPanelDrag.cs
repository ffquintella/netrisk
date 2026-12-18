using System;
using ReactiveUI;

namespace GUIClient.Tools.Dashboard;

/// <summary>What a drag asks of the customise mode: whether it may start or go on, and the one move a drop commits.</summary>
public interface IDashboardPanelDragTarget
{
    /// <summary>The mode is on and nothing is being saved.</summary>
    bool CanDrag { get; }

    void MoveToInsertionPoint(string panelId, int insertionIndex);
}

/// <summary>
/// Drag and drop of a panel by its title band (T456, S61 §6.2): a second path to the editor's move, never the only one.
/// Free of Avalonia: the view feeds it pointer positions in the grid's coordinates, binds the insertion mark and dims
/// the panel while <see cref="IsDragging"/>. A drop asks for one move; Escape or a drop outside the grid asks for none.
/// </summary>
public sealed class DashboardPanelDrag : ReactiveObject
{
    /// <summary>How far the pointer travels before a press on the title becomes a drag, so a click stays a click.</summary>
    public const double StartDistance = 4;

    private readonly IDashboardPanelDragTarget _target;
    private string? _panelId;
    private double _startX;
    private double _startY;
    private bool _isDragging;
    private DashboardInsertionTarget? _insertion;

    public DashboardPanelDrag(IDashboardPanelDragTarget target)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
    }

    /// <summary>The panel pressed on, from the press until the drop or the cancel.</summary>
    public string? PanelId => _panelId;

    public bool IsPressed => _panelId is not null;

    /// <summary>The pointer has left the press by <see cref="StartDistance"/>: the panel follows it.</summary>
    public bool IsDragging => _isDragging;

    /// <summary>Where a drop now would land; null over no panel's place (outside the grid).</summary>
    public DashboardInsertionTarget? Insertion => _insertion;

    public bool ShowsMark => _isDragging && _insertion is not null;

    public double MarkX => _insertion?.Mark.X ?? 0;

    public double MarkY => _insertion?.Mark.Y ?? 0;

    public double MarkWidth => _insertion?.Mark.Width ?? 0;

    public double MarkHeight => _insertion?.Mark.Height ?? 0;

    /// <summary>A press on <paramref name="panelId"/>'s title band. Refused outside the mode and while saving.</summary>
    public bool Press(string panelId, double x, double y)
    {
        ArgumentException.ThrowIfNullOrEmpty(panelId);
        if (!_target.CanDrag) return false;
        Reset();
        _panelId = panelId;
        _startX = x;
        _startY = y;
        this.RaisePropertyChanged(nameof(PanelId));
        this.RaisePropertyChanged(nameof(IsPressed));
        return true;
    }

    /// <summary>The pointer moved while pressed: past the start distance it drags, and the mark follows it.</summary>
    public void Move(DashboardGridArrangement arrangement, double width, double spacing, double x, double y)
    {
        if (_panelId is null) return;
        if (!_target.CanDrag)
        {
            Cancel();
            return;
        }

        if (!_isDragging)
        {
            var dx = x - _startX;
            var dy = y - _startY;
            if (dx * dx + dy * dy < StartDistance * StartDistance) return;
            _isDragging = true;
            this.RaisePropertyChanged(nameof(IsDragging));
            this.RaisePropertyChanged(nameof(ShowsMark));
        }

        SetInsertion(DashboardGridGeometry.InsertionAt(arrangement, width, spacing, x, y));
    }

    /// <summary>
    /// The pointer was released. Over the grid after a drag, asks the editor for exactly one move to the insertion point
    /// there (undone in one step); a click, a drop outside the grid or a mode that ended meanwhile moves nothing.
    /// </summary>
    /// <returns>Whether a move was asked for.</returns>
    public bool Release(DashboardGridArrangement arrangement, double width, double spacing, double x, double y)
    {
        var panelId = _panelId;
        var dragging = _isDragging;
        Reset();
        if (panelId is null || !dragging || !_target.CanDrag) return false;

        var insertion = DashboardGridGeometry.InsertionAt(arrangement, width, spacing, x, y);
        if (insertion is null) return false;
        _target.MoveToInsertionPoint(panelId, insertion.InsertionIndex);
        return true;
    }

    /// <summary>Escape, a lost pointer capture or the end of the mode: nothing moves.</summary>
    /// <returns>Whether there was a press or a drag to cancel (so Escape is the drag's and goes no further).</returns>
    public bool Cancel()
    {
        if (_panelId is null) return false;
        Reset();
        return true;
    }

    private void Reset()
    {
        if (_panelId is null && !_isDragging && _insertion is null) return;
        _panelId = null;
        _isDragging = false;
        SetInsertion(null);
        this.RaisePropertyChanged(nameof(PanelId));
        this.RaisePropertyChanged(nameof(IsPressed));
        this.RaisePropertyChanged(nameof(IsDragging));
        this.RaisePropertyChanged(nameof(ShowsMark));
    }

    private void SetInsertion(DashboardInsertionTarget? insertion)
    {
        if (Equals(_insertion, insertion)) return;
        _insertion = insertion;
        this.RaisePropertyChanged(nameof(Insertion));
        this.RaisePropertyChanged(nameof(ShowsMark));
        this.RaisePropertyChanged(nameof(MarkX));
        this.RaisePropertyChanged(nameof(MarkY));
        this.RaisePropertyChanged(nameof(MarkWidth));
        this.RaisePropertyChanged(nameof(MarkHeight));
    }
}
