using System.Globalization;
using AetherDPS.App.ViewModels;
using AetherDPS.Engine;
using AetherDPS.Engine.Replay;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;

namespace AetherDPS.App.Views;

/// <summary>
/// Boss-Replay von oben zu einem Zeitpunkt: Spieler als Punkte in Klassenfarbe mit kurzer Spur (du mit goldenem Ring),
/// der Boss mit Lebensring, Flächenschaden als Ring mit Namen der Fähigkeit, Treffer als rotes Aufblitzen, Tote als ×,
/// oben die Stagger-Leiste, solange eine Phase läuft. Mausrad zoomt, Doppelklick passt wieder ein.
/// </summary>
public sealed class ReplayCanvas : Control
{
    public static readonly StyledProperty<FightReplay?> ReplayProperty = AvaloniaProperty.Register<ReplayCanvas, FightReplay?>(nameof(Replay));
    public static readonly StyledProperty<AttemptAnalysis?> AnalysisProperty = AvaloniaProperty.Register<ReplayCanvas, AttemptAnalysis?>(nameof(Analysis));
    public static readonly StyledProperty<double> TimeMsProperty = AvaloniaProperty.Register<ReplayCanvas, double>(nameof(TimeMs));
    public static readonly StyledProperty<string?> YouLabelProperty = AvaloniaProperty.Register<ReplayCanvas, string?>(nameof(YouLabel));
    public static readonly StyledProperty<string?> StaggerLabelProperty = AvaloniaProperty.Register<ReplayCanvas, string?>(nameof(StaggerLabel));
    public static readonly StyledProperty<FontFamily> FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner<ReplayCanvas>();

    static ReplayCanvas()
    {
        AffectsRender<ReplayCanvas>(ReplayProperty, AnalysisProperty, TimeMsProperty);
        AnalysisProperty.Changed.AddClassHandler<ReplayCanvas>((c, _) => { c.fitted = false; c.zoomFactor = 1; });
    }

    public FightReplay? Replay { get => GetValue(ReplayProperty); set => SetValue(ReplayProperty, value); }
    public AttemptAnalysis? Analysis { get => GetValue(AnalysisProperty); set => SetValue(AnalysisProperty, value); }
    public double TimeMs { get => GetValue(TimeMsProperty); set => SetValue(TimeMsProperty, value); }
    public string? YouLabel { get => GetValue(YouLabelProperty); set => SetValue(YouLabelProperty, value); }
    /// <summary>„Stagger: {0} % übrig“.</summary>
    public string? StaggerLabel { get => GetValue(StaggerLabelProperty); set => SetValue(StaggerLabelProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }

    private bool fitted;
    private double cx, cy, baseScale, zoomFactor = 1;
    private StreamGeometry? floor;
    private FightReplay? floorOf;

    /// <summary>Begehbare Fläche in 1-m-Zellen aus allen Spielerwegen (auch Trash und Rückläufe), um 1 m verbreitert.</summary>
    private StreamGeometry Floor(FightReplay r)
    {
        const int cell = 100;
        var cells = new HashSet<(int, int)>();
        void Mark(double x, double y)
        {
            int gx = (int)Math.Floor(x / cell), gy = (int)Math.Floor(y / cell);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++) cells.Add((gx + dx, gy + dy));
        }
        var players = r.Actors.Where(a => a.IsPlayer).Select(a => a.Id).ToHashSet();
        foreach (var track in r.Positions.Where(p => players.Contains(p.Actor)).GroupBy(p => p.Actor))
        {
            ReplayPos? prev = null;
            foreach (var p in track.OrderBy(p => p.Ms))
            {
                // Lücken zwischen zwei Meldungen auffüllen, außer bei Sprüngen (Teleport, Wiederbeleben am Eingang)
                if (prev is { } q && p.Ms - q.Ms < 3_000)
                {
                    double d = Math.Sqrt((p.X - q.X) * (double)(p.X - q.X) + (p.Y - q.Y) * (double)(p.Y - q.Y));
                    if (d < 2_500)
                        for (double s = cell / 2.0; s < d; s += cell / 2.0)
                            Mark(q.X + (p.X - q.X) * s / d, q.Y + (p.Y - q.Y) * s / d);
                }
                Mark(p.X, p.Y);
                prev = p;
            }
        }
        var geo = new StreamGeometry();
        using (var g = geo.Open())
            foreach (var (gx, gy) in cells)
            {
                g.BeginFigure(new Point(gx * cell, gy * cell), true);
                g.LineTo(new Point((gx + 1) * cell, gy * cell));
                g.LineTo(new Point((gx + 1) * cell, (gy + 1) * cell));
                g.LineTo(new Point(gx * cell, (gy + 1) * cell));
                g.EndFigure(true);
            }
        floorOf = r;
        return geo;
    }

