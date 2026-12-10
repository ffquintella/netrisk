using AvaloniaExtraControls.Models;
using AvaloniaExtraControls.MultiSelect;
using GUIClient.UiTests.Infrastructure;
using GUIClient.ViewModels.Entities;
using Xunit;

namespace GUIClient.UiTests.Flows;

/// <summary>
/// Regression: the entity form's multi-valued fields (Aplicações, Unidade Organizacional, …) did not save what the
/// user selected. <c>MultiSelect</c> hands back a lazy <c>IEnumerable&lt;SelectEntity&gt;</c> when an item moves; the
/// field view-model declared <c>List&lt;SelectEntity&gt;</c>, so the TwoWay binding could not write back, failed
/// silently, and the save sent the selection the form loaded with.
/// </summary>
public class EntityMultiSelectBindingTest
{
    [UiTheory]
    [InlineData(nameof(EntityFieldViewModel.SelectedItems), nameof(MultiSelect.SelectedItems))]
    [InlineData(nameof(EntityFieldViewModel.AvailableItems), nameof(MultiSelect.AvailableItems))]
    public void TestFieldViewModelPropertyAcceptsWhatTheMultiSelectProduces(string viewModelProperty, string controlProperty)
    {
        var viewModelType = typeof(EntityFieldViewModel).GetProperty(viewModelProperty)!.PropertyType;
        var controlType = typeof(MultiSelect).GetProperty(controlProperty)!.PropertyType;

        Assert.True(viewModelType.IsAssignableFrom(controlType),
            $"{viewModelProperty} is {viewModelType}, but the control writes back {controlType}: the TwoWay binding would fail silently.");
    }
}
