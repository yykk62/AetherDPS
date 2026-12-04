using System.Globalization;
using System.Windows.Input;
using AetherDPS.Engine;
using AetherDPS.Engine.Radar;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace AetherDPS.App.Views;

/// <summary>Ein Spieler in der Umgebungsansicht: wo er ist, wie er lief, wie auffällig.</summary>
/// <param name="Dimmed">Im Fokus-Modus nicht gewählt (fast durchsichtig).</param>
/// <param name="Partner">Gruppen-Partner des Gewählten: verblasst nur halb.</param>
public sealed record SurroundPlayer(string Name, IReadOnlyList<RadarPoint> Trail, float X, float Y, int Band, bool BotGroup, bool Selected, bool ShowName, bool Dimmed = false, bool Partner = false);

/// <summary>
/// Umgebung (Bot-Radar): du in der Mitte, die Karte darunter (wenn bekannt), Entfernungsringe bis zur Sichtweite,
/// ein langsamer Abtaststrahl, alle Spieler in Reichweite als Punkte – rot auffällig, Glut beobachten, grau unauffällig,
/// violetter Ring = Bot-Gruppe – mit ihren Wegen der letzten Minuten. Mausrad zoomt, Doppelklick setzt zurück, Klick auf
/// einen Punkt wählt den Spieler (<see cref="PickCommand"/>).
/// </summary>
public sealed class RadarSurroundView : Control
{
    public static readonly StyledProperty<IReadOnlyList<SurroundPlayer>?> PlayersProperty =
        AvaloniaProperty.Register<RadarSurroundView, IReadOnlyList<SurroundPlayer>?>(nameof(Players));
    public static readonly StyledProperty<PetMap?> MapProperty =
        AvaloniaProperty.Register<RadarSurroundView, PetMap?>(nameof(Map));
    public static readonly StyledProperty<Point?> CenterProperty =
        AvaloniaProperty.Register<RadarSurroundView, Point?>(nameof(Center));
    public static readonly StyledProperty<bool> CenterIsSelfProperty =
        AvaloniaProperty.Register<RadarSurroundView, bool>(nameof(CenterIsSelf));
    public static readonly StyledProperty<double> SightMetersProperty =
        AvaloniaProperty.Register<RadarSurroundView, double>(nameof(SightMeters), 100);
    public static readonly StyledProperty<string?> SelfLabelProperty =
        AvaloniaProperty.Register<RadarSurroundView, string?>(nameof(SelfLabel));
    public static readonly StyledProperty<string?> CountTextProperty =
        AvaloniaProperty.Register<RadarSurroundView, string?>(nameof(CountText));
    /// <summary>„3 in Sicht, 1 auffällig“ – oben links.</summary>
    public string? CountText { get => GetValue(CountTextProperty); set => SetValue(CountTextProperty, value); }
    public static readonly StyledProperty<ICommand?> PickCommandProperty =
        AvaloniaProperty.Register<RadarSurroundView, ICommand?>(nameof(PickCommand));
    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<RadarSurroundView>();

    static RadarSurroundView()
    {
        AffectsRender<RadarSurroundView>(PlayersProperty, MapProperty, CenterProperty, CenterIsSelfProperty, SightMetersProperty, SelfLabelProperty, CountTextProperty);
    }

    public IReadOnlyList<SurroundPlayer>? Players { get => GetValue(PlayersProperty); set => SetValue(PlayersProperty, value); }
    public PetMap? Map { get => GetValue(MapProperty); set => SetValue(MapProperty, value); }
    /// <summary>Mitte in Weltkoordinaten: deine Position, oder geschätzt (Mitte der Spieler), solange sie fehlt.</summary>
    public Point? Center { get => GetValue(CenterProperty); set => SetValue(CenterProperty, value); }
    public bool CenterIsSelf { get => GetValue(CenterIsSelfProperty); set => SetValue(CenterIsSelfProperty, value); }
    /// <summary>Sichtweite in Metern (äußerer Ring).</summary>
    public double SightMeters { get => GetValue(SightMetersProperty); set => SetValue(SightMetersProperty, value); }
    public string? SelfLabel { get => GetValue(SelfLabelProperty); set => SetValue(SelfLabelProperty, value); }
    public ICommand? PickCommand { get => GetValue(PickCommandProperty); set => SetValue(PickCommandProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }

    private double viewMeters;   // sichtbarer Radius (halbe kürzere Seite); 0 = an die Sichtweite angepasst
    private double sweep;        // Winkel des Abtaststrahls
    private readonly DispatcherTimer spin;
    private readonly List<(Point At, string Name)> hits = [];

    public RadarSurroundView()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        // langsamer Abtaststrahl, eine Umdrehung in 6 s – nur solange sichtbar
        spin = new DispatcherTimer(TimeSpan.FromMilliseconds(66), DispatcherPriority.Render, (_, _) =>
        {
            if (!IsEffectivelyVisible) return;
            sweep = (sweep + 4) % 360;
            InvalidateVisual();
        });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        spin.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        spin.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private static IBrush Token(string key) => Services.TokenBrush.Get(key);

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Token("Surface.WellDeep"), bounds);
        if (Center is not { } center || bounds.Width < 40 || bounds.Height < 40) return;

