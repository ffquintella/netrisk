using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;
using Model.Authentication;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// One type of the [Add panel] catalogue as the customise mode shows it (S61 §6.2): its name and one-line description,
/// whether it is already on the dashboard, and — when it cannot be added — why, as visible text (never only a tooltip:
/// a disabled button takes no focus, so a keyboard user would never reach it).
/// </summary>
public sealed class DashboardPickerItem : IDisposable
{
    internal DashboardPickerItem(DashboardPanelChoice choice, AuthenticatedUserInfo? user, Action<string> add, TextLookup text,
        CultureInfo culture)
    {
        Type = choice.Descriptor.Key;
        StrName = DashboardHostTexts.Lookup(text, choice.Descriptor.NameKey);
        StrDescription = DashboardHostTexts.Lookup(text, choice.Descriptor.DescriptionKey);
        IsEnabled = choice.IsEnabled;
        IsPresent = choice.IsPresent;
        Reason = DashboardEditMessages.Text(choice, user, text, culture);
        StrAdd = DashboardHostTexts.Lookup(text, DashboardCustomiseTexts.PickerAdd);
        StrPresent = DashboardHostTexts.Lookup(text, DashboardCustomiseTexts.PickerPresent);
        AddName = string.Format(culture, DashboardHostTexts.Lookup(text, DashboardCustomiseTexts.ActionFormat), StrAdd, StrName);
        BtAddClicked = ReactiveCommand.Create(() => add(Type));
    }

    public string Type { get; }

    public string StrName { get; }

    public string StrDescription { get; }

    public bool IsEnabled { get; }

    /// <summary>Already on the dashboard (a single-instance type is shown marked, §6.2).</summary>
    public bool IsPresent { get; }

    /// <summary>Why it cannot be added ("requires the Vulnerabilities permission"); null when it can.</summary>
    public string? Reason { get; }

    public bool HasReason => Reason is not null;

    /// <summary>The "on your dashboard" mark: a present type that can still be added (a single one says so in its reason).</summary>
    public bool ShowsPresent => IsPresent && Reason is null;

    public string StrAdd { get; }

    public string StrPresent { get; }

    /// <summary>"Add: Risks over time".</summary>
    public string AddName { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtAddClicked { get; }

    public void Dispose() => BtAddClicked.Dispose();
}

/// <summary>One category of the catalogue, in the category order.</summary>
public sealed record DashboardPickerGroup(DashboardPanelCategory Category, string StrName, IReadOnlyList<DashboardPickerItem> Items);

/// <summary>
/// Builds the catalogue the customise mode offers: <see cref="DashboardPanelPicker"/>'s groups — every type, disabled with
/// the reason, never hidden for a missing permission — less the types this version has no view for (T457 and T459 add
/// the index and vendor ones), which would only add a card that says "unavailable in this version". A category left
/// with nothing is left out.
/// </summary>
public static class DashboardPickerItems
{
    public static IReadOnlyList<DashboardPickerGroup> Build(DashboardLayout layout, AuthenticatedUserInfo? user,
        Func<string, bool> canRender, Action<string> add, TextLookup text, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(canRender);
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(text);
        return DashboardPanelPicker.Groups(layout, user)
            .Select(g => new
            {
                g.Category,
                g.NameKey,
                Choices = g.Choices.Where(c => canRender(c.Descriptor.Key)).ToList()
            })
            .Where(g => g.Choices.Count > 0)
            .Select(g => new DashboardPickerGroup(g.Category, DashboardHostTexts.Lookup(text, g.NameKey),
                g.Choices.Select(c => new DashboardPickerItem(c, user, add, text, culture)).ToList()))
            .ToList();
    }
}
