using Avalonia;
using Avalonia.Controls;

namespace AvaloniaExtraControls.Controls;

/// <summary>
/// A headline number with its caption — the "how many, how bad" tile of a dashboard card (S83).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Value"/>, <see cref="Caption"/> and <see cref="Delta"/> are strings the view-model has already
/// formatted and localised, so the control carries no culture logic. The optional content is a trailing slot, below
/// the number, for a sparkline.
/// </para>
/// <para>
/// <see cref="SeverityClass"/> is one of <c>s0</c>..<c>s4</c> (the severity scale the pills already use; the mapping
/// lives in <c>GUIClient.Tools.Severity.SeverityScale</c>, which is tested). The control only adds that class to
/// itself; WindowStyles decides what colour it means, so the control carries no colours.
/// </para>
/// </remarks>
public class KpiTile : ContentControl
{
    public static readonly StyledProperty<string?> ValueProperty =
        AvaloniaProperty.Register<KpiTile, string?>(nameof(Value));

    public static readonly StyledProperty<string?> CaptionProperty =
        AvaloniaProperty.Register<KpiTile, string?>(nameof(Caption));

    public static readonly StyledProperty<string?> DeltaProperty =
        AvaloniaProperty.Register<KpiTile, string?>(nameof(Delta));

    public static readonly StyledProperty<string?> SeverityClassProperty =
        AvaloniaProperty.Register<KpiTile, string?>(nameof(SeverityClass));

    /// <summary>The number, already formatted.</summary>
    public string? Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>What the number counts, above it.</summary>
    public string? Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    /// <summary>A change beside the number ("+3 this week"); hidden when empty.</summary>
    public string? Delta
    {
        get => GetValue(DeltaProperty);
        set => SetValue(DeltaProperty, value);
    }

    /// <summary><c>s0</c>..<c>s4</c>: the severity the value is coloured by. Empty keeps the plain text colour.</summary>
    public string? SeverityClass
    {
        get => GetValue(SeverityClassProperty);
        set => SetValue(SeverityClassProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(KpiTile);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property != SeverityClassProperty) return;

        if (change.OldValue is string old && old.Length > 0) Classes.Remove(old);
        if (change.NewValue is string next && next.Length > 0) Classes.Add(next);
    }
}
