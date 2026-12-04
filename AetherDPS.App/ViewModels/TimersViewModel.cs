using System.Collections.ObjectModel;
using System.Globalization;
using AetherDPS.Engine;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AetherDPS.App.ViewModels;

public static class TimerIcons
{
    public static string For(TimerItem item) => item.Kind switch
    {
        TimerKind.Boss or TimerKind.FieldBoss => "skull",
        TimerKind.Custom => "stopwatch",
        _ => item.Category switch { "Riss" => "portal", "Weltboss" => "crown", _ => "star" },
    };
}

public static class TimerFormat
{
    /// <summary>
    /// Restzeit, die nicht wie eine Uhrzeit aussieht (Kritik 19.10.: „20:23:16 um 21:00“ las sich wie zwei Uhrzeiten):
    /// „4 T 20 Std.“, „1 Std. 24 Min.“, „41 Min.“, erst unter 10 Minuten mit Sekunden „7:12“.
    /// </summary>
    public static string Left(TimeSpan left) =>
        left.TotalHours >= 24 ? Loc.T("time.days_hours", (int)left.TotalDays, left.Hours)
        : left.TotalHours >= 1 ? Loc.T("time.hours_minutes", (int)left.TotalHours, left.Minutes)
        : left.TotalMinutes >= 10 ? Loc.T("timer.minutes", (int)left.TotalMinutes)
        : left.ToString(@"m\:ss");

    /// <summary>Uhrzeit, mit Wochentag, wenn nicht heute.</summary>
    public static string Clock(DateTime t, DateTime now) =>
        t.Date == now.Date ? t.ToString("HH:mm", Loc.Culture) : t.ToString("ddd HH:mm", Loc.Culture);

    /// <summary>Heute „um 02:00“, an anderen Tagen „Fr 21:00“.</summary>
    public static string At(DateTime t, DateTime now) =>
        t.Date == now.Date ? Loc.T("timer.at_time", Clock(t, now)) : Clock(t, now);
}

public sealed partial class TimerRow(TimersViewModel owner, TimerItem item) : ObservableObject
{
    public TimerItem Item { get; } = item;
    public string Icon => TimerIcons.For(Item);
    public string Name => Item.Name + (Item.Unconfirmed ? " *" : "");
    public string Detail => Item.Detail ?? "";
    public bool IsBoss => Item.Kind == TimerKind.Boss;
    public bool IsCustom => Item.Kind == TimerKind.Custom;
    public bool IsSchedule => Item.Kind == TimerKind.Schedule;
    public bool NeedsRespawn => IsBoss && Item.DueAt is null;

    [ObservableProperty] private string remaining = "";
    [ObservableProperty] private string at = "";
    [ObservableProperty] private bool isDue;
    [ObservableProperty] private bool isSoon;
    /// <summary>Läuft gerade (Termin offen, Feldboss lebt) – grün, statt eines Countdowns bis zum Start.</summary>
    [ObservableProperty] private bool isOpen;
    /// <summary>Countdown-Spur: füllt sich in der letzten Stunde vor dem Termin (0…100).</summary>
    [ObservableProperty] private double urgency;
    [ObservableProperty] private bool hasUrgency;
    [ObservableProperty] private string respawnMinutes = "";

    /// <summary>Zustand in einem Wort: geschlossen, offen, tot, lebt, läuft, jetzt (Marke auf der Kachel).</summary>
    [ObservableProperty] private string status = "";
    /// <summary>Was der Countdown zählt: „öffnet in“, „schließt in“, „erscheint in“ …</summary>
    [ObservableProperty] private string phase = "";
    /// <summary>Wann, als Satz: „öffnet um 02:00“, „offen bis 02:45“ (Kachel und Pill).</summary>
    [ObservableProperty] private string when = "";

    /// <summary>Mehr als 12 Stunden weg – Kachel gedimmt, damit Nahes hervorsticht.</summary>
    [ObservableProperty] private bool isFar;

    /// <summary>Riss „öffnet“, andere Termine „beginnen“.</summary>
    private bool IsRift => Item.Category == "Riss";

    private static string Clock(DateTime t, DateTime now) => TimerFormat.Clock(t, now);
    private static string Countdown(TimeSpan left) => TimerFormat.Left(left);

