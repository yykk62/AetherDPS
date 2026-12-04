using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AetherDPS.App.Views;

/// <summary>
/// Overlays mit der Maus verschieben, ohne erst den Platzierungsmodus zu öffnen (Wunsch 19.10.2026): linke Taste
/// halten und ziehen, das Fenster rastet wie im Modus am Bildschirmrand und an den anderen Overlays ein.
/// Ein Klick ohne Bewegung bleibt ein Klick (Spieler wählen, Radar aufklappen). Knöpfe und die Karte im Pet-Radar
/// behandeln ihre Klicks selbst und verschieben deshalb nicht. Einstellung „Overlays an fester Position“ schaltet es ab.
/// </summary>
public static class OverlayDrag
{
    /// <summary>Ab so vielen Pixeln Bewegung wird aus dem Klick ein Verschieben.</summary>
    private const int Threshold = 4;

    private static readonly List<Window> windows = [];

    /// <summary>„Overlays an fester Position“ (MeterSettings.OverlaysFixed), von der App beim Start gesetzt.</summary>
    public static Func<bool> IsFixed { get; set; } = () => false;

    /// <param name="allowed">Zusätzlich zur Einstellung, z. B. nicht bei Klick-durch.</param>
    /// <param name="moved">Nach dem Loslassen: Position speichern.</param>
    /// <param name="skip">Druckpunkte, die nicht verschieben (z. B. der Rand zum Breiterziehen).</param>
    /// <param name="clicked">Losgelassen ohne zu ziehen, mit dem Element unter dem Druckpunkt.</param>
    public static void Attach(Window window, Func<bool>? allowed = null, Action? moved = null, Func<PointerPressedEventArgs, bool>? skip = null,
        Action<object?>? clicked = null)
    {
        windows.Add(window);
        window.Closed += (_, _) => windows.Remove(window);
        PixelPoint? pressedAt = null;
        PixelPoint windowFrom = default;
        bool dragging = false;
        object? source = null;

        void Reset(IPointer? pointer)
        {
            if (dragging) moved?.Invoke();
            pressedAt = null;
            dragging = false;
            if (pointer?.Captured is not null) pointer.Capture(null);
        }

        window.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (IsFixed() || allowed?.Invoke() == false || skip?.Invoke(e) == true) return;
            if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) return;
            pressedAt = window.PointToScreen(e.GetPosition(window));
            windowFrom = window.Position;
            source = e.Source;
            e.Pointer.Capture(window);
        }, RoutingStrategies.Bubble);

        window.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (pressedAt is not { } from) return;
            if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
            {
                Reset(e.Pointer);
                return;
            }
            var now = window.PointToScreen(e.GetPosition(window));
            var delta = now - from;
            if (!dragging && Math.Abs(delta.X) + Math.Abs(delta.Y) < Threshold * window.RenderScaling) return;
            dragging = true;
            window.Cursor = new Cursor(StandardCursorType.SizeAll);
            OverlayPlacement.Snap(window, windowFrom + delta, windows.Where(w => w != window && w.IsVisible));
            e.Handled = true;
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        window.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (pressedAt is null) return;
            if (dragging) e.Handled = true;
            else clicked?.Invoke(source);
            window.Cursor = null;
            Reset(e.Pointer);
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        window.PointerCaptureLost += (_, _) =>
        {
            if (pressedAt is null) return;
            window.Cursor = null;
            if (dragging) moved?.Invoke();
            pressedAt = null;
            dragging = false;
        };
    }
}