    public ReplayCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    private static IBrush Token(string key) => Services.TokenBrush.Get(key);

    /// <summary>Oben reservierter Platz für Lebens- und Stagger-Leiste.</summary>
    private const double Hud = 70;

    private void Fit(FightReplay r, AttemptAnalysis an)
    {
        var a = an.Attempt;
        // Mitte: wo der Boss meistens stand; Größe: so, dass die Gruppe meistens im Bild ist
        // (Läufe vom Eingang nach dem Wiederbeleben zählen nicht: 85. Perzentil der Abstände)
        var boss = Enumerable.Range(0, Math.Max(1, (a.EndMs - a.StartMs) / 1_000)).Select(i => ReplayAnalysis.BossAt(r, a, a.StartMs + i * 1_000))
            .Where(p => p is not null).Select(p => p!.Value).ToList();
        var ids = an.Players.Select(p => p.Player).ToHashSet();
        var pts = r.Positions.Where(p => ids.Contains(p.Actor) && p.Ms >= a.StartMs && p.Ms <= a.EndMs).ToList();
        if (boss.Count == 0 && pts.Count == 0) { baseScale = 0; return; }
        cx = boss.Count > 0 ? boss.Select(p => (double)p.X).OrderBy(v => v).ElementAt(boss.Count / 2) : pts.Average(p => p.X);
        cy = boss.Count > 0 ? boss.Select(p => (double)p.Y).OrderBy(v => v).ElementAt(boss.Count / 2) : pts.Average(p => p.Y);
        var dist = pts.Select(p => Math.Max(Math.Abs(p.X - cx), Math.Abs(p.Y - cy))).OrderBy(d => d).ToList();
        double reach = dist.Count > 0 ? dist[Math.Min(dist.Count - 1, dist.Count * 85 / 100)] : 0;
        double span = Math.Max(1_500, reach * 2 * 1.3);   // mindestens 15 m, mit Rand
        baseScale = Math.Min(Bounds.Width, Bounds.Height - Hud - 10) / span;
        fitted = true;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Token("Surface.WellDeep"), bounds);
        placed.Clear();
        if (Replay is not { } r || Analysis is not { } an || bounds.Width < 50) return;
        if (!fitted) Fit(r, an);
        if (baseScale <= 0) return;
        double scale = baseScale * zoomFactor;
        int t = (int)TimeMs;
        var a = an.Attempt;
        var font = new Typeface(FontFamily);
        var bold = new Typeface(FontFamily, FontStyle.Normal, FontWeight.SemiBold);
        var mid = new Point(bounds.Width / 2, (bounds.Height + Hud) / 2);
        Point S(double x, double y) => new(mid.X + (x - cx) * scale, mid.Y + (y - cy) * scale);
        Color ColorOf(int skill, AbilityKind kind) =>
            ReplayPalette.Color(an.Abilities.FirstOrDefault(ab => ab.Skill == skill) ?? new BossAbility(skill, "", kind, 1));
        string Who(int id) => r.Actor(id) is { } who ? (who.IsUser ? YouLabel ?? who.Name : who.Name) : "?";

        // Grundriss: überall, wo im ganzen Mitschnitt jemand gelaufen ist, ist Boden – so zeichnet sich der Raum ab
        if (floor is null || floorOf != r) floor = Floor(r);
        using (context.PushTransform(new Matrix(scale, 0, 0, scale, mid.X - cx * scale, mid.Y - cy * scale)))
            using (context.PushOpacity(0.55))
                context.DrawGeometry(Token("Surface.Frame"), null, floor);