    public void Update(DateTime now)
    {
        IsOpen = Item.Open && (Item.OpenUntil is not DateTime end || end > now);
        if (Item.OpenUntil is DateTime until && IsOpen)
        {
            // Offen: Restzeit bis zum Schließen statt Countdown bis zum nächsten Termin
            (IsDue, IsSoon, HasUrgency, Urgency) = (false, false, false, 0);
            At = TimerFormat.At(until, now);
            Remaining = Countdown(until - now);
            Status = Loc.T("timer.state.open");
            Phase = Loc.T("timer.phase.closes");
            When = Loc.T("timer.when.open_until", Clock(until, now));
            return;
        }
        if (Item.DueAt is not DateTime due)
        {
            // Feldboss lebt, Boss ohne Respawn-Zeit, eigener Timer noch nicht gestartet
            Remaining = Item.State ?? "–";
            At = "";
            Phase = "";
            When = "";
            Status = IsOpen ? Loc.T("timer.state.alive") : NeedsRespawn ? Loc.T("timer.state.unknown") : "";
            return;
        }
        var left = due - now;
        IsFar = left > TimeSpan.FromHours(12);
        IsDue = left <= TimeSpan.Zero;
        IsSoon = !IsDue && left <= TimeSpan.FromMinutes(10);
        HasUrgency = left <= TimeSpan.FromHours(1);
        Urgency = Math.Clamp(100 - left.TotalMinutes / 60 * 100, 0, 100);
        string clock = Clock(due, now);
        At = TimerFormat.At(due, now);
        Remaining = IsDue ? Loc.T("timer.now") : Countdown(left);
        (Status, Phase, When) = Item.Kind switch
        {
            _ when IsDue => (Loc.T("timer.state.now"), "", Loc.T(IsRift ? "timer.when.opened" : "timer.when.started", clock)),
            TimerKind.Schedule when IsRift => (Loc.T("timer.state.closed"), Loc.T("timer.phase.opens"), Loc.T("timer.when.opens", clock)),
            TimerKind.Schedule => (Loc.T("timer.state.planned"), Loc.T("timer.phase.starts"), Loc.T("timer.when.starts", clock)),
            TimerKind.Custom => (Loc.T("timer.state.running"), Loc.T("timer.phase.done"), Loc.T("timer.when.done", clock)),
            _ => (Loc.T("timer.state.dead"), Loc.T("timer.phase.appears"), Loc.T("timer.when.appears", clock)),
        };
    }

    [RelayCommand]
    private void SaveRespawn()
    {
        if (int.TryParse(RespawnMinutes, out var minutes) && minutes > 0) owner.SetRespawn(Item.Name, minutes);
    }

    [RelayCommand]
    private void Ignore() => owner.Ignore(Item.Name);

    [RelayCommand]
    private void Start() => owner.StartCustom(Item.Name);

    [RelayCommand]
    private void Remove() => owner.Remove(Item.Kind, Item.Name);

    [RelayCommand]
    private void HideInOverlay() => owner.SetOverlay(Item, false);

}

/// <summary>Fester Termin (Riss, Belagerung …) – nur an/aus und Erinnerung, die Zeiten stimmen von selbst.</summary>
public sealed partial class ScheduleToggle : ObservableObject
{
    private readonly TimersViewModel owner;
    public ScheduleEntry Entry { get; }
    public string Name => Entry.DisplayName;
    public string Detail => Entry.Describe();

    [ObservableProperty] private bool enabled;
    [ObservableProperty] private bool reminder;
    [ObservableProperty] private bool showOpen;

    /// <summary>Schalter „solange offen anzeigen“: nur in der Vorschau, nur mit bekannter Öffnungsdauer.</summary>
    public bool CanShowOpen => owner.OpenPhasesAvailable && Entry.OpenMinutes > 0;
    public string ShowOpenTip => Loc.T("timers.show_open_tip", Entry.OpenMinutes);

    public ScheduleToggle(TimersViewModel owner, ScheduleEntry entry)
    {
        this.owner = owner;
        Entry = entry;
        enabled = entry.Enabled;
        reminder = entry.Reminder;
        showOpen = entry.ShowOpen;
    }

