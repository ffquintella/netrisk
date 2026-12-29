using System;
using System.Globalization;
using Avalonia.Data.Converters;
using DAL.Enums;
using GUIClient.Tools.Severity;

namespace GUIClient.Converters;

/// <summary>The style class (<c>s0</c>..<c>s4</c>) of an incident from its nullable severity, for the severity edge (S83).</summary>
public class IncidentSeverityClassConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        SeverityScale.SeverityClass(SeverityScale.FromIncidentSeverity(value is IncidentSeverity s ? (int)s : null));

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
