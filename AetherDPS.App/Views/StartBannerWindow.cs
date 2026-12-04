using AetherDPS.App.Services;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AetherDPS.App.Views;

/// <summary>
/// Kurze Einblendung im oberen Drittel des Spiel-Bildschirms, wenn ein Termin beginnt oder ein Boss erscheint
/// („Raumzeit-Riss · offen für 10 Min.“). Klick-durchlässig, ohne Fokus, ohne Ton; nach 2,5 s blendet sie aus.
/// Kommen zwei Starts kurz nacheinander, stehen sie untereinander.
/// </summary>
public sealed class StartBannerWindow : Window
{
    public static readonly TimeSpan Shown = TimeSpan.FromSeconds(2.5);

    private readonly StackPanel lines = new() { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly DispatcherTimer hideTimer;

    public StartBannerWindow()
    {
        Title = "AetherDPS";
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        CanResize = false;
        ShowActivated = false;
        ShowInTaskbar = false;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = lines;
        Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(350) }];
        ClickThrough.NeverActivate(this);
        Opened += (_, _) => ClickThrough.Set(this, true);
        SizeChanged += (_, _) => Place();
        hideTimer = new DispatcherTimer { Interval = Shown };
        hideTimer.Tick += (_, _) =>
        {
            hideTimer.Stop();
            Opacity = 0;
            DispatcherTimer.RunOnce(() =>
            {
                if (Opacity > 0) return;   // inzwischen neue Meldung
                lines.Children.Clear();
                Hide();
            }, TimeSpan.FromMilliseconds(400));
        };
    }

    public void ShowStart(string title, string text)
    {
        if (Opacity == 0) lines.Children.Clear();
        if (lines.Children.Count >= 3) lines.Children.RemoveAt(0);
        lines.Children.Add(Line(title, text));
        Opacity = 1;
        if (!IsVisible) Show();
        Place();
        hideTimer.Stop();
        hideTimer.Start();
    }

    private static Border Line(string title, string text) => new()
    {
        Background = TokenBrush.Get("Surface.WellDeep"),
        BorderBrush = TokenBrush.Get("Signal.Good"),
        BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(28),
        Padding = new Thickness(28, 10, 28, 12),
        HorizontalAlignment = HorizontalAlignment.Center,
        Child = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = title, FontSize = 26, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = TokenBrush.Get("Text.Primary"),
                },
                new TextBlock
                {
                    Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = TokenBrush.Get("Signal.Good"),
                },
            },
        },
    };

    /// <summary>Waagerecht mittig, oben im mittleren Drittel des Bildschirms mit dem Spiel (sonst Hauptbildschirm).</summary>
    private void Place()
    {
        var area = ScreenCapture.GameMonitor() ?? (Screens.Primary ?? Screens.All.FirstOrDefault())?.Bounds;
        if (area is not PixelRect r) return;
        var size = PixelSize.FromSize(Bounds.Size, RenderScaling);
        Position = new PixelPoint(r.X + (r.Width - size.Width) / 2, r.Y + (int)(r.Height * 0.28) - size.Height / 2);
    }
}