    partial void OnEnabledChanged(bool value) => owner.UpdateSchedule(Entry, value, Reminder);
    partial void OnReminderChanged(bool value) => owner.UpdateSchedule(Entry, Enabled, value);
    partial void OnShowOpenChanged(bool value) => owner.Service.SetScheduleShowOpen(Entry, value);
}

/// <summary>Ein Feldboss im Reiter „Timer“: Stern = im Overlay und mit Erinnerung.</summary>
public sealed partial class FieldBossRow(FieldBosses service, FieldBossInfo boss) : ObservableObject
{
    public FieldBossInfo Boss { get; } = boss;
    public string Name => Boss.Name;

    [ObservableProperty] private bool isFavorite;
    [ObservableProperty] private string state = "";
    [ObservableProperty] private string at = "";
    [ObservableProperty] private bool isUp;
    [ObservableProperty] private bool isEstimated;

    public void Update(FieldBossView view, DateTime now)
    {
        IsFavorite = view.Favorite;
        IsEstimated = view.Estimated || view.Status is FieldBossStatus.ProbablyUp or FieldBossStatus.Unknown;
        IsUp = view.Status is FieldBossStatus.Alive or FieldBossStatus.ProbablyUp;
        // Uhrzeit nur, wenn sie etwas sagt: beim Warten auf den Respawn („um 01:18“), nicht doppelt bei „lebt seit …“
        At = view.Time is DateTime t && view.Status is FieldBossStatus.Respawning or FieldBossStatus.Scheduled
            ? TimerFormat.At(t, now) : "";
        State = view.Status switch
        {
            FieldBossStatus.Alive => view.Time is DateTime since ? Loc.T("fb.alive_since", since) : Loc.T("fb.alive"),
            FieldBossStatus.Respawning or FieldBossStatus.Scheduled when view.Time is DateTime due =>
                Left(due - now) + (view.Estimated ? " ~" : ""),
            FieldBossStatus.ProbablyUp => Loc.T("fb.probably_up"),
            _ => "–",   // noch keine Daten: der Hinweis „Karte öffnen“ steht einmal über der Liste
        };
    }

    private static string Left(TimeSpan left) => TimerFormat.Left(left);

    [RelayCommand]
    private void ToggleFavorite() => service.SetFavorite(Boss.Npc, !IsFavorite);
}

public sealed record OverlayModeOption(string Code, string Name)
{
    public override string ToString() => Name;
}

public sealed class FieldBossGroup(string name, bool expanded)
{
    public string Name { get; } = name;
    public bool Expanded { get; set; } = expanded;
    public ObservableCollection<FieldBossRow> Rows { get; } = [];
}

public sealed partial class TimersViewModel : ObservableObject
{
    private readonly TimerService timers;
    private readonly FieldBosses fieldBosses;

    /// <summary>Feldbosse je Karte (nur Karten, die es in der EU gibt oder für die schon Daten kamen).</summary>
    public ObservableCollection<FieldBossGroup> FieldBossGroups { get; } = [];

    [ObservableProperty] private bool fieldBossesKnown;

    public ObservableCollection<TimerRow> Rows { get; } = [];
    public ObservableCollection<ScheduleToggle> Schedules { get; } = [];

    /// <summary>Kein Timer aktiv – „Als Nächstes“ zeigt dann einen Hinweis.</summary>
    [ObservableProperty] private bool isEmpty;

    [ObservableProperty] private string newName = "";
    [ObservableProperty] private string newMinutes = "";
    [ObservableProperty] private string reminderMinutes;

    /// <summary>Timer-Overlay ein/aus (die App reagiert darauf).</summary>
    public event EventHandler? OverlayVisibilityChanged;

    private readonly MeterSettings meterSettings;

    public IReadOnlyList<OverlayModeOption> OverlayModes { get; } =
    [
        new("always", Loc.T("timers.overlay_always")),
        new("soon", Loc.T("timers.overlay_soon")),
        new("off", Loc.T("timers.overlay_off")),
    ];

    [ObservableProperty] private OverlayModeOption selectedOverlayMode;
    [ObservableProperty] private bool isSoonMode;
    [ObservableProperty] private string soonMinutes;

