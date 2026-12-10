using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using GUIClient.Models;
using GUIClient.Tools.Entities;
using JetBrains.Annotations;
using Material.Icons;
using Xunit;
using static GUIClient.Tests.Tools.Entities.EntityTreeFixtures;

namespace GUIClient.Tests.Tools.Entities;

/// <summary>
/// S64 §1 and §4: every rebuild of the tree used to drop the selection and the expansion, which lived only in the
/// realised tree view items. The presenter keeps them, and keeps the filter's expansion apart from the user's.
/// </summary>
[TestSubject(typeof(EntityTreePresenter))]
public class EntityTreePresenterTest
{
    private int _stateChanges;

    private EntityTreePresenter Presenter(EntityTreeViewState? state = null)
    {
        var presenter = new EntityTreePresenter(type => "label:" + type, _ => MaterialIconKind.Folder, state);
        presenter.StateChanged += () => _stateChanges++;
        return presenter;
    }

    private static ObservableCollection<TreeNode> Build(EntityTreePresenter presenter) =>
        presenter.Build(Items(), Configuration());

    [Fact]
    public void TestARebuildReappliesTheSavedExpansionToNodesNeverShown()
    {
        var presenter = Presenter(new EntityTreeViewState { ExpandedEntityIds = [1, 2, 4] });

        Build(presenter);

        Assert.True(presenter.Find(1)!.IsExpanded);
        Assert.True(presenter.Find(4)!.IsExpanded);
        Assert.False(presenter.Find(3)!.IsExpanded);
    }

    [Fact]
    public void TestTheUsersExpansionIsRecordedAndSurvivesTheNextBuild()
    {
        var presenter = Presenter();
        Build(presenter);

        presenter.Find(1)!.IsExpanded = true;
        presenter.Find(2)!.IsExpanded = true;
        presenter.Find(2)!.IsExpanded = false;

        Assert.Equal(new HashSet<int> { 1 }, presenter.State.ExpandedEntityIds);
        Assert.Equal(3, _stateChanges);

        Build(presenter);
        Assert.True(presenter.Find(1)!.IsExpanded);
        Assert.False(presenter.Find(2)!.IsExpanded);
    }

    [Fact]
    public void TestANodeOfAnEarlierBuildNoLongerReportsItsExpansion()
    {
        var presenter = Presenter();
        Build(presenter);
        var stale = presenter.Find(3)!;

        Build(presenter);
        stale.IsExpanded = true;

        Assert.Empty(presenter.State.ExpandedEntityIds);
    }

    [Fact]
    public void TestClearingTheFilterRestoresTheUsersExpansion()
    {
        var presenter = Presenter(new EntityTreeViewState { ExpandedEntityIds = [2, 3] });
        Build(presenter);

        presenter.FilterText = "ana";
        Build(presenter);
        Assert.True(presenter.Find(1)!.IsExpanded);       // auto-expanded on the way to Ana
        Assert.True(presenter.Find(4)!.IsExpanded);
        Assert.Null(presenter.Find(3));                   // IT holds no match
        // Toggles under the filter are the filter's: neither reaches the saved expansion.
        presenter.Find(2)!.IsExpanded = false;
        presenter.Find(6)!.IsExpanded = true;
        Assert.Equal(0, _stateChanges);

        presenter.ClearFilter();
        Build(presenter);

        Assert.Equal(new HashSet<int> { 2, 3 }, presenter.State.ExpandedEntityIds);
        Assert.False(presenter.Find(1)!.IsExpanded);
        Assert.True(presenter.Find(2)!.IsExpanded);
        Assert.True(presenter.Find(3)!.IsExpanded);
        Assert.False(presenter.Find(4)!.IsExpanded);
        Assert.False(presenter.Find(6)!.IsExpanded);
        Assert.False(presenter.Filter.IsActive);
    }

    [Fact]
    public void TestAFilteredOutSelectionIsKeptInTheState()
    {
        var presenter = Presenter();
        presenter.Select(7);
        presenter.SetTypeFilter(["team"]);

        Build(presenter);

        Assert.Null(presenter.Find(7));
        Assert.True(presenter.IsHiddenByFilter(7));
        Assert.False(presenter.IsHiddenByFilter(99));
        Assert.Equal(7, presenter.State.SelectedEntityId);
        Assert.Equal(1, presenter.MatchCount);
        Assert.Equal(7, presenter.Total);
    }

    [Fact]
    public void TestRevealExpandsEveryAncestor()
    {
        var presenter = Presenter();
        Build(presenter);

        EntityTreePresenter.Reveal(presenter.Find(6)!);

        Assert.Equal(new HashSet<int> { 1, 2, 4 }, presenter.State.ExpandedEntityIds);
        Assert.False(presenter.Find(6)!.IsExpanded);
    }

    [Fact]
    public void TestPruningDropsASelectionThatNoLongerExists()
    {
        var presenter = Presenter(new EntityTreeViewState { SelectedEntityId = 99, ExpandedEntityIds = [1, 98] });

        Assert.True(presenter.Prune(Items(), Configuration()));

        Assert.Null(presenter.State.SelectedEntityId);
        Assert.Equal(new HashSet<int> { 1 }, presenter.State.ExpandedEntityIds);
        Assert.Equal(1, _stateChanges);
    }

