using System.Globalization;
using AetherDPS.Engine;
using AetherDPS.Engine.Radar;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace AetherDPS.App.Views;

/// <summary>
/// Laufweg eines Spielers aus dem Bot-Radar, von oben. Ist die Karte bekannt (<see cref="Map"/>: Verteron, Altgard,
/// Abyss), liegt der Weg auf den echten Kartenkacheln (wie der Pet-Finder), sonst auf dunklem Grund. Ältere Teile
/// blasser, Halte als Punkte, Halte auf demselben Punkt wie früher (<see cref="BotScore.SameSpot"/>) als roter Ring,
/// die letzte Position als Raute, die eigene Position als violetter Punkt, unten links ein Maßstab.
/// Mausrad zoomt, Ziehen verschiebt, Doppelklick passt wieder ein.
/// </summary>
public sealed class RadarPathView : Control
{
    public static readonly StyledProperty<IReadOnlyList<RadarPoint>?> PointsProperty =
        AvaloniaProperty.Register<RadarPathView, IReadOnlyList<RadarPoint>?>(nameof(Points));
    public static readonly StyledProperty<IBrush?> PathBrushProperty =
        AvaloniaProperty.Register<RadarPathView, IBrush?>(nameof(PathBrush));
    public static readonly StyledProperty<IBrush?> StopBrushProperty =
        AvaloniaProperty.Register<RadarPathView, IBrush?>(nameof(StopBrush));
    public static readonly StyledProperty<IBrush?> HitBrushProperty =
        AvaloniaProperty.Register<RadarPathView, IBrush?>(nameof(HitBrush));
    public static readonly StyledProperty<IBrush?> HeadBrushProperty =
        AvaloniaProperty.Register<RadarPathView, IBrush?>(nameof(HeadBrush));
    public static readonly StyledProperty<IBrush?> LabelBrushProperty =
        AvaloniaProperty.Register<RadarPathView, IBrush?>(nameof(LabelBrush));
    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<RadarPathView>();
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<RadarPathView, string?>(nameof(Label));
    public static readonly StyledProperty<IReadOnlyList<IReadOnlyList<RadarPoint>>?> OtherPathsProperty =
        AvaloniaProperty.Register<RadarPathView, IReadOnlyList<IReadOnlyList<RadarPoint>>?>(nameof(OtherPaths));
    public static readonly StyledProperty<IBrush?> OtherBrushProperty =
        AvaloniaProperty.Register<RadarPathView, IBrush?>(nameof(OtherBrush));
    public static readonly StyledProperty<IReadOnlyList<(float X, float Y)>?> SharedSpotsProperty =
        AvaloniaProperty.Register<RadarPathView, IReadOnlyList<(float X, float Y)>?>(nameof(SharedSpots));
    public static readonly StyledProperty<PetMap?> MapProperty =
        AvaloniaProperty.Register<RadarPathView, PetMap?>(nameof(Map));
    public static readonly StyledProperty<Point?> SelfProperty =
        AvaloniaProperty.Register<RadarPathView, Point?>(nameof(Self));

    static RadarPathView()
    {
        AffectsRender<RadarPathView>(PointsProperty, PathBrushProperty, StopBrushProperty, HitBrushProperty, HeadBrushProperty, LabelBrushProperty,
            LabelProperty, OtherPathsProperty, OtherBrushProperty, SharedSpotsProperty, MapProperty, SelfProperty, HeadLabelProperty);
        // anderer Spieler oder andere Karte → neu einpassen; neue Punkte desselben Spielers lassen Zoom und Ausschnitt stehen
        PointsProperty.Changed.AddClassHandler<RadarPathView>((v, e) =>
        {
            var before = e.OldValue as IReadOnlyList<RadarPoint>;
            var after = e.NewValue as IReadOnlyList<RadarPoint>;
            bool same = before is { Count: > 0 } && after is { Count: > 0 } && before[0] == after[0];
            if (!same) v.manual = false;
        });
        MapProperty.Changed.AddClassHandler<RadarPathView>((v, _) => v.manual = false);
    }

