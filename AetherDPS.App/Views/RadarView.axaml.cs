using AetherDPS.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace AetherDPS.App.Views;

public partial class RadarView : UserControl
{
    // eigener Takt, solange das Radar zu sehen ist – unabhängig vom Sekundentakt des Hauptfensters,
    // der nach Schließen ins Tray nicht immer wieder anläuft (Nutzer: „aktualisiert sich nur per Klick“)
    private readonly DispatcherTimer timer;

    public RadarView()
    {
        InitializeComponent();
        timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Normal, (_, _) =>
        {
            if (IsEffectivelyVisible && DataContext is RadarViewModel vm) vm.Refresh(force: true);
        });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }
}
