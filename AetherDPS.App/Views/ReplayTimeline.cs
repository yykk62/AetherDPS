using System.Globalization;
using System.Windows.Input;
using AetherDPS.Engine;
using AetherDPS.Engine.Replay;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;

namespace AetherDPS.App.Views;

/// <summary>
/// Zeitleiste eines Versuchs: Boss-Leben als Kurve, Stagger-Phasen als Bänder (violett gebrochen, rot umrandet
/// gescheitert), Tode als rote Marken, Flächenschäden als Striche in der Farbe ihrer Fähigkeit, die Wipe-Mechanik
/// als roter Balken vom Wirken bis zum Einschlag, die Abspielposition als Linie.
/// Klicken oder Ziehen springt (<see cref="SeekCommand"/> mit ms).
/// </summary>
public sealed class ReplayTimeline : Control
{
    public static readonly StyledProperty<FightReplay?> ReplayProperty = AvaloniaProperty.Register<ReplayTimeline, FightReplay?>(nameof(Replay));
    public static readonly StyledProperty<AttemptAnalysis?> AnalysisProperty = AvaloniaProperty.Register<ReplayTimeline, AttemptAnalysis?>(nameof(Analysis));
    public static readonly StyledProperty<double> TimeMsProperty = AvaloniaProperty.Register<ReplayTimeline, double>(nameof(TimeMs));
    public static readonly StyledProperty<ICommand?> SeekCommandProperty = AvaloniaProperty.Register<ReplayTimeline, ICommand?>(nameof(SeekCommand));
    public static readonly StyledProperty<FontFamily> FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner<ReplayTimeline>();

    static ReplayTimeline() => AffectsRender<ReplayTimeline>(ReplayProperty, AnalysisProperty, TimeMsProperty);

    public FightReplay? Replay { get => GetValue(ReplayProperty); set => SetValue(ReplayProperty, value); }
    public AttemptAnalysis? Analysis { get => GetValue(AnalysisProperty); set => SetValue(AnalysisProperty, value); }
    public double TimeMs { get => GetValue(TimeMsProperty); set => SetValue(TimeMsProperty, value); }
    public ICommand? SeekCommand { get => GetValue(SeekCommandProperty); set => SetValue(SeekCommandProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }

    private const double Pad = 10;
    private bool dragging;

    public ReplayTimeline()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        Focusable = true;
        Height = 64;
    }

    private static IBrush Token(string key) => Services.TokenBrush.Get(key);

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(Token("Surface.WellDeep"), null, bounds, 8, 8);
        if (Replay is not { } r || Analysis is not { } an) return;
        var a = an.Attempt;
        double w = bounds.Width - 2 * Pad, top = 8, h = bounds.Height - 24;
        double X(int ms) => Pad + (ms - a.StartMs) / (double)Math.Max(1, a.EndMs - a.StartMs) * w;

        // unterwegs (weit weg vom Boss): hier fehlen Treffer des Bosses auf andere
        var font = new Typeface(FontFamily);
        foreach (var away in an.Away)
        {
            var rect = new Rect(X(away.StartMs), top, Math.Max(2, X(away.EndMs) - X(away.StartMs)), h);
            context.DrawRectangle(Token("Surface.Track"), null, rect, 3, 3);
            var label = new FormattedText(Loc.T("replay.away_band"), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, font, 10, Token("Text.Muted"));
            if (label.Width + 8 < rect.Width) context.DrawText(label, new Point(rect.X + 4, top + 2));
        }

        foreach (var s in an.Staggers)
        {
            var rect = new Rect(X(s.StartMs), top, Math.Max(2, X(s.EndMs) - X(s.StartMs)), h);
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(168, 152, 255), s.Failed ? 0.12 : 0.28), s.Failed ? new Pen(Token("Signal.Bad"), 1.5) : null, rect, 3, 3);
        }

        // Boss-Leben
        long max = ReplayRecorder.MaxHp(r, a.Boss);
        var hp = r.Hp.Where(x => x.Actor == a.Boss && x.Ms >= a.StartMs && x.Ms <= a.EndMs).ToList();
        if (max > 0 && hp.Count > 1)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(X(hp[0].Ms), top + h * (1 - hp[0].Hp / (double)max)), false);
                foreach (var x in hp.Skip(1)) g.LineTo(new Point(X(x.Ms), top + h * (1 - Math.Clamp(x.Hp / (double)max, 0, 1))));
                g.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(Token("Signal.Bad"), 1.6), geo);
        }

        // Boss-Fähigkeiten unten in ihrer Farbe (wie auf der Karte); Wipe-Mechanik vom Wirken bis zum Einschlag
        foreach (var e in an.Aoes)
        {
            var ab = an.Abilities.FirstOrDefault(x => x.Skill == e.Skill) ?? new BossAbility(e.Skill, "", e.Kind, 1);
            var brush = ReplayPalette.Brush(ab);
            if (e.IsWipe)
            {
                double x0 = X(e.CastMs), x1 = X(e.Ms);
                context.DrawRectangle(brush, null, new Rect(x0, top + h - 8, Math.Max(3, x1 - x0), 8), 2, 2);
                context.DrawLine(new Pen(brush, 2.5), new Point(x1, top), new Point(x1, top + h));
            }
            else context.DrawRectangle(brush, null, new Rect(X(e.Ms) - 1.5, top + h - 12, 3, 12), 1, 1);
        }
        foreach (var d in an.Deaths)
        {
            context.DrawLine(new Pen(Token("Signal.Bad"), 2), new Point(X(d.Ms), top), new Point(X(d.Ms), top + h));
            context.DrawEllipse(Token("Signal.Bad"), null, new Point(X(d.Ms), top + 3), 3.5, 3.5);
        }

        double px = X((int)TimeMs);
        context.DrawLine(new Pen(Token("Text.Primary"), 2), new Point(px, 2), new Point(px, top + h + 4));
        var start = new FormattedText("0:00", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, font, 11, Token("Text.Muted"));
        context.DrawText(start, new Point(Pad, bounds.Height - 15));
        var len = TimeSpan.FromMilliseconds(a.EndMs - a.StartMs).ToString(@"m\:ss", CultureInfo.InvariantCulture);
        var end = new FormattedText(len, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, font, 11, Token("Text.Muted"));
        context.DrawText(end, new Point(bounds.Width - Pad - end.Width, bounds.Height - 15));
    }

    private void SeekTo(Point p)
    {
        if (Analysis is not { } an) return;
        var a = an.Attempt;
        double f = Math.Clamp((p.X - Pad) / Math.Max(1, Bounds.Width - 2 * Pad), 0, 1);
        int ms = a.StartMs + (int)(f * (a.EndMs - a.StartMs));
        if (SeekCommand?.CanExecute(ms) == true) SeekCommand.Execute(ms);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();   // für die Tasten der Replay-Ansicht
        dragging = true;
        e.Pointer.Capture(this);
        SeekTo(e.GetPosition(this));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (dragging) SeekTo(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        dragging = false;
        if (e.Pointer.Captured == this) e.Pointer.Capture(null);
    }
}