    public IReadOnlyList<RadarPoint>? Points { get => GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public IBrush? PathBrush { get => GetValue(PathBrushProperty); set => SetValue(PathBrushProperty, value); }
    public IBrush? StopBrush { get => GetValue(StopBrushProperty); set => SetValue(StopBrushProperty, value); }
    public IBrush? HitBrush { get => GetValue(HitBrushProperty); set => SetValue(HitBrushProperty, value); }
    public IBrush? HeadBrush { get => GetValue(HeadBrushProperty); set => SetValue(HeadBrushProperty, value); }
    public IBrush? LabelBrush { get => GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    /// <summary>Beschriftung oben links (z. B. „≈ 28 Runden“).</summary>
    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    /// <summary>Wege der Gruppen-Partner, dünn darunter gezeichnet: liegen sie auf derselben Bahn, sieht man es sofort.</summary>
    public IReadOnlyList<IReadOnlyList<RadarPoint>>? OtherPaths { get => GetValue(OtherPathsProperty); set => SetValue(OtherPathsProperty, value); }
    public IBrush? OtherBrush { get => GetValue(OtherBrushProperty); set => SetValue(OtherBrushProperty, value); }
    /// <summary>Feste Punkte, an denen auch die Gruppen-Partner halten: violetter Hof um den Haltepunkt.</summary>
    public IReadOnlyList<(float X, float Y)>? SharedSpots { get => GetValue(SharedSpotsProperty); set => SetValue(SharedSpotsProperty, value); }
    /// <summary>Karte mit Kacheln und Umrechnung Welt → Pixel (null = ohne Karte).</summary>
    public PetMap? Map { get => GetValue(MapProperty); set => SetValue(MapProperty, value); }
    /// <summary>Eigene Position in Weltkoordinaten (null = unbekannt oder auf einer anderen Karte).</summary>
    public Point? Self { get => GetValue(SelfProperty); set => SetValue(SelfProperty, value); }

    public static readonly StyledProperty<string?> HeadLabelProperty =
        AvaloniaProperty.Register<RadarPathView, string?>(nameof(HeadLabel));
    /// <summary>Beschriftung an der letzten Position („zuletzt“).</summary>
    public string? HeadLabel { get => GetValue(HeadLabelProperty); set => SetValue(HeadLabelProperty, value); }

    private const double Pad = 18, ScaleRoom = 22;
    private static readonly double[] NiceMeters = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000];

    // Ausschnitt in Kartenkoordinaten (mit Karte: Karten-Pixel, ohne: Welt-Einheiten); manual = selbst gezoomt/verschoben
    private double zoom = 1, cx, cy;
    private bool manual;
    private Point? dragFrom;

    public RadarPathView()
    {
        ClipToBounds = true;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 320 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 240 : availableSize.Height);

    /// <summary>Welt → Kartenkoordinaten.</summary>
    private (double X, double Y) ToMap(double wx, double wy) => Map is { } map ? map.ToPixel(wx, wy) : (wx, wy);

    /// <summary>Kartenkoordinaten je Meter (für Mindestausschnitt und Maßstab).</summary>
    private double PerMeter => Map is { } map ? 100 * Math.Abs(map.Scale) : 100;

    private Point Screen(double mx, double my, double top) =>
        new((mx - cx) * zoom + Bounds.Width / 2, (my - cy) * zoom + top + (Bounds.Height - ScaleRoom - top) / 2);

    public override void Render(DrawingContext context)
    {
        var points = Points;
        double top = string.IsNullOrEmpty(Label) ? 0 : 26;   // Platz für die Beschriftung oben
        double w = Bounds.Width, h = Bounds.Height - ScaleRoom - top;
        if (points is null || points.Count < 2 || w <= 2 * Pad || h <= 2 * Pad) return;

        var others = (OtherPaths ?? []).Where(o => o.Count > 1).ToList();
        if (!manual) Fit(points, others, w, h);
        Point P(double wx, double wy)
        {
            var (mx, my) = ToMap(wx, wy);
            return Screen(mx, my, top);
        }

        // Kartenkacheln (wie im Pet-Finder)
        if (Map is { } map)
        {
            var tiles = PetMapView.Tiles(map);
            double cell = map.Tile * zoom;
            var bounds = new Rect(Bounds.Size);
            for (int col = 0; col < map.Grid; col++)
                for (int row = 0; row < map.Grid; row++)
                {
                    if (tiles[col, row] is not { } tile) continue;
                    var rect = new Rect(Screen(col * map.Tile, row * map.Tile, top), new Size(cell, cell));
                    if (rect.Intersects(bounds)) context.DrawImage(tile, new Rect(tile.Size), rect.Inflate(0.5));
                }
            // Karte deutlich abdunkeln, damit der Weg vorne bleibt und rote Erdwege nicht mit den Markierungen streiten
            context.FillRectangle(new SolidColorBrush(Color.FromRgb(16, 14, 23), 0.55), bounds);
        }

        // Wege der Partner zuerst, breit und blass: liegen sie auf derselben Bahn, wird die Linie violett umrandet
        var otherPen = new Pen(OtherBrush ?? Brushes.MediumPurple, 2.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (var other in others)
            using (context.PushOpacity(0.3))
                context.DrawGeometry(null, otherPen, Line(other, 0, other.Count - 1, P));

        // Weg in Abschnitten: alt = blass, jung = kräftig
        var pen = new Pen(PathBrush ?? Brushes.Gray, 2.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        const int chunks = 12;
        int per = Math.Max(2, points.Count / chunks + 1);
        for (int start = 0; start < points.Count - 1; start += per - 1)
        {
            int end = Math.Min(points.Count - 1, start + per - 1);
            double age = (start + end) / 2.0 / points.Count;
            using (context.PushOpacity(0.25 + 0.75 * age))
                context.DrawGeometry(null, pen, Line(points, start, end, P));
        }

        // Laufrichtung: kleine Pfeile auf der jüngsten Runde (etwa alle 70 px)
        var arrowFill = PathBrush ?? Brushes.Gray;
        double sinceArrow = 35;
        for (int i = Math.Max(1, points.Count - 120); i < points.Count; i++)
        {
            Point a = P(points[i - 1].X, points[i - 1].Y), b = P(points[i].X, points[i].Y);
            double seg = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            if (seg < 1 || seg > 200) continue;
            sinceArrow += seg;
            if (sinceArrow < 70) continue;
            sinceArrow = 0;
            double ux = (b.X - a.X) / seg, uy = (b.Y - a.Y) / seg;
            var m = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            var arrow = new StreamGeometry();
            using (var g = arrow.Open())
            {
                g.BeginFigure(new Point(m.X + ux * 5, m.Y + uy * 5), true);
                g.LineTo(new Point(m.X - ux * 4 - uy * 4, m.Y - uy * 4 + ux * 4));
                g.LineTo(new Point(m.X - ux * 4 + uy * 4, m.Y - uy * 4 - ux * 4));
                g.EndFigure(true);
            }
            context.DrawGeometry(arrowFill, null, arrow);
        }

        // Feste Punkte, an denen auch die Gruppen-Partner halten: violetter Hof mit rotem Kern (eine Markierung statt zwei Ringe)
        var shared = SharedSpots ?? [];
        float r2 = BotScore.SameSpot * BotScore.SameSpot;
        if (shared.Count > 0)
        {
            var halo = new Pen(OtherBrush ?? Brushes.MediumPurple, 3);
            foreach (var (sx, sy) in shared)
            {
                var c = P(sx, sy);
                context.DrawEllipse(null, halo, c, 9, 9);
                context.DrawEllipse(HitBrush ?? Brushes.Red, null, c, 3.5, 3.5);
            }
        }
        bool OnShared(RadarPoint s) => shared.Any(o => (o.X - s.X) * (o.X - s.X) + (o.Y - s.Y) * (o.Y - s.Y) < r2);

        // Halte, und Halte auf demselben Punkt wie früher
        var stops = points.Where(p => p.Kind == RadarMove.Stop).ToList();
        var stopFill = StopBrush ?? Brushes.Gray;
        var hitPen = new Pen(HitBrush ?? Brushes.Red, 1.8);
        for (int i = 0; i < stops.Count; i++)
        {
            bool hit = false;
            for (int j = 0; j < i && !hit; j++)
            {
                if (stops[i].Ms - stops[j].Ms < 60_000) break;
                float dx = stops[i].X - stops[j].X, dy = stops[i].Y - stops[j].Y;
                hit = dx * dx + dy * dy < BotScore.SameSpot * BotScore.SameSpot;
            }
            var c = P(stops[i].X, stops[i].Y);
            if (hit && OnShared(stops[i])) continue;   // schon als Gruppenpunkt markiert
            if (hit) context.DrawEllipse(null, hitPen, c, 5.5, 5.5);
            else context.DrawEllipse(stopFill, null, c, 2, 2);
        }

        // eigene Position (violett wie im Pet-Finder)
        if (Self is { } me)
        {
            var at = P(me.X, me.Y);
            context.DrawEllipse(null, new Pen(OtherBrush ?? Brushes.MediumPurple, 2), at, 9, 9);
            context.DrawEllipse(Brushes.White, null, at, 3.5, 3.5);
        }

        // letzte Position des Spielers als Raute mit „zuletzt“
        var head = P(points[^1].X, points[^1].Y);
        var diamond = new StreamGeometry();
        using (var g = diamond.Open())
        {
            g.BeginFigure(new Point(head.X, head.Y - 8), true);
            g.LineTo(new Point(head.X + 8, head.Y));
            g.LineTo(new Point(head.X, head.Y + 8));
            g.LineTo(new Point(head.X - 8, head.Y));
            g.EndFigure(true);
        }
        context.DrawGeometry(HeadBrush ?? Brushes.White, new Pen(Brushes.Black, 1.2), diamond);
        if (!string.IsNullOrEmpty(HeadLabel))
        {
            var last = new FormattedText(HeadLabel, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyle.Normal, FontWeight.SemiBold), 12, HeadBrush ?? Brushes.White);
            var at = new Point(head.X + 12, head.Y - last.Height / 2);
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 14, 23), 0.85), null,
                new Rect(at.X - 4, at.Y - 1, last.Width + 8, last.Height + 2), 3, 3);
            context.DrawText(last, at);
        }