    [Fact]
    public void TestTheTypeLabelMarksWhereEachTypeStartsOnAMixedLevel()
    {
        var presenter = Presenter();
        var roots = Build(presenter);

        var underAcme = presenter.Find(1)!.SubNodes;
        Assert.Equal([2, 3, 5], underAcme.Select(n => n.EntityId));
        Assert.Equal([true, false, true], underAcme.Select(n => n.ShowTypeLabel));
        Assert.Equal("label:organizationUnit", underAcme[0].TypeLabel);
        Assert.Equal([true, true], roots.Select(n => n.ShowTypeLabel));
        // A level of one type needs no label: the tooltip names it.
        Assert.False(presenter.Find(4)!.ShowTypeLabel);
        Assert.True(presenter.Find(5)!.IsInactive);
    }

    [Fact]
    public void TestSortingByNameMixesTheTypesAndDropsTheLabels()
    {
        var presenter = Presenter();
        presenter.SetSortMode(EntityTreeSortMode.Name);

        Build(presenter);

        var underAcme = presenter.Find(1)!.SubNodes;
        Assert.Equal([5, 2, 3], underAcme.Select(n => n.EntityId)); // Bruno, Finance, IT
        Assert.All(underAcme, n => Assert.False(n.ShowTypeLabel));
        Assert.Equal(EntityTreeSortMode.Name, presenter.State.SortMode);
    }

    [Fact]
    public void TestARenameMovesTheSameNodeAmongItsSiblings()
    {
        var presenter = Presenter();
        Build(presenter);
        var finance = presenter.Find(2)!;

        Assert.True(presenter.Rename(2, "Treasury"));

        var underAcme = presenter.Find(1)!.SubNodes;
        Assert.Equal([3, 2, 5], underAcme.Select(n => n.EntityId));
        Assert.Same(finance, presenter.Find(2));
        Assert.Equal("Treasury", finance.Title);
        Assert.False(presenter.Rename(99, "Nobody"));
    }

    [Fact]
    public void TestTheSearchFindsTheFirstVisibleNameInTreeOrder()
    {
        var presenter = Presenter();
        Build(presenter);

        Assert.Equal(6, presenter.FindFirstStartingWith("an")!.EntityId);
        Assert.Equal(7, presenter.FindFirstStartingWith("Z")!.EntityId);
        Assert.Null(presenter.FindFirstStartingWith("Payroll"));

        presenter.FilterText = "zed";
        Build(presenter);
        Assert.Null(presenter.FindFirstStartingWith("an"));
    }

    [Fact]
    public void TestOnlyARealChangeIsReportedAsOne()
    {
        var presenter = Presenter();

        presenter.Select(null);
        presenter.SetSortMode(EntityTreeSortMode.TypeThenName);
        presenter.SetShowInactive(true);
        presenter.SetTypeFilter([]);
        presenter.ClearFilter();
        Assert.Equal(0, _stateChanges);

        presenter.SetShowInactive(false);
        presenter.SetFilterVisible(true);
        Assert.Equal(2, _stateChanges);
    }

    // ---- T497: a person who has left its parent entity --------------------------------------------------------------

    private static List<EntityTreeItem> ItemsWithAnaLeft() =>
        Items().Select(i => i.Id == 6 ? i with { HasLeft = true } : i).ToList();

    [Fact]
    public void TestAPersonWhoLeftIsMarkedAndCarriesTheLocalizedBadge()
    {
        var presenter = new EntityTreePresenter(type => type, _ => MaterialIconKind.Folder, leftLabel: "saiu");

        presenter.Build(ItemsWithAnaLeft(), Configuration());

        var ana = presenter.Find(6)!;
        Assert.True(ana.HasLeft);
        Assert.Equal("saiu", ana.LeftLabel);
        Assert.False(ana.IsInactive); // still an active record: listed, not filtered as inactive
        Assert.False(presenter.Find(7)!.HasLeft);
    }

    /// <summary>A person who left is still shown with "show inactive" off: leaving is not the record's status.</summary>
    [Fact]
    public void TestAPersonWhoLeftIsNotHiddenByTheInactiveFilter()
    {
        var presenter = Presenter();
        presenter.SetShowInactive(false);

        presenter.Build(ItemsWithAnaLeft(), Configuration());

        Assert.NotNull(presenter.Find(6));
        Assert.Null(presenter.Find(5)); // Bruno's status is inactive
    }

    [Fact]
    public void TestASaveThatMarksAPersonAsLeftChangesTheSameNodeInPlace()
    {
        var presenter = Presenter();
        Build(presenter);
        var ana = presenter.Find(6)!;

        Assert.True(presenter.SetHasLeft(6, true));
        Assert.Same(ana, presenter.Find(6));
        Assert.True(ana.HasLeft);

        Assert.True(presenter.SetHasLeft(6, false));
        Assert.False(ana.HasLeft);
        Assert.False(presenter.SetHasLeft(99, true));
    }

    /// <summary>A rename re-sorts the siblings from the nodes; the left mark must survive that projection.</summary>
    [Fact]
    public void TestARenameKeepsThePersonsLeftMark()
    {
        var presenter = Presenter();
        presenter.Build(ItemsWithAnaLeft(), Configuration());

        Assert.True(presenter.Rename(6, "Ana Maria"));

        Assert.True(presenter.Find(6)!.HasLeft);
    }
}
