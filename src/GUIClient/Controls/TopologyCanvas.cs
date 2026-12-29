using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using GUIClient.Tools.Topology;

namespace GUIClient.Controls;

/// <summary>
/// Draws a <see cref="TopologyLayoutResult"/> (S83, M112, T715): boxes for subnets with the colour of their worst host,
/// a disc per host coloured by its worst open finding and sized by how many there are, a ring on those exposed to the
/// internet, and lines for routes. Colours are the theme's <c>NrCriticality*</c> brushes looked up by the style class the
/// layout names, never a literal. There is no animation, so reduced motion needs no special case.
/// Pan with a drag or the arrow keys, zoom with the wheel or + and -, 0 resets; a click on a disc selects its host and a click
/// on a box title raises <see cref="BoxClicked"/> so the owner can collapse it.
/// </summary>
public class TopologyCanvas : Control
{
    public static readonly StyledProperty<TopologyLayoutResult?> LayoutProperty =
        AvaloniaProperty.Register<TopologyCanvas, TopologyLayoutResult?>(nameof(Layout));

    public static readonly StyledProperty<int?> SelectedHostIdProperty =
        AvaloniaProperty.Register<TopologyCanvas, int?>(nameof(SelectedHostId), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double> ZoomProperty = AvaloniaProperty.Register<TopologyCanvas, double>(nameof(Zoom), 1);

    public const double MinZoom = 0.25;
    public const double MaxZoom = 4;
    private const double KeyPan = 40;

    private double _panX, _panY;
    private Point? _dragFrom;
    private Point _dragStart;
    private bool _moved;

    static TopologyCanvas()
    {
        AffectsRender<TopologyCanvas>(LayoutProperty, SelectedHostIdProperty, ZoomProperty);
    }

    public TopologyCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public TopologyLayoutResult? Layout { get => GetValue(LayoutProperty); set => SetValue(LayoutProperty, value); }

    public int? SelectedHostId { get => GetValue(SelectedHostIdProperty); set => SetValue(SelectedHostIdProperty, value); }

    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, Math.Clamp(value, MinZoom, MaxZoom)); }

    /// <summary>Raised with the key of a box whose title was clicked.</summary>
    public event EventHandler<string>? BoxClicked;

    public void ResetView()
    {
        _panX = _panY = 0;
        Zoom = 1;
        InvalidateVisual();
    }

    /// <summary>Draws the current layout onto <paramref name="context"/> with no pan or zoom, for the PNG export.</summary>
    public void RenderUntransformed(DrawingContext context) => Draw(context, includeBackground: true);

    private IBrush Brush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var found) && found is IBrush b ? b : fallback;

    private IBrush ClassBrush(string styleClass) => Brush(TopologyAppearance.BrushKey(styleClass), Brushes.Gray);

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        // A control paints nothing it can be hit on by default, so a press on empty map never reached the drag. A transparent
        // fill over the whole control makes every point of it a target.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        using (context.PushTransform(Matrix.CreateScale(Zoom, Zoom) * Matrix.CreateTranslation(_panX, _panY)))
            Draw(context, includeBackground: false);
    }

    private void Draw(DrawingContext context, bool includeBackground)
    {
        var layout = Layout;
        if (layout is null) return;

        var text = Brush("NrTextPrimary", Brushes.White);
        var muted = Brush("NrTextMuted", Brushes.Gray);
        var strong = Brush("NrBorderStrong", Brushes.Gray);
        if (includeBackground)
            context.DrawRectangle(Brush("NrSurfacePanel1", Brushes.Black), null, new Rect(0, 0, layout.Width, layout.Height));

        foreach (var l in layout.Locations)
        {
            var rect = new Rect(l.Rect.X, l.Rect.Y, l.Rect.Width, l.Rect.Height);
            context.DrawRectangle(null, new Pen(strong, 1, new DashStyle([4, 3], 0)), rect, 6, 6);
            DrawText(context, l.Location.Name, new Point(rect.X + 8, rect.Y + 3), muted, 11, bold: true);
        }

        foreach (var c in layout.Containers)
        {
            var rect = new Rect(c.Rect.X, c.Rect.Y, c.Rect.Width, c.Rect.Height);
            var edge = ClassBrush(TopologyAppearance.ContainerClass(c.Container));
            context.DrawRectangle(Brush("NrSurfacePanel2", Brushes.Transparent), new Pen(edge, 2), rect, 5, 5);
            DrawText(context, TopologyLayout.TitleOf(c.Container), new Point(rect.X + 8, rect.Y + 5), text, 11, bold: c.Depth == 0 && c.Container.Automatic);
        }

        var edgePen = new Pen(muted, 1);
        foreach (var e in layout.Edges)
        {
            var pen = e.Edge.Kind == "manual" ? new Pen(muted, 1.5, new DashStyle([5, 3], 0)) : edgePen;
            context.DrawLine(pen, new Point(e.From.X, e.From.Y), new Point(e.To.X, e.To.Y));
        }

        foreach (var h in layout.Hosts)
        {
            var centre = new Point(h.Center.X, h.Center.Y);
            var fill = ClassBrush(TopologyAppearance.HostClass(h.Host));
            if (h.Host.InternetFacing) context.DrawEllipse(null, new Pen(text, 1.5), centre, h.Radius + 3, h.Radius + 3);
            if (h.Host.HostId == SelectedHostId) context.DrawEllipse(null, new Pen(Brush("NrAccentPrimary", Brushes.White), 3), centre, h.Radius + 6, h.Radius + 6);
            context.DrawEllipse(fill, h.Host.InferredRouter ? new Pen(muted, 1) : null, centre, h.Radius, h.Radius);
        }
    }

    private static void DrawText(DrawingContext context, string value, Point at, IBrush brush, double size, bool bold, double maxWidth = double.MaxValue)
    {
        if (string.IsNullOrEmpty(value)) return;
        var formatted = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal), size, brush)
        {
            MaxTextWidth = Math.Max(10, maxWidth), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
        };
        context.DrawText(formatted, at);
    }

    private Point ToCanvas(Point p) => new((p.X - _panX) / Zoom, (p.Y - _panY) / Zoom);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        _dragFrom = e.GetPosition(this);
        _dragStart = new Point(_panX, _panY);
        _moved = false;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom is not { } from) return;
        var now = e.GetPosition(this);
        if (!_moved && Math.Abs(now.X - from.X) + Math.Abs(now.Y - from.Y) < 4) return;
        _moved = true;
        _panX = _dragStart.X + now.X - from.X;
        _panY = _dragStart.Y + now.Y - from.Y;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        var wasClick = _dragFrom is not null && !_moved;
        _dragFrom = null;
        if (!wasClick || Layout is not { } layout) return;

        var p = ToCanvas(e.GetPosition(this));
        if (TopologyHitTest.HostAt(layout, p.X, p.Y) is { } host) SelectedHostId = host.Host.HostId;
        else if (TopologyHitTest.TitleAt(layout, p.X, p.Y) is { } box) BoxClicked?.Invoke(this, box.Container.Key);
        else SelectedHostId = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var before = ToCanvas(e.GetPosition(this));
        Zoom *= e.Delta.Y > 0 ? 1.1 : 1 / 1.1;
        // Keep the point under the pointer where it was.
        var at = e.GetPosition(this);
        _panX = at.X - before.X * Zoom;
        _panY = at.Y - before.Y * Zoom;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Left: _panX += KeyPan; break;
            case Key.Right: _panX -= KeyPan; break;
            case Key.Up: _panY += KeyPan; break;
            case Key.Down: _panY -= KeyPan; break;
            case Key.OemPlus or Key.Add: Zoom *= 1.2; break;
            case Key.OemMinus or Key.Subtract: Zoom /= 1.2; break;
            case Key.D0 or Key.NumPad0: ResetView(); break;
            default: return;
        }

        InvalidateVisual();
        e.Handled = true;
    }
}
