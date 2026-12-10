using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using GUIClient.Models;
using Material.Icons;
using Model.Entities;

namespace GUIClient.Tools.Entities;

/// <summary>
/// Turns the entity list into the Entities screen's nodes and owns what must survive a rebuild (S64): the selected
/// id, the user's expansion, the filter and the sort. Avalonia-free, so the screen's rules are tested without a
/// window; the view-model only wires it to the tree view, the form and the state file.
/// </summary>
public sealed class EntityTreePresenter
{
    private readonly Func<string, string> _typeLabel;
    private readonly Func<string, MaterialIconKind> _icon;
    private readonly string _leftLabel;
    private readonly Dictionary<int, TreeNode> _visible = new();
    private HashSet<int> _inTree = new();
    private ObservableCollection<TreeNode> _roots = new();
    private EntityTypeOrder? _order;
    private EntityTreeFilterResult? _lastResult;
    private bool _narrowing;

    /// <param name="leftLabel">The localized badge a person who has left carries in the tree (T497).</param>
    public EntityTreePresenter(Func<string, string> typeLabel, Func<string, MaterialIconKind> icon,
        EntityTreeViewState? state = null, string leftLabel = "")
    {
        _typeLabel = typeLabel;
        _icon = icon;
        _leftLabel = leftLabel;
        State = state ?? new EntityTreeViewState();
    }

    /// <summary>Raised whenever <see cref="State"/> changes in a way worth saving.</summary>
    public event Action? StateChanged;

    public EntityTreeViewState State { get; private set; }

    /// <summary>The name filter: part of the filter, never of the saved state.</summary>
    public string FilterText { get; set; } = "";

    public EntityTreeFilter Filter => new()
    {
        Types = State.TypeFilter.ToHashSet(StringComparer.Ordinal),
        Text = FilterText,
        ShowInactive = State.ShowInactive
    };

    public int MatchCount => _lastResult?.MatchCount ?? 0;
    public int Total => _lastResult?.Total ?? 0;

    /// <summary>The state of another user (a sign-in as someone else), or the one just read from disk.</summary>
    public void ReplaceState(EntityTreeViewState state) => State = state;

    public ObservableCollection<TreeNode> Build(IReadOnlyList<EntityTreeItem> items, EntitiesConfiguration configuration)
    {
        // The old nodes leave the tree: whatever their containers report on the way out is not the user's doing.
        foreach (var old in _visible.Values) old.ExpansionChanged = null;
        _visible.Clear();

        _order = new EntityTypeOrder(configuration);
        var forest = EntityTreeBuilder.Build(items, _order, State.SortMode);
        var filter = Filter;
        _lastResult = EntityTreeFiltering.Apply(forest, filter);
        _narrowing = filter.IsNarrowing;
        _inTree = EntityTreeBuilder.Flatten(forest).Select(b => b.Item.Id).ToHashSet();
        _roots = Materialize(forest, null);
        return _roots;
    }

    /// <summary>Drops ids the user can no longer read and types no longer defined (S64 §1).</summary>
    public bool Prune(IEnumerable<EntityTreeItem> items, EntitiesConfiguration configuration)
    {
        var changed = State.PruneTo(items.Select(i => i.Id).ToHashSet(), configuration.Definitions.Keys);
        if (changed) StateChanged?.Invoke();
        return changed;
    }

    public TreeNode? Find(int id) => _visible.GetValueOrDefault(id);

    /// <summary>In the tree, but the filter hides it.</summary>
    public bool IsHiddenByFilter(int id) => _inTree.Contains(id) && !_visible.ContainsKey(id);

