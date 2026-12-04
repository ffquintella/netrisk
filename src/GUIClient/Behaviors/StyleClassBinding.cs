using Avalonia;

namespace GUIClient.Behaviors;

/// <summary>
/// Adds the style class named by a bound string to a control, and removes the previous one when the string changes.
/// For a class chosen per item, like an entity's colour family (S64 §6): the view binds a name, the style sheet
/// decides the colour, and no code touches a brush.
/// </summary>
public static class StyleClassBinding
{
    public static readonly AttachedProperty<string?> ClassProperty =
        AvaloniaProperty.RegisterAttached<StyledElement, string?>("Class", typeof(StyleClassBinding));

    static StyleClassBinding()
    {
        ClassProperty.Changed.AddClassHandler<StyledElement>((element, args) =>
        {
            if (args.OldValue is string previous && !string.IsNullOrWhiteSpace(previous))
                element.Classes.Remove(previous);
            if (args.NewValue is string current && !string.IsNullOrWhiteSpace(current))
                element.Classes.Add(current);
        });
    }

    public static void SetClass(StyledElement element, string? value) => element.SetValue(ClassProperty, value);

    public static string? GetClass(StyledElement element) => element.GetValue(ClassProperty);
}