        // Raster alle 5 m, Maßstab
        var grid = new Pen(Token("Line.Well"), 1);
        double step = 500 * scale;
        if (step > 12)
        {
            double ox = (mid.X - cx * scale) % step, oy = (mid.Y - cy * scale) % step;
            using (context.PushOpacity(0.5))
            {
                for (double x = ox; x < bounds.Width; x += step) context.DrawLine(grid, new Point(x, 0), new Point(x, bounds.Height));
                for (double y = oy; y < bounds.Height; y += step) context.DrawLine(grid, new Point(0, y), new Point(bounds.Width, y));
            }
        }
        Text(context, "5 m", new Point(12, bounds.Height - 22), Token("Text.Muted"), font, 11);
        context.DrawLine(new Pen(Token("Text.Muted"), 1), new Point(40, bounds.Height - 14), new Point(40 + step, bounds.Height - 14));

        // Flächen: vergangene bleiben als gestrichelter Kreis an ihrer Stelle, frische leuchten mit Namen und Getroffenen
        var dashed = new DashStyle([4, 4], 0);
        foreach (var e in an.Aoes)
        {
            if (float.IsNaN(e.X) || e.Radius <= 0) continue;
            var c = S(e.X, e.Y);
            double rad = Math.Max(10, e.Radius * scale);
            var color = ColorOf(e.Skill, e.Kind);
            int age = t - e.Ms;
            int glow = e.IsWipe ? 4_000 : 2_500;
            if (e.IsWipe && t >= e.CastMs && t < e.Ms)
            {
                // Wipe-Mechanik lädt: Kreis wächst bis zum Einschlag, Countdown darüber
                double f = (t - e.CastMs) / (double)Math.Max(1, e.Ms - e.CastMs);
                context.DrawEllipse(new SolidColorBrush(color, 0.10 + 0.18 * f), new Pen(new SolidColorBrush(color), 2.5, dashed), c, rad, rad);
                context.DrawEllipse(new SolidColorBrush(color, 0.22), null, c, rad * f, rad * f);
                var left = Math.Max(0, (e.Ms - t) / 1000.0).ToString("0.0", Loc.Culture);
                Text(context, $"{e.Label} · {Loc.T("replay.incoming", left)}", new Point(c.X - 70, Math.Max(Hud - 8, c.Y - rad - 22)), new SolidColorBrush(color), bold, 14);
            }
            else if (age >= 0 && age <= glow)
            {
                double f = age / (double)glow;
                using (context.PushOpacity(1 - 0.6 * f))
                {
                    context.DrawEllipse(new SolidColorBrush(color, e.IsWipe ? 0.30 : 0.22), new Pen(new SolidColorBrush(color), e.IsWipe ? 3.5 : 2.5), c, rad, rad);
                    string who = e.Targets.Count >= an.Players.Count && an.Players.Count > 2 ? Loc.T("replay.everyone", e.Targets.Count) : string.Join(", ", e.Targets.Select(Who));
                    string line = e.IsWipe ? Loc.T("replay.event_wipe", e.Label, who, e.Dead.Count) : Loc.T("replay.event_aoe", e.Label, who);
                    Text(context, line, new Point(Math.Max(8, c.X - rad), Math.Max(Hud - 8, c.Y - rad - 20)), new SolidColorBrush(color), bold, e.IsWipe ? 14 : 12);
                }
            }
            else if (age > glow)
                using (context.PushOpacity(0.35))
                    context.DrawEllipse(new SolidColorBrush(color, 0.06), new Pen(new SolidColorBrush(color), 1.5, dashed), c, rad, rad);
        }

