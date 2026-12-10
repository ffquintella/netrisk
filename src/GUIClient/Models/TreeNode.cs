using System;
using System.Collections.ObjectModel;
using GUIClient.Tools.Entities;
using Material.Icons;
using ReactiveUI;

namespace GUIClient.Models;

/// <summary>
/// One node of the Entities tree. Its expansion lives here, not in the realised <c>TreeViewItem</c> (S64 §1): the
/// view binds <see cref="IsExpanded"/> two-way, and every change reaches <see cref="ExpansionChanged"/>, so a rebuild
/// of the tree can re-apply it to nodes that were never scrolled into view.
/// </summary>
public class TreeNode : ReactiveObject
{
    public TreeNode(int entityId, string title, string type, string typeLabel, MaterialIconKind icon,
        bool isInactive = false, bool isExpanded = false, TreeNode? parent = null)
    {
        EntityId = entityId;
        _title = title;
        Type = type;
        ColorKey = EntityTypeColors.ColorKeyOf(type);
        TypeLabel = typeLabel;
        Icon = icon;
        IsInactive = isInactive;
        _isExpanded = isExpanded;
        Parent = parent;
    }

    public int EntityId { get; }

    /// <summary>The node above this one in the tree as built; null for a root.</summary>
    public TreeNode? Parent { get; }

    private string _title;
    public string Title
    {
        get => _title;
        set => this.RaiseAndSetIfChanged(ref _title, value);
    }

    /// <summary>The definition key (<c>organization</c>, <c>person</c>, …).</summary>
    public string Type { get; }

    /// <summary>The style class of the type's colour family (S64 §6), which paints the icon and the type label.</summary>
    public string ColorKey { get; }

    /// <summary>The type's localized name: every node's tooltip, and the group label of <see cref="ShowTypeLabel"/>.</summary>
    public string TypeLabel { get; }

    private bool _showTypeLabel;

    /// <summary>True on the first node of a run of siblings of one type, while the tree is ordered by type (S64 §3).</summary>
    public bool ShowTypeLabel
    {
        get => _showTypeLabel;
        set => this.RaiseAndSetIfChanged(ref _showTypeLabel, value);
    }

    public bool IsInactive { get; }

    private bool _hasLeft;

    /// <summary>
    /// A person who has left its parent entity (T497): the view dims the node and shows <see cref="LeftLabel"/> after
    /// the name, so the state is said in text and not by the dimming alone (ui-standard §2.6).
    /// </summary>
    public bool HasLeft
    {
        get => _hasLeft;
        set => this.RaiseAndSetIfChanged(ref _hasLeft, value);
    }

    /// <summary>The localized "left" badge shown while <see cref="HasLeft"/>; supplied by the presenter.</summary>
    public string LeftLabel { get; init; } = "";

    public MaterialIconKind Icon { get; }

    private ObservableCollection<TreeNode> _subNodes = new();
    public ObservableCollection<TreeNode> SubNodes
    {
        get => _subNodes;
        set => this.RaiseAndSetIfChanged(ref _subNodes, value);
    }

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            ExpansionChanged?.Invoke(this, value);
        }
    }

    /// <summary>Told of every expansion change after construction; cleared when the node leaves the tree.</summary>
    public Action<TreeNode, bool>? ExpansionChanged { get; set; }
}
