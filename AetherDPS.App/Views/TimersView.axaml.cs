using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace AetherDPS.App.Views;

public partial class TimersView : UserControl
{
    /// <summary>Mindestbreite einer Timer-Kachel bzw. einer Feldboss-Spalte; daraus folgt die Spaltenzahl.</summary>
    private const double TileWidth = 280, MapWidth = 330;

    public TimersView()
    {
        InitializeComponent();
        Page.SizeChanged += (_, _) => Columns();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ViewModels.TimersViewModel vm)
            {
                vm.Rows.CollectionChanged += OnCountChanged;
                vm.FieldBossGroups.CollectionChanged += OnCountChanged;
            }
            Columns();
        };
    }

    private void OnCountChanged(object? sender, NotifyCollectionChangedEventArgs e) => Columns();

    /// <summary>
    /// Spalten passend zur Breite, aber nie mehr als Einträge: zwei Timer füllen die Breite mit zwei Kacheln,
    /// statt links zu kleben (Rückmeldung 19.10.2026).
    /// </summary>
    private void Columns()
    {
        double width = Page.Bounds.Width;
        if (width <= 0) return;
        if (Tiles.ItemsPanelRoot is UniformGrid tiles)
            tiles.Columns = Math.Clamp(Math.Min(Tiles.ItemCount, (int)((width - 20) / TileWidth)), 1, 4);
        if (Maps.ItemsPanelRoot is UniformGrid maps)
            maps.Columns = Math.Clamp(Math.Min(Maps.ItemCount, (int)(width / MapWidth)), 1, 4);
    }
}
