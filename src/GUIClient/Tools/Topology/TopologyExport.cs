using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Model.Topology;

namespace GUIClient.Tools.Topology;

/// <summary>
/// The map as files (S83, M112, T718). The CSV is one row per host with its subnet, location and severity; the SVG redraws the
/// current layout with colours the caller resolves from the theme, so the file matches the screen. Both neutralise a cell or
/// a label that could be read as a formula or as markup.
/// </summary>
public static class TopologyExport
{
    public static readonly string[] CsvColumns = ["host", "ip", "subnet", "network", "location", "severity", "open_findings", "internet_facing"];

    public static string ToCsv(TopologyGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var boxes = graph.Containers.ToDictionary(c => c.Key, StringComparer.Ordinal);
        var locations = graph.Locations.ToDictionary(l => l.Id, l => l.Name);
        var sb = new StringBuilder();
        sb.Append(string.Join(',', CsvColumns)).Append("\r\n");

        foreach (var h in graph.Hosts.Where(h => !h.InferredRouter).OrderBy(h => h.HostId))
        {
            boxes.TryGetValue(h.ContainerKey, out var box);
            var location = box?.LocationId is { } l && locations.TryGetValue(l, out var n) ? n : string.Empty;
            sb.Append(string.Join(',',
                Cell(h.Name), Cell(h.Ip), Cell(box is { Automatic: false } ? box.Name : string.Empty), Cell(box?.Cidr), Cell(location),
                h.Severity.ToString(CultureInfo.InvariantCulture), h.OpenFindings.ToString(CultureInfo.InvariantCulture),
                h.InternetFacing ? "1" : "0")).Append("\r\n");
        }

        return sb.ToString();
    }

    /// <summary>One CSV cell: quoted, quotes doubled, and a leading <c>= + - @</c> or tab defused so a spreadsheet will not run it.</summary>
    public static string Cell(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length > 0 && "=+-@\t\r".Contains(text[0])) text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    /// <param name="colourOf">The CSS colour (<c>#rrggbb</c>) of a style class (<c>s0</c>..<c>s4</c>, <c>router</c>), <c>surface</c> or <c>text</c>.</param>
    public static string ToSvg(TopologyLayoutResult layout, Func<string, string> colourOf)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(colourOf);

        var inv = CultureInfo.InvariantCulture;
        string N(double v) => v.ToString("0.##", inv);
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{N(layout.Width)}\" height=\"{N(layout.Height)}\" viewBox=\"0 0 {N(layout.Width)} {N(layout.Height)}\" font-family=\"sans-serif\" font-size=\"11\">\n");
        sb.Append($"<rect width=\"100%\" height=\"100%\" fill=\"{Attr(colourOf("surface"))}\"/>\n");

        foreach (var l in layout.Locations)
        {
            sb.Append($"<rect x=\"{N(l.Rect.X)}\" y=\"{N(l.Rect.Y)}\" width=\"{N(l.Rect.Width)}\" height=\"{N(l.Rect.Height)}\" rx=\"6\" fill=\"none\" stroke=\"{Attr(colourOf("text"))}\" stroke-dasharray=\"4 3\"/>\n");
            sb.Append($"<text x=\"{N(l.Rect.X + 8)}\" y=\"{N(l.Rect.Y + 15)}\" fill=\"{Attr(colourOf("text"))}\" font-weight=\"bold\">{Esc(l.Location.Name)}</text>\n");
        }

        foreach (var c in layout.Containers)
        {
            var colour = colourOf(TopologyAppearance.ContainerClass(c.Container));
            var title = string.IsNullOrEmpty(c.Container.Cidr) ? c.Container.Name : $"{c.Container.Name} {c.Container.Cidr}".Trim();
            sb.Append($"<rect x=\"{N(c.Rect.X)}\" y=\"{N(c.Rect.Y)}\" width=\"{N(c.Rect.Width)}\" height=\"{N(c.Rect.Height)}\" rx=\"5\" fill=\"none\" stroke=\"{Attr(colour)}\" stroke-width=\"2\"/>\n");
            sb.Append($"<text x=\"{N(c.Rect.X + 8)}\" y=\"{N(c.Rect.Y + 17)}\" fill=\"{Attr(colourOf("text"))}\">{Esc(title)}</text>\n");
        }

        foreach (var e in layout.Edges)
            sb.Append($"<line x1=\"{N(e.From.X)}\" y1=\"{N(e.From.Y)}\" x2=\"{N(e.To.X)}\" y2=\"{N(e.To.Y)}\" stroke=\"{Attr(colourOf("text"))}\" stroke-opacity=\"0.5\"{(e.Edge.Kind == "manual" ? " stroke-dasharray=\"5 3\"" : "")}/>\n");

        foreach (var h in layout.Hosts)
        {
            var colour = colourOf(TopologyAppearance.HostClass(h.Host));
            var ring = h.Host.InternetFacing
                ? $"<circle cx=\"{N(h.Center.X)}\" cy=\"{N(h.Center.Y)}\" r=\"{N(h.Radius + 3)}\" fill=\"none\" stroke=\"{Attr(colourOf("text"))}\" stroke-width=\"1.5\"/>"
                : string.Empty;
            sb.Append(ring).Append($"<circle cx=\"{N(h.Center.X)}\" cy=\"{N(h.Center.Y)}\" r=\"{N(h.Radius)}\" fill=\"{Attr(colour)}\"><title>{Esc(h.Host.Name)}</title></circle>\n");
        }

        sb.Append("</svg>\n");
        return sb.ToString();
    }

    private static string Esc(string? text) => System.Security.SecurityElement.Escape(text ?? string.Empty) ?? string.Empty;

    private static string Attr(string value) => Esc(value);
}