        // Boss: von Anfang an da (bis er sich zum ersten Mal bewegt, an der Stelle, an der er später losläuft)
        long max = ReplayRecorder.MaxHp(r, a.Boss);
        double hp = a.Kill && t >= a.EndMs ? 0 : max > 0 && r.HpAt(a.Boss, t) is long h ? Math.Clamp(h / (double)max, 0, 1) : 1;
        if (ReplayAnalysis.BossAt(r, a, t) is { } bp)
        {
            var b = S(bp.X, bp.Y);
            context.DrawEllipse(new SolidColorBrush(Color.FromRgb(61, 32, 39), 0.9), new Pen(Token("Signal.Bad"), 2, bp.Guessed ? dashed : null), b, 16, 16);
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                double a0 = -Math.PI / 2, a1 = a0 + hp * Math.PI * 2;
                g.BeginFigure(new Point(b.X + 22 * Math.Cos(a0), b.Y + 22 * Math.Sin(a0)), false);
                g.ArcTo(new Point(b.X + 22 * Math.Cos(a1 - 0.0001), b.Y + 22 * Math.Sin(a1 - 0.0001)), new Size(22, 22), 0, hp > 0.5, SweepDirection.Clockwise);
                g.EndFigure(false);
            }
            if (hp > 0) context.DrawGeometry(null, new Pen(Token("Signal.Bad"), 4, lineCap: PenLineCap.Round), arc);
            // gerade gewirkte Fähigkeit (nur Flächen und Wipe-Mechanik, keine normalen Angriffe)
            var cast = r.Casts.LastOrDefault(c => c.Ms <= t && t - c.Ms < 1_500
                && an.Abilities.Any(ab => ab.Skill == c.Skill && ab.Kind is AbilityKind.Area or AbilityKind.Wipe));
            if (cast != default && an.Abilities.FirstOrDefault(ab => ab.Skill == cast.Skill) is { } used)
                Text(context, Loc.T("replay.boss_casts", used.Name), new Point(b.X + 26, b.Y - 9), ReplayPalette.Brush(used), bold, 12, avoid: true);
        }

        // Spieler: Spur der letzten 6 s, Punkt, Treffer-Blitz, Tod
        foreach (var p in an.Players)
        {
            var actor = r.Actor(p.Player);
            var brush = ClassVisuals.Brush(actor?.ClassId ?? 0);
            var trail = r.TrackBetween(p.Player, t - 6_000, t).ToList();
            if (trail.Count > 1)
            {
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(S(trail[0].X, trail[0].Y), false);
                    foreach (var q in trail.Skip(1)) g.LineTo(S(q.X, q.Y));
                    g.EndFigure(false);
                }
                using (context.PushOpacity(0.45)) context.DrawGeometry(null, new Pen(brush, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geo);
            }
            if (ReplayAnalysis.PlayerAt(r, a, p.Player, t) is not { } pos) continue;
            var at = S(pos.X, pos.Y);
            var lastDeath = an.Deaths.Where(d => d.Player == p.Player && d.Ms <= t).Select(d => d.Ms).DefaultIfEmpty(-1).Max();
            bool dead = lastDeath >= 0 && !r.TrackBetween(p.Player, lastDeath + 3_000, t).Any();
            if (dead)
            {
                var x = new Pen(Token("Signal.Bad"), 3, lineCap: PenLineCap.Round);
                context.DrawLine(x, new Point(at.X - 7, at.Y - 7), new Point(at.X + 7, at.Y + 7));
                context.DrawLine(x, new Point(at.X - 7, at.Y + 7), new Point(at.X + 7, at.Y - 7));
            }
            else
            {
                // getroffen in den letzten 400 ms: roter Blitz
                if (r.Hits.Any(h => h.Target == p.Player && h.Ms <= t && t - h.Ms < 400 && h.Damage > 0 && r.Actor(h.Actor)?.IsPlayer != true))
                    context.DrawEllipse(new SolidColorBrush(Color.FromRgb(226, 85, 79), 0.45), null, at, 13, 13);
                if (actor?.IsUser == true) context.DrawEllipse(null, new Pen(Token("Accent.Self"), 2.5), at, 10, 10);
                context.DrawEllipse(brush, new Pen(Token("Surface.WellDeep"), 1.5), at, 6.5, 6.5);
            }
            var name = actor?.IsUser == true ? YouLabel ?? actor.Name : actor?.Name ?? "?";
            Text(context, name, new Point(at.X + 11, at.Y - 8), dead ? Token("Text.Muted") : actor?.IsUser == true ? Token("Accent.Self") : Token("Text.Secondary"), font, 12, avoid: true);
        }

        // Oben: Lebensleiste des Bosses (immer), darunter die Stagger-Leiste, solange eine Phase läuft
        double w = Math.Min(460, bounds.Width - 40), left0 = (bounds.Width - w) / 2;
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 14, 23), 0.75), null, new Rect(left0 - 10, 4, w + 20, 34), 6, 6);
        var nameText = new FormattedText(ReplayAnalysis.BossName(r, a), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold, 12, Token("Signal.Bad"));
        context.DrawText(nameText, new Point(left0, 7));
        var pct = new FormattedText($"{hp * 100:0} %", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold, 12, Token("Signal.Bad"));
        context.DrawText(pct, new Point(left0 + w - pct.Width, 7));
        context.DrawRectangle(Token("Surface.Track"), null, new Rect(left0, 25, w, 8), 4, 4);
        if (hp > 0) context.DrawRectangle(Token("Signal.Bad"), null, new Rect(left0, 25, w * hp, 8), 4, 4);
        if (an.Staggers.FirstOrDefault(s => t >= s.StartMs && t <= s.EndMs) is { } st)
        {
            var sample = r.Stagger.LastOrDefault(s => s.Boss == a.Boss && s.Ms <= t && s.Max > 0);
            double rest = sample.Max > 0 ? Math.Clamp(sample.Current / (double)sample.Max, 0, 1) : 1;
            context.DrawRectangle(Token("Surface.Track"), null, new Rect(left0, 42, w, 8), 4, 4);
            context.DrawRectangle(Token("Accent.Phase"), null, new Rect(left0, 42, w * rest, 8), 4, 4);
            int secondsLeft = Math.Max(0, (st.EndMs - t) / 1000);
            var label = string.Format(Loc.Culture, StaggerLabel ?? "{0} %", Math.Round(rest * 100), secondsLeft);
            Text(context, label, new Point(left0, 53), Token("Accent.Phase"), bold, 12);
        }
    }

    private readonly List<Rect> placed = [];

    /// <summary>Beschriftung mit dunklem Grund; <paramref name="avoid"/>: weicht schon gesetzten Namen nach unten/oben aus.</summary>
    private void Text(DrawingContext context, string text, Point at, IBrush brush, Typeface font, double size, bool avoid = false)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, font, size, brush);
        if (avoid)
            foreach (int shift in new[] { 0, 1, -1, 2, -2, 3, -3 })
            {
                var tryAt = new Point(at.X, at.Y + shift * (ft.Height + 3));
                if (placed.Any(r => r.Intersects(new Rect(tryAt.X - 3, tryAt.Y - 1, ft.Width + 6, ft.Height + 2)))) continue;
                at = tryAt;
                break;
            }
        var box = new Rect(at.X - 3, at.Y - 1, ft.Width + 6, ft.Height + 2);
        placed.Add(box);
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 14, 23), 0.7), null, box, 3, 3);
        context.DrawText(ft, at);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        zoomFactor = Math.Clamp(zoomFactor * (e.Delta.Y > 0 ? 1.2 : 1 / 1.2), 0.3, 8);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();   // für die Tasten der Replay-Ansicht
        if (e.ClickCount == 2)
        {
            zoomFactor = 1;
            fitted = false;
            InvalidateVisual();
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        fitted = false;
    }
}

/// <summary>Farben der Boss-Fähigkeiten (Datenfarben wie Klassenfarben): Wipe rot, Flächen warm und je Nummer anders, Einzelne grau.</summary>
public static class ReplayPalette
{
    private static readonly Avalonia.Media.Color[] Areas =
        [Avalonia.Media.Color.FromRgb(240, 154, 78), Avalonia.Media.Color.FromRgb(236, 200, 92), Avalonia.Media.Color.FromRgb(232, 112, 150), Avalonia.Media.Color.FromRgb(120, 190, 230), Avalonia.Media.Color.FromRgb(150, 214, 120)];

    public static Avalonia.Media.Color Color(BossAbility ab) => ab.Kind switch
    {
        AbilityKind.Wipe => Avalonia.Media.Color.FromRgb(232, 72, 72),
        AbilityKind.Area => Areas[(Math.Max(1, ab.Number) - 1) % Areas.Length],
        AbilityKind.Single => Avalonia.Media.Color.FromRgb(176, 170, 192),
        _ => Avalonia.Media.Color.FromRgb(120, 118, 135),
    };

    public static IBrush Brush(BossAbility ab) => new SolidColorBrush(Color(ab));
}
