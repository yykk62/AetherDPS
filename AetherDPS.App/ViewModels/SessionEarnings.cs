using System.Collections.ObjectModel;
using AetherDPS.Engine;
using Avalonia.Threading;
using AetherDPS.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AetherDPS.App.ViewModels;

/// <summary>Eine Währung mit Bewegung in dieser Sitzung.</summary>
public sealed record EarningRow(string Name, string Amount, string Gained, string PerHour, bool Up);

/// <summary>Ertrag einer Tätigkeit: Riss, Dungeon-Art, offene Welt.</summary>
public sealed record ActivityRow(string Name, string Detail, string Main, string Other, bool Up);

/// <summary>
/// „Diese Sitzung“ auf Jetzt (nur Vorschau): was sich an Währungen seit dem Start der App getan hat, mit Stand und
/// Wert pro Stunde. Daten aus <see cref="Currencies"/> (Inventar-Pakete), alles lokal.
/// </summary>
public sealed partial class SessionEarnings : ObservableObject
{
    /// <summary>Hochrechnung pro Stunde erst nach so langer Zeit (sonst springen die Zahlen).</summary>
    private static readonly TimeSpan MinForRate = TimeSpan.FromMinutes(10);

    private readonly Currencies currencies;

    public ObservableCollection<EarningRow> Rows { get; } = [];
    public ObservableCollection<ActivityRow> Activities { get; } = [];
    [ObservableProperty] private bool hasActivities;
    public bool Available { get; }
    [ObservableProperty] private bool hasData;

    public SessionEarnings(Currencies currencies, Engine.Updates.UpdateService updates)
    {
        this.currencies = currencies;
        Available = updates.PreviewFeatures;
        currencies.Changed += (_, _) => Dispatcher.UIThread.Post(() => Refresh());
        Refresh();
    }

    public void Refresh(DateTime? at = null)
    {
        var now = at ?? currencies.Clock();
        Rows.Clear();
        var all = currencies.All;
        // Wie im Spiel: Kinah (Gesamt) = Kinah + Kinah (Gebunden), zuerst
        var kinah = all.Where(c => Currencies.KinahParts.Contains(c.Id)).ToList();
        if (kinah.Count == Currencies.KinahParts.Length && kinah.Any(c => c.Gained != 0))
            Add(Loc.T("earn.kinah_total"), kinah.Sum(c => c.Current), kinah.Sum(c => c.Gained), kinah.Min(c => c.FirstSeen), now);
        // Kinah, dann Kinah (Gebunden), dann der Rest nach Nummer
        foreach (var c in all.Where(c => c.Gained != 0).OrderBy(c => Array.IndexOf(Currencies.KinahParts, c.Id) is var i and >= 0 ? i : 99).ThenBy(c => c.Id))
            Add(Currencies.Name(c.Id) ?? Loc.T("earn.unknown", c.Id), c.Current, c.Gained, c.FirstSeen, now);
        HasData = Available && Rows.Count > 0;

        // Nach Tätigkeit: Kinah (gesamt) vorn, andere Währungen darunter; nur Tätigkeiten mit Ertrag
        Activities.Clear();
        foreach (var a in currencies.ByActivity())
        {
            long kinahGain = a.Gained.Where(g => Currencies.KinahParts.Contains(g.Key)).Sum(g => g.Value);
            var others = a.Gained.Where(g => g.Value != 0 && !Currencies.KinahParts.Contains(g.Key) && Currencies.Name(g.Key) is not null)
                .OrderByDescending(g => Math.Abs(g.Value)).Take(2)
                .Select(g => Signed(g.Value) + " " + Currencies.Name(g.Key)).ToList();
            if (kinahGain == 0 && others.Count == 0) continue;
            int minutes = Math.Max(1, (int)Math.Round(a.Time.TotalMinutes));
            Activities.Add(new ActivityRow(Loc.T(RunCategory.Key(a.Kind)),
                a.Visits > 0 ? Loc.T("earn.activity_visits", a.Visits, minutes) : Loc.T("earn.activity_time", minutes),
                kinahGain != 0 ? Loc.T("earn.kinah", Signed(kinahGain)) : "", string.Join(", ", others), kinahGain > 0));
        }
        HasActivities = Available && Activities.Count > 1;   // eine einzige Tätigkeit sagt nichts Neues
    }

    private static string Signed(long value) => (value > 0 ? "+" : "−") + Math.Abs(value).ToString("N0", Loc.Culture);

    private void Add(string name, long current, long gained, DateTime firstSeen, DateTime now)
    {
        var span = now - firstSeen;
        var perHour = span >= MinForRate ? Loc.T("earn.per_hour", Format.Compact((long)(gained / span.TotalHours))) : "";
        Rows.Add(new EarningRow(name, Loc.T("earn.amount", current.ToString("N0", Loc.Culture)),
            (gained > 0 ? "+" : "−") + Math.Abs(gained).ToString("N0", Loc.Culture), perHour, gained > 0));
    }
}