        double sight = Math.Max(30, SightMeters);
        double meters = viewMeters > 0 ? viewMeters : sight * 1.12;
        double half = Math.Min(bounds.Width, bounds.Height) / 2 - 8;
        // gerechnet in Kartenkoordinaten (mit Karte: Karten-Pixel wie im Pet-Finder, ohne: Welt-Einheiten, 1 m = 100)
        var map = Map;
        (double X, double Y) M(double wx, double wy) => map is null ? (wx, wy) : map.ToPixel(wx, wy);
        double unitsPerMeter = map is null ? 100 : 100 * Math.Abs(map.Scale);
        double px = half / (meters * unitsPerMeter);         // Bildschirm-Pixel je Karteneinheit
        var mid = new Point(bounds.Width / 2, bounds.Height / 2);
        var (cmx, cmy) = M(center.X, center.Y);
        Point S(double wx, double wy)
        {
            var (mx, my) = M(wx, wy);
            return new(mid.X + (mx - cmx) * px, mid.Y + (my - cmy) * px);
        }

        // Karte unter allem, abgedunkelt
        if (map is not null)
        {
            var tiles = PetMapView.Tiles(map);
            double cell = map.Tile * px;
            for (int col = 0; col < map.Grid; col++)
                for (int row = 0; row < map.Grid; row++)
                {
                    if (tiles[col, row] is not { } tile) continue;
                    var rect = new Rect(mid.X + (col * map.Tile - cmx) * px, mid.Y + (row * map.Tile - cmy) * px, cell, cell);
                    if (rect.Intersects(bounds)) context.DrawImage(tile, new Rect(tile.Size), rect.Inflate(0.5));
                }
            context.FillRectangle(new SolidColorBrush(Color.FromRgb(16, 14, 23), 0.68), bounds);
        }
        double PxPerMeter(double m) => m * unitsPerMeter * px;
        {
            // außerhalb der Sichtweite noch dunkler: dort sieht das Spiel niemanden
            double outer = PxPerMeter(Math.Max(30, SightMeters));
            double far = Math.Sqrt(bounds.Width * bounds.Width + bounds.Height * bounds.Height);
            var dim = new Pen(new SolidColorBrush(Color.FromRgb(16, 14, 23), 0.55), far);
            context.DrawEllipse(null, dim, mid, outer + far / 2, outer + far / 2);
        }

        // Entfernungsringe: runde Schritte bis zur Sichtweite, die Sichtweite selbst gestrichelt
        var font = new Typeface(FontFamily);
        var muted = Token("Text.Muted");
        var ringPen = new Pen(Token("Line.Tick"), 1) { DashStyle = null };
        double step = sight > 160 ? 50 : 25;
        for (double r = step; r < sight - step * 0.4; r += step)
        {
            double rr = PxPerMeter(r);
            using (context.PushOpacity(0.35)) context.DrawEllipse(null, ringPen, mid, rr, rr);
            Label(context, $"{r:0} m", new Point(mid.X + 4, mid.Y - rr - 15), muted, font, 11);
        }
        double sr = PxPerMeter(sight);
        var sightPen = new Pen(Token("Accent.Phase"), 1.4, new DashStyle([4, 4], 0));
        using (context.PushOpacity(0.8)) context.DrawEllipse(null, sightPen, mid, sr, sr);
        Label(context, $"{sight:0} m", new Point(mid.X + 4, mid.Y - sr - 15), Token("Accent.Phase"), font, 11);