    /// <summary>„always“, „soon“ oder „off“.</summary>
    public string OverlayMode => SelectedOverlayMode.Code;

    public int OverlaySoonMinutes => Math.Max(1, timers.Settings.OverlaySoonMinutes);

    public TimersViewModel(TimerService timers, FieldBosses fieldBosses, MeterSettings meterSettings)
    {
        this.timers = timers;
        this.fieldBosses = fieldBosses;
        this.meterSettings = meterSettings;
        var mode = timers.Settings.OverlayMode ?? (timers.Settings.OverlayVisible ? "always" : "off");
        selectedOverlayMode = OverlayModes.FirstOrDefault(m => m.Code == mode) ?? OverlayModes[0];
        isSoonMode = selectedOverlayMode.Code == "soon";
        soonMinutes = timers.Settings.OverlaySoonMinutes.ToString(CultureInfo.InvariantCulture);
        BuildFieldBosses();
        reminderMinutes = timers.Settings.ReminderMinutes.ToString(CultureInfo.InvariantCulture);
        timers.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
        Rebuild();
        ReloadSchedules();
    }

    public TimerService Service => timers;

    private void Rebuild()
    {
        Rows.Clear();
        foreach (var item in timers.Items().OrderBy(i => i.DueAt ?? DateTime.MaxValue)) Rows.Add(new TimerRow(this, item));
        IsEmpty = Rows.Count == 0;
        BuildFieldBosses();
        Tick();
    }

    public void ReloadSchedules()
    {
        Schedules.Clear();
        foreach (var s in timers.Schedules) Schedules.Add(new ScheduleToggle(this, s));
    }

    public void Tick()
    {
        var now = DateTime.Now;
        // Termin vorbei → nächsten Termin neu berechnen
        if (NeedsRebuild(Rows, now))
        {
            Rebuild();
            return;
        }
        foreach (var row in Rows) row.Update(now);
        UpdateFieldBosses(now);
    }

    /// <summary>Termin begonnen (Countdown bei 0) oder Öffnung vorbei → Liste neu berechnen.</summary>
    internal static bool NeedsRebuild(IEnumerable<TimerRow> rows, DateTime now) =>
        rows.Any(r => r.Item.Kind == TimerKind.Schedule && (r.Item.OpenUntil is DateTime until ? until <= now : r.Item.DueAt is DateTime due && due <= now));

    /// <summary>Vorschau: offene Termine weiter zeigen und Einblendung beim Start (siehe TimerService.OpenPhases).</summary>
    public bool OpenPhasesAvailable => timers.OpenPhases;