    /// <summary>Expands every ancestor of <paramref name="node"/>, so the tree shows it.</summary>
    public static void Reveal(TreeNode node)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent) parent.IsExpanded = true;
    }

    public void Select(int? id)
    {
        if (State.SelectedEntityId == id) return;
        State.SelectedEntityId = id;
        StateChanged?.Invoke();
    }

    public void SetSortMode(EntityTreeSortMode mode) => Change(State.SortMode != mode, () => State.SortMode = mode);

    public void SetShowInactive(bool show) => Change(State.ShowInactive != show, () => State.ShowInactive = show);

    public void SetFilterVisible(bool visible) =>
        Change(State.IsFilterVisible != visible, () => State.IsFilterVisible = visible);

    public void SetTypeFilter(IEnumerable<string> types)
    {
        var wanted = types.Distinct(StringComparer.Ordinal).ToList();
        Change(!wanted.SequenceEqual(State.TypeFilter), () => State.TypeFilter = wanted);
    }

    /// <summary>Clears the three criteria. The user's expansion is untouched, so the next build restores it.</summary>
    public void ClearFilter()
    {
        FilterText = "";
        Change(State.TypeFilter.Count > 0 || !State.ShowInactive, () =>
        {
            State.TypeFilter = new List<string>();
            State.ShowInactive = true;
        });
    }

    /// <summary>
    /// A save changed whether a person has left (T497): its node takes the new state in place, as <see cref="Rename"/>
    /// does the name. False when the node is not shown.
    /// </summary>
    public bool SetHasLeft(int id, bool hasLeft)
    {
        if (!_visible.TryGetValue(id, out var node)) return false;
        node.HasLeft = hasLeft;
        return true;
    }

    /// <summary>The first visible node, in display order, whose name starts with <paramref name="prefix"/>.</summary>
    public TreeNode? FindFirstStartingWith(string prefix)
    {
        var wanted = EntityTreeFiltering.Normalize(prefix.Trim());
        return Walk(_roots).FirstOrDefault(n =>
            EntityTreeFiltering.Normalize(n.Title).StartsWith(wanted, StringComparison.Ordinal));
    }

    /// <summary>
    /// A save renamed an entity: its node takes the name in place and moves among its siblings if the name changes
    /// its position. The node object is kept, so the selection and the expansion stay with it.
    /// </summary>
    public bool Rename(int id, string name)
    {
        if (_order is null || !_visible.TryGetValue(id, out var node)) return false;

        node.Title = name;
        var siblings = node.Parent?.SubNodes ?? _roots;
        var ordered = EntityTreeOrdering.OrderSiblings(siblings.Select(Project), node.Parent?.Type, _order,
            State.SortMode);
        var target = ordered.Select(i => i.Id).ToList().IndexOf(id);
        var current = siblings.IndexOf(node);
        if (target >= 0 && current >= 0 && target != current) siblings.Move(current, target);
        MarkGroups(siblings);
        return true;
    }

    private ObservableCollection<TreeNode> Materialize(IReadOnlyList<EntityTreeBranch> level, TreeNode? parent)
    {
        var nodes = new ObservableCollection<TreeNode>();
        foreach (var branch in level)
        {
            var item = branch.Item;
            if (!_lastResult!.IsVisible(item.Id)) continue;

            var expanded = State.ExpandedEntityIds.Contains(item.Id)
                           || (_narrowing && _lastResult.AutoExpand.Contains(item.Id));
            var node = new TreeNode(item.Id, item.Name, item.Type, _typeLabel(item.Type), _icon(item.Type),
                !item.IsActive, expanded, parent)
            {
                HasLeft = item.HasLeft,
                LeftLabel = _leftLabel
            };
            node.SubNodes = Materialize(branch.Children, node);
            node.ExpansionChanged = OnExpansionChanged;
            _visible[item.Id] = node;
            nodes.Add(node);
        }

        MarkGroups(nodes);
        return nodes;
    }

    /// <summary>The type label marks where each run of one type starts, on levels that mix types (S64 §3).</summary>
    private void MarkGroups(IList<TreeNode> siblings)
    {
        var mixed = siblings.Select(n => n.Type).Distinct(StringComparer.Ordinal).Skip(1).Any();
        string? previous = null;
        foreach (var node in siblings)
        {
            node.ShowTypeLabel = mixed && State.SortMode == EntityTreeSortMode.TypeThenName
                                       && !string.Equals(node.Type, previous, StringComparison.Ordinal);
            previous = node.Type;
        }
    }

    /// <summary>The user's expansion is saved; what they toggle while a name or type filter is set is the filter's.</summary>
    private void OnExpansionChanged(TreeNode node, bool expanded)
    {
        if (_narrowing) return;
        var changed = expanded
            ? State.ExpandedEntityIds.Add(node.EntityId)
            : State.ExpandedEntityIds.Remove(node.EntityId);
        if (changed) StateChanged?.Invoke();
    }

    private void Change(bool changed, Action apply)
    {
        if (!changed) return;
        apply();
        StateChanged?.Invoke();
    }

    private static EntityTreeItem Project(TreeNode node) =>
        new(node.EntityId, node.Parent?.EntityId, node.Type, node.Title, !node.IsInactive, node.HasLeft);

    private static IEnumerable<TreeNode> Walk(IEnumerable<TreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var descendant in Walk(node.SubNodes)) yield return descendant;
        }
    }
}