        // Abtaststrahl: Keil, der nach hinten ausläuft
        var phase = (Token("Accent.Phase") as ISolidColorBrush)?.Color ?? Colors.MediumPurple;
        for (int k = 0; k < 10; k++)
        {
            double a0 = (sweep - k * 4) * Math.PI / 180, a1 = (sweep - (k + 1) * 4) * Math.PI / 180;
            var wedge = new StreamGeometry();
            using (var g = wedge.Open())
            {
                g.BeginFigure(mid, true);
                g.LineTo(new Point(mid.X + Math.Cos(a0) * sr, mid.Y + Math.Sin(a0) * sr));
                g.LineTo(new Point(mid.X + Math.Cos(a1) * sr, mid.Y + Math.Sin(a1) * sr));
                g.EndFigure(true);
            }
            context.DrawGeometry(new SolidColorBrush(phase, 0.24 * (1 - k / 10.0)), null, wedge);
        }

        // Wege und Punkte
        hits.Clear();
        var players = Players ?? [];
        foreach (var p in players.Where(p => p.Trail.Count > 1))
        {
            var brush = DotBrush(p.Band);
            var trail = p.Trail;
            int per = Math.Max(2, trail.Count / 8 + 1);
            for (int start = 0; start < trail.Count - 1; start += per - 1)
            {
                int end = Math.Min(trail.Count - 1, start + per - 1);
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(S(trail[start].X, trail[start].Y), false);
                    for (int i = start + 1; i <= end; i++)
                    {
                        float dx = trail[i].X - trail[i - 1].X, dy = trail[i].Y - trail[i - 1].Y;
                        if (dx * dx + dy * dy > 6_000f * 6_000f)
                        {
                            g.EndFigure(false);
                            g.BeginFigure(S(trail[i].X, trail[i].Y), false);
                        }
                        else g.LineTo(S(trail[i].X, trail[i].Y));
                    }
                    g.EndFigure(false);
                }
                double age = (start + end) / 2.0 / trail.Count;
                using (context.PushOpacity((p.Band > 0 ? 0.25 : 0.15) + (p.Band > 0 ? 0.6 : 0.35) * age))
                    context.DrawGeometry(null, new Pen(brush, p.Band > 0 ? 2 : 1.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geo);
            }
        }
        // Punkte: wer auf wenigen Pixeln zusammensteht, wird ein Punkt mit Zahl (sonst verschmelzen Ringe und Namen)
        var placed = players.Select(p => (P: p, At: S(p.X, p.Y))).Where(x => bounds.Inflate(10).Contains(x.At))
            .OrderByDescending(x => x.P.Band).ThenByDescending(x => x.P.Selected).ToList();
        var clusters = new List<List<(SurroundPlayer P, Point At)>>();
        bool focusMode = players.Any(p => p.Dimmed);
        foreach (var x in placed)
        {
            // im Fokus steht der Gewählte allein, Verblasste werden nur unter sich zusammengefasst
            var near = clusters.FirstOrDefault(c => Math.Abs(c[0].At.X - x.At.X) < 12 && Math.Abs(c[0].At.Y - x.At.Y) < 12
                && c[0].P.Dimmed == x.P.Dimmed && c[0].P.Partner == x.P.Partner && !(focusMode && (x.P.Selected || c[0].P.Selected)));
            if (near is null) clusters.Add([x]);
            else near.Add(x);
        }
        var labels = new List<Rect>();
        foreach (var c in clusters.OrderBy(c => c[0].P.Dimmed ? (c[0].P.Partner ? 1 : 0) : 2).ThenBy(c => c[0].P.Band))
        {
            // Fokus-Modus: alle außer dem Gewählten fast durchsichtig
            using var fade = context.PushOpacity(c[0].P.Dimmed ? (c[0].P.Partner ? 0.5 : 0.15) : 1);
            var lead = c[0].P;   // der auffälligste bestimmt Farbe und Name
            var at = c[0].At;
            int band = lead.Band;
            double r = band >= 2 ? 6.5 : band == 1 ? 5.5 : 4.5;
            if (c.Count > 1) r += 2;
            if (c.Any(x => x.P.BotGroup)) context.DrawEllipse(null, new Pen(Token("Accent.Phase"), 2.5), at, r + 4, r + 4);
            if (c.Any(x => x.P.Selected)) context.DrawEllipse(null, new Pen(Token("Text.Primary"), 2), at, r + 7, r + 7);
            context.DrawEllipse(DotBrush(band), new Pen(Token("Surface.WellDeep"), 1.5), at, r, r);
            if (c.Count > 1)
            {
                var n = new FormattedText(c.Count.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(FontFamily, FontStyle.Normal, FontWeight.Bold), 10, Token("Text.OnAction"));
                context.DrawText(n, new Point(at.X - n.Width / 2, at.Y - n.Height / 2));
            }
            foreach (var x in c) hits.Add((at, x.P.Name));
            if (!c.Any(x => x.P.ShowName || x.P.Selected)) continue;

            var name = c.Count > 1 ? $"{lead.Name} +{c.Count - 1}" : lead.Name;
            var text = new FormattedText(name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, font, 12,
                band >= 2 ? Token("Signal.Bad") : band == 1 ? Token("Signal.Warn") : Token("Text.Secondary"));
            // Namen weichen einander aus
            var pos = new Point(at.X + r + 8, at.Y - text.Height / 2);
            foreach (int shift in new[] { 0, 1, -1, 2, -2, 3, -3 })
            {
                var tryAt = new Point(pos.X, pos.Y + shift * (text.Height + 3));
                if (labels.Any(l => l.Intersects(new Rect(tryAt.X - 3, tryAt.Y - 1, text.Width + 6, text.Height + 2)))) continue;
                pos = tryAt;
                break;
            }
            var label = new Rect(pos.X - 3, pos.Y - 1, text.Width + 6, text.Height + 2);
            labels.Add(label);
            if (Math.Abs(pos.Y + text.Height / 2 - at.Y) > 2)
                context.DrawLine(new Pen(Token("Line.Tick"), 1), new Point(at.X + r, at.Y), new Point(pos.X - 3, pos.Y + text.Height / 2));
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 14, 23), 0.8), null, label, 3, 3);
            context.DrawText(text, pos);
        }

        // Zahl oben links: wie viele jetzt in Sicht, wie viele davon auffällig
        if (!string.IsNullOrEmpty(CountText))
        {
            var count = new FormattedText(CountText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyle.Normal, FontWeight.SemiBold), 18, Token("Text.Primary"));
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 14, 23), 0.8), null, new Rect(10, 10, count.Width + 20, count.Height + 12), 6, 6);
            context.DrawText(count, new Point(20, 16));
        }

        // du in der Mitte (geschätzte Mitte: nur ein Kreuz)
        if (CenterIsSelf)
        {
            context.DrawEllipse(null, new Pen(Token("Accent.Phase"), 3), mid, 10, 10);
            context.DrawEllipse(Brushes.White, null, mid, 4.5, 4.5);
            if (!string.IsNullOrEmpty(SelfLabel)) Label(context, SelfLabel, new Point(mid.X + 14, mid.Y - 8), Token("Text.Primary"), font, 12);
        }
        else
        {
            var cross = new Pen(muted, 1);
            context.DrawLine(cross, new Point(mid.X - 6, mid.Y), new Point(mid.X + 6, mid.Y));
            context.DrawLine(cross, new Point(mid.X, mid.Y - 6), new Point(mid.X, mid.Y + 6));
        }
    }

    private static IBrush DotBrush(int band) => band >= 2 ? Token("Signal.Bad") : band == 1 ? Token("Signal.Warn") : Token("Text.Secondary");

    private static void Label(DrawingContext context, string text, Point at, IBrush brush, Typeface font, double size) =>
        context.DrawText(new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, font, size, brush), at);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double current = viewMeters > 0 ? viewMeters : Math.Max(30, SightMeters) * 1.12;
        viewMeters = Math.Clamp(current * (e.Delta.Y > 0 ? 0.8 : 1.25), 10, 1_000);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            viewMeters = 0;
            InvalidateVisual();
            return;
        }
        var at = e.GetPosition(this);
        var hit = hits.Select(h => (h.Name, D: Math.Sqrt(Math.Pow(h.At.X - at.X, 2) + Math.Pow(h.At.Y - at.Y, 2))))
            .Where(h => h.D < 14).OrderBy(h => h.D).FirstOrDefault();
        if (hit.Name is { } name && PickCommand?.CanExecute(name) == true) PickCommand.Execute(name);
        else if (hit.Name is null && PickCommand?.CanExecute(null) == true) PickCommand.Execute(null);   // ins Leere: Fokus aus
    }
}
