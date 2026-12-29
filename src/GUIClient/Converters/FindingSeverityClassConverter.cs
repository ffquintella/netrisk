using System;
using System.Globalization;
using Avalonia.Data.Converters;
using GUIClient.Tools.Severity;

namespace GUIClient.Converters;

/// <summary>The style class (<c>s0</c>..<c>s4</c>) of a finding from its stored severity digit, for the severity edge (S83).</summary>
public class FindingSeverityClassConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        SeverityScale.SeverityClass(SeverityScale.FromFindingSeverity(value as string));

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