        // Maßstab: etwa ein Fünftel der Breite, auf eine runde Meterzahl gerundet
        double target = (w - 2 * Pad) / 5 / zoom / PerMeter;
        double meters = NiceMeters.LastOrDefault(m => m <= target, NiceMeters[0]);
        double len = meters * PerMeter * zoom;
        var label = LabelBrush ?? Brushes.Gray;
        var scalePen = new Pen(label, 1);
        double y = Bounds.Height - 8;
        context.DrawLine(scalePen, new Point(Pad, y), new Point(Pad + len, y));
        context.DrawLine(scalePen, new Point(Pad, y - 4), new Point(Pad, y));
        context.DrawLine(scalePen, new Point(Pad + len, y - 4), new Point(Pad + len, y));
        var text = new FormattedText($"{meters.ToString("0", CultureInfo.InvariantCulture)} m", CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, new Typeface(FontFamily), 11, label);
        context.DrawText(text, new Point(Pad + len + 6, y - text.Height + 3));

        if (!string.IsNullOrEmpty(Label))
        {
            var tag = new FormattedText(Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyle.Normal, FontWeight.SemiBold), 15, HitBrush ?? label);
            context.DrawText(tag, new Point(Pad - 6, 4));
        }
    }

    /// <summary>Ausschnitt: alle Wege (und die eigene Position, wenn sie nah ist) mit Rand, mindestens 15 m.</summary>
    private void Fit(IReadOnlyList<RadarPoint> points, List<IReadOnlyList<RadarPoint>> others, double w, double h)
    {
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        void Add(double wx, double wy)
        {
            var (mx, my) = ToMap(wx, wy);
            minX = Math.Min(minX, mx); maxX = Math.Max(maxX, mx);
            minY = Math.Min(minY, my); maxY = Math.Max(maxY, my);
        }
        foreach (var p in points) Add(p.X, p.Y);
        foreach (var line in others)
            foreach (var p in line) Add(p.X, p.Y);
        double span = Math.Max(Math.Max(maxX - minX, maxY - minY), 1_500 / 100.0 * PerMeter);   // mindestens 15 m
        zoom = Math.Min((w - 2 * Pad) / Math.Max(maxX - minX, 1), (h - 2 * Pad) / Math.Max(maxY - minY, 1));
        zoom = Math.Min(zoom, Math.Min(w - 2 * Pad, h - 2 * Pad) / span);
        // mit Karte nicht weiter hinein als die Kacheln scharf sind (wie im Pet-Finder: höchstens 3-fach), damit man den Ort erkennt
        if (Map is { } map) zoom = Math.Min(zoom, 3.0 * 512 / map.Tile);
        cx = (minX + maxX) / 2;
        cy = (minY + maxY) / 2;
    }

    private static StreamGeometry Line(IReadOnlyList<RadarPoint> pts, int from, int to, Func<double, double, Point> at)
    {
        var geo = new StreamGeometry();
        using var g = geo.Open();
        g.BeginFigure(at(pts[from].X, pts[from].Y), false);
        for (int i = from + 1; i <= to; i++)
        {
            // Sprünge über 60 m (Teleport, Lücke) nicht verbinden
            float dx = pts[i].X - pts[i - 1].X, dy = pts[i].Y - pts[i - 1].Y;
            if (dx * dx + dy * dy > 6_000f * 6_000f)
            {
                g.EndFigure(false);
                g.BeginFigure(at(pts[i].X, pts[i].Y), false);
            }
            else g.LineTo(at(pts[i].X, pts[i].Y));
        }
        g.EndFigure(false);
        return geo;
    }

    // ── Zoomen und Verschieben (wie im Pet-Finder) ───────────────────────────

    protected override void OnPointerWheelChanged(Avalonia.Input.PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var at = e.GetPosition(this);
        double top = string.IsNullOrEmpty(Label) ? 0 : 26;
        double midY = top + (Bounds.Height - ScaleRoom - top) / 2;
        double beforeX = (at.X - Bounds.Width / 2) / zoom + cx, beforeY = (at.Y - midY) / zoom + cy;
        zoom = Math.Clamp(zoom * (e.Delta.Y > 0 ? 1.25 : 0.8), 1e-5, 1e3);
        cx = beforeX - (at.X - Bounds.Width / 2) / zoom;   // Punkt unter der Maus bleibt stehen
        cy = beforeY - (at.Y - midY) / zoom;
        manual = true;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            manual = false;
            InvalidateVisual();
            return;
        }
        dragFrom = e.GetPosition(this);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (dragFrom is not { } from || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var now = e.GetPosition(this);
        cx -= (now.X - from.X) / zoom;
        cy -= (now.Y - from.Y) / zoom;
        dragFrom = now;
        manual = true;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(Avalonia.Input.PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        dragFrom = null;
        if (e.Pointer.Captured == this) e.Pointer.Capture(null);
    }
}
