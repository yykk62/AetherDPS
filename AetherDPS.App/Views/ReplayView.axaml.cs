using AetherDPS.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AetherDPS.App.Views;

public partial class ReplayView : UserControl
{
    public ReplayView()
    {
        InitializeComponent();
        // Leertaste: Abspielen/Pause, ←/→: 5 s (mit Umschalt 1 s), Pos1/Ende: Anfang/Ende des Versuchs.
        // Tunnel, damit die Leertaste nicht den gerade fokussierten Knopf auslöst.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ReplayViewModel vm || vm.Attempt is not { } a) return;
        int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1_000 : 5_000;
        switch (e.Key)
        {
            case Key.Space: vm.TogglePlayCommand.Execute(null); break;
            case Key.Left: vm.SeekCommand.Execute(vm.TimeMs - step); break;
            case Key.Right: vm.SeekCommand.Execute(vm.TimeMs + step); break;
            case Key.Home: vm.SeekCommand.Execute((double)a.StartMs); break;
            case Key.End: vm.SeekCommand.Execute((double)a.EndMs); break;
            default: return;
        }
        e.Handled = true;
    }
}