    /// <summary>Global: Termine anzeigen, solange sie offen sind (je Termin abwählbar).</summary>
    public bool ShowOpen
    {
        get => timers.Settings.OverlayShowOpen;
        set
        {
            if (timers.Settings.OverlayShowOpen == value) return;
            timers.Settings.OverlayShowOpen = value;
            timers.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Kurze Einblendung in der Bildschirmmitte, wenn etwas beginnt.</summary>
    public bool StartBanner
    {
        get => timers.Settings.StartBanner;
        set
        {
            if (timers.Settings.StartBanner == value) return;
            timers.Settings.StartBanner = value;
            timers.SaveQuiet();
            OnPropertyChanged();
        }
    }

    // Eltnen und Morheim gibt es in der EU noch nicht – erscheinen erst, wenn der Server sie schickt.
    // Verteron/Eltnen sind Elyos-Gebiete, Altgard/Morheim Asmodier-Gebiete, die Abyss teilen sich beide.
    private static readonly HashSet<int> EuMaps = [1010, 1110, 20, 22];
    private static readonly HashSet<int> ElyosMaps = [1010, 1011], AsmodianMaps = [1110, 1111];

    private List<int> shownMaps = [];

    /// <summary>Server 13xx = Elyos, 23xx = Asmodier (EU); unbekannt = beide.</summary>
    private HashSet<int>? OtherFactionMaps()
    {
        var server = meterSettings.CharacterServer;
        if (server is null || !server.StartsWith('#') || !int.TryParse(server.AsSpan(1), out var id)) return null;
        return (id / 1000) switch { 1 => AsmodianMaps, 2 => ElyosMaps, _ => null };
    }

    private List<int> VisibleMaps(Dictionary<int, FieldBossView> views)
    {
        var other = OtherFactionMaps();
        return fieldBosses.Maps
            .Where(map => (EuMaps.Contains(map.Id) && other?.Contains(map.Id) != true) || HasData(map, views))
            .Select(m => m.Id).ToList();
    }

    private static bool HasData(FieldBossMap map, Dictionary<int, FieldBossView> views) =>
        map.Bosses.Any(b => views.TryGetValue(b.Slot, out var v) && v.Status is not (FieldBossStatus.Unknown or FieldBossStatus.Scheduled));

    private void BuildFieldBosses()
    {
        var views = fieldBosses.Views().ToDictionary(v => v.Boss.Slot);
        var visible = VisibleMaps(views);
        if (visible.SequenceEqual(shownMaps) && FieldBossGroups.Count > 0) return;
        shownMaps = visible;
        FieldBossGroups.Clear();
        foreach (var map in fieldBosses.Maps.Where(m => visible.Contains(m.Id)))
        {
            bool hasData = HasData(map, views);
            var group = new FieldBossGroup(map.Name, hasData || map.Bosses.Any(b => views.TryGetValue(b.Slot, out var v) && v.Favorite));
            foreach (var boss in map.Bosses) group.Rows.Add(new FieldBossRow(fieldBosses, boss));
            FieldBossGroups.Add(group);
        }
        UpdateFieldBosses(DateTime.Now);
    }

    private void UpdateFieldBosses(DateTime now)
    {
        var views = fieldBosses.Views(now).ToDictionary(v => v.Boss.Slot);
        foreach (var row in FieldBossGroups.SelectMany(g => g.Rows))
            if (views.TryGetValue(row.Boss.Slot, out var view)) row.Update(view, now);
        FieldBossesKnown = fieldBosses.HasData;
    }

    partial void OnSelectedOverlayModeChanged(OverlayModeOption value)
    {
        if (value is null) return;
        IsSoonMode = value.Code == "soon";
        timers.Settings.OverlayMode = value.Code;
        timers.Settings.OverlayVisible = value.Code != "off";
        timers.Save();
        OverlayVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSoonMinutesChanged(string value)
    {
        if (!int.TryParse(value, out var m) || m is < 1 or > 180 || m == timers.Settings.OverlaySoonMinutes) return;
        timers.Settings.OverlaySoonMinutes = m;
        timers.Save();
        OverlayVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Pills gesperrt (Klicks gehen ins Spiel) – entsperren hier oder im Tray.</summary>
    public bool OverlayLocked
    {
        get => timers.Settings.OverlayLocked;
        set
        {
            if (timers.Settings.OverlayLocked == value) return;
            timers.Settings.OverlayLocked = value;
            timers.SaveQuiet();
            OnPropertyChanged();
        }
    }

    /// <summary>✕ im Overlay: aus.</summary>
    public void HideOverlay() => SelectedOverlayMode = OverlayModes.First(m => m.Code == "off");

    [RelayCommand]
    private void AddCustom()
    {
        if (int.TryParse(NewMinutes, out var minutes) && minutes > 0 && !string.IsNullOrWhiteSpace(NewName))
        {
            timers.AddCustom(NewName, minutes);
            NewName = "";
            NewMinutes = "";
        }
    }

    [RelayCommand]
    private void SaveReminder()
    {
        if (int.TryParse(ReminderMinutes, out var m) && m >= 0)
        {
            timers.Settings.ReminderMinutes = m;
            timers.Save();
        }
    }

    public void UpdateSchedule(ScheduleEntry entry, bool enabled, bool reminder) => timers.SetSchedule(entry, enabled, reminder);

    public void SetRespawn(string boss, int minutes) => timers.SetBossRespawn(boss, minutes);
    public void Ignore(string boss) => timers.IgnoreBoss(boss);
    public void StartCustom(string name) => timers.StartCustom(name);

    public void Remove(TimerKind kind, string name)
    {
        timers.Remove(kind, name);
        if (kind == TimerKind.Schedule) ReloadSchedules();
    }

    public void SetOverlay(TimerItem item, bool show)
    {
        timers.SetOverlayFlag(item.Kind, item.Name, show);
        ReloadSchedules();
    }
}
