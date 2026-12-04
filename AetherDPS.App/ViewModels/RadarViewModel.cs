using System.Collections.ObjectModel;
using AetherDPS.Engine;
using AetherDPS.Engine.Radar;
using AetherDPS.Engine.Updates;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AetherDPS.App.ViewModels;

/// <summary>Eine Zeile der Rangliste.</summary>
public sealed partial class BotRadarRow : ObservableObject
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    [ObservableProperty] private int rank;
    [ObservableProperty] private int score;
    [ObservableProperty] private BotLevel level;
    [ObservableProperty] private string levelText = "";
    [ObservableProperty] private string meta = "";
    [ObservableProperty] private string stateText = "";
    [ObservableProperty] private string trendText = "";
    [ObservableProperty] private bool present;
    [ObservableProperty] private bool isSelected;
    /// <summary>„Gruppe aus 3 Spielern“ bzw. „mit Corvin unterwegs“, leer ohne Gruppe.</summary>
    [ObservableProperty] private string groupText = "";
    [ObservableProperty] private bool isBotGroup;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWatch), nameof(IsSuspicious), nameof(IsLikely), nameof(IsFlagged))]
    private int band;

    /// <summary>Fällt auf (ab „Beobachten“): nur dann Punktzahl und Einstufung in der Zeile.</summary>
    public bool IsFlagged => Band > 0;
    public bool IsWatch => Band == 1;
    public bool IsSuspicious => Band == 2;
    public bool IsLikely => Band == 3;
    public RadarEntry? Entry { get; set; }
}

/// <summary>Ein Merkmal in der Begründung: Name, was gesehen wurde, wie viel es zählt.</summary>
public sealed record BotSignalLine(string Label, string Detail, int Points, int Weight, double Fraction, bool Hit, bool HasData, bool Soft)
{
    public string PointsText => $"{Points}/{Weight}";
}

/// <summary>
/// Bot-Radar (nur Vorschau-Builds): Rangliste der Spieler in der Nähe nach <see cref="BotScore"/>, rechts die
/// Begründung und der Laufweg. Alles bleibt lokal; „Name kopieren“ hilft beim Melden im Spiel.
/// </summary>
public sealed partial class RadarViewModel : ObservableObject
{
    private readonly BotRadar radar;
    private readonly MeterSettings settings;
    private readonly Pets pets;
    private readonly Engine.Community.Armory armory;
    private DateTime lastRefresh;

    public ObservableCollection<BotRadarRow> Rows { get; } = [];
    /// <summary>Verhalten (Route, Wegpunkte, Anwesenheit, Skill-Folge) – das zählt für den Verdacht.</summary>
    public ObservableCollection<BotSignalLine> HardSignals { get; } = [];
    /// <summary>Hinweise (Name, Aussehen) – schwach, heben allein nie über „Beobachten“.</summary>
    public ObservableCollection<BotSignalLine> SoftSignals { get; } = [];

    /// <summary>Unauffällige ausgeklappt (sonst nur eine Zeile „N unauffällig“, solange es Auffällige gibt).</summary>
    [ObservableProperty] private bool showCalm;
    [ObservableProperty] private bool hasCalmToggle;
    [ObservableProperty] private string calmToggleText = "";

    /// <summary>Nur in Vorschau-Builds zu sehen (eigener Update-Kanal), nicht in veröffentlichten Versionen.</summary>
    public bool Available { get; }

    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private string statusText = "";
    [ObservableProperty] private string runButton = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(ShowListGrid))]
    private bool isEmpty = true;
    [ObservableProperty] private string notice = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private BotRadarRow? selected;

    [ObservableProperty] private string detailName = "";
    [ObservableProperty] private string detailMeta = "";
    [ObservableProperty] private string detailLevel = "";
    [ObservableProperty] private int detailScore;
    [ObservableProperty] private int detailBand;
    [ObservableProperty] private string detailSeen = "";
    [ObservableProperty] private string detailPathCaption = "";
    [ObservableProperty] private IReadOnlyList<RadarPoint>? detailPath;
    [ObservableProperty] private string? detailPathLabel;
    [ObservableProperty] private IReadOnlyList<IReadOnlyList<RadarPoint>>? detailPartnerPaths;
    [ObservableProperty] private IReadOnlyList<(float X, float Y)>? detailSharedSpots;
    /// <summary>Karte mit Kacheln, falls bekannt (Verteron, Altgard, Abyss) – sonst zeichnet der Laufweg auf dunklem Grund.</summary>
    [ObservableProperty] private PetMap? detailMap;
    [ObservableProperty] private Avalonia.Point? detailSelf;
    [ObservableProperty] private bool hasPartners;
    [ObservableProperty] private bool detailIsBotGroup;
    [ObservableProperty] private string detailGroupLabel = "";

    /// <summary>Gruppen-Partner des gewählten Spielers, zum Anklicken.</summary>
    public ObservableCollection<string> Partners { get; } = [];

    public bool HasSelection => Selected is not null;

    public RadarViewModel(BotRadar radar, MeterSettings settings, UpdateService updates, Pets pets, Engine.Community.Armory armory)
    {
        this.radar = radar;
        this.armory = armory;
        this.pets = pets;
        this.settings = settings;
        Available = updates.PreviewFeatures;
        radar.Enabled = Available && settings.BotRadar;
        isSurround = settings.RadarSurround;
        trailMinutes = settings.RadarTrailMinutes;
        trailCount = settings.RadarTrailCount;
        allNames = settings.RadarAllNames;
        IsRunning = radar.Enabled;
        UpdateStatus(0, 0);
    }

    /// <summary>Jede Sekunde vom Hauptfenster, solange das Radar zu sehen ist; rechnet höchstens alle 2 s neu.</summary>
    public void Refresh(bool force = false)
    {
        if (!force && DateTime.Now - lastRefresh < TimeSpan.FromSeconds(2)) return;
        lastRefresh = DateTime.Now;
        var all = radar.Snapshot();
        var now = radar.Now;
        int watched = all.Count(e => e.Verdict.Level >= BotLevel.Watch);
        int calm = all.Count - watched;
        // unauffällige Spieler zusammenklappen, solange es jemanden gibt, der auffällt
        var list = ShowCalm || watched == 0 ? all : all.Where(e => e.Verdict.Level >= BotLevel.Watch).ToList();
        HasCalmToggle = watched > 0 && calm > 0;
        CalmToggleText = Loc.T(ShowCalm ? "radar.calm_hide" : "radar.calm_show", calm);

        var keep = list.Select(e => BotRadar.KeyOf(e.Name, e.Server)).ToHashSet();
        for (int i = Rows.Count - 1; i >= 0; i--)
            if (!keep.Contains(Rows[i].Key)) Rows.RemoveAt(i);

        for (int i = 0; i < list.Count; i++)
        {
            var e = list[i];
            var key = BotRadar.KeyOf(e.Name, e.Server);
            var row = Rows.FirstOrDefault(r => r.Key == key);
            if (row is null)
            {
                row = new BotRadarRow { Key = key, Name = e.Name };
                Rows.Insert(Math.Min(i, Rows.Count), row);
            }
            else if (Rows.IndexOf(row) != i) Rows.Move(Rows.IndexOf(row), i);
            Fill(row, e, i + 1, now);
        }

        IsEmpty = all.Count == 0;
        FillSurround(all, now);
        int flagged = all.Count(e => e.Verdict.Level >= BotLevel.Suspicious);
        UpdateStatus(all.Count, flagged);
        if (Selected is { } gone && !Rows.Contains(gone)) SelectRow(null);
        if (Selected is null && Rows.Count > 0 && list[0].Verdict.Level >= BotLevel.Watch) SelectRow(Rows[0]);
        else if (Selected is { } s) ShowDetail(s);
    }

    private static void Fill(BotRadarRow row, RadarEntry e, int rank, DateTime now)
    {
        row.Entry = e;
        row.Rank = rank;
        row.Score = e.Verdict.Score;
        row.Level = e.Verdict.Level;
        row.Band = Band(e.Verdict.Level);
        row.LevelText = LevelText(e.Verdict.Level);
        row.Present = e.Present;
        row.Meta = Meta(e);
        row.StateText = e.Present ? Loc.T("radar.present_for", Ago(e.Streak)) : Loc.T("radar.gone_since", Ago(now - e.LastSeen));
        row.TrendText = e.Trend >= 5 ? $"+{e.Trend}" : e.Trend <= -5 ? e.Trend.ToString() : "";
        // Bot-Gruppe (gemeinsame feste Punkte) violett, „zusammen unterwegs“ gedämpft – Freunde sollen nicht nach Gruppe aussehen
        row.IsBotGroup = e.IsBotGroup;
        row.GroupText = e.Partners.Count == 0 ? ""
            : e.IsBotGroup ? Loc.T("radar.group_row", e.Partners.Count + 1)
            : Loc.T("radar.together_row", e.Partners[0]);
    }

    // Der Server wird nicht gezeigt: der Meter rät ihn nur und liegt oft daneben (siehe BotRadar.KeyOf)
    private static string Meta(RadarEntry e) => e.ClassId > 0 ? GameText.ClassName(e.ClassId, e.ClassName) : "";

    public static int Band(BotLevel level) => level switch
    {
        BotLevel.Watch => 1,
        BotLevel.Suspicious => 2,
        BotLevel.Likely => 3,
        _ => 0,
    };

    public static string LevelText(BotLevel level) => Loc.T(level switch
    {
        BotLevel.Collecting => "radar.level.collecting",
        BotLevel.Watch => "radar.level.watch",
        BotLevel.Suspicious => "radar.level.suspicious",
        BotLevel.Likely => "radar.level.likely",
        _ => "radar.level.normal",
    });

    private static string Ago(TimeSpan t) =>
        t.TotalHours >= 1 ? Loc.T("radar.hours", t.TotalHours.ToString("0.#", Loc.Culture)) : Loc.T("radar.minutes", Math.Max(1, (int)t.TotalMinutes));

    private void UpdateStatus(int players, int flagged)
    {
        RunButton = Loc.T(IsRunning ? "radar.pause" : "radar.start");
        StatusText = !IsRunning ? Loc.T("radar.paused")
            : players == 0 ? Loc.T("radar.status_empty")
            : Loc.T("radar.status", players, flagged);
    }

    /// <summary>Klick auf eine Zeile: wählen und das NCSOFT-Profil laden (nur auf Klick, nie bei der automatischen Auswahl).</summary>
    [RelayCommand]
    private void Select(BotRadarRow? row)
    {
        SelectRow(row);
        if (row is not null) LoadProfile(row.Name);
    }

    private void SelectRow(BotRadarRow? row)
    {
        if (Selected is { } old) old.IsSelected = false;
        Selected = row;
        if (row is null) return;
        row.IsSelected = true;
        ShowDetail(row);
    }

    private void ShowDetail(BotRadarRow row)
    {
        if (row.Entry is not { } e) return;
        DetailName = e.Name;
        DetailMeta = Meta(e);
        DetailLevel = LevelText(e.Verdict.Level);
        DetailScore = e.Verdict.Score;
        DetailBand = Band(e.Verdict.Level);
        // „heute“ nur, wenn es mehr sagt als die laufende Anwesenheit
        var today = (e.Today - e.Streak).TotalMinutes >= 10 ? Loc.T("radar.today", Ago(e.Today)) : "";
        DetailSeen = string.Join(" ", new[]
        {
            Loc.T("radar.seen", e.FirstSeen.ToString("HH:mm", Loc.Culture), Ago(e.Streak)),
            today,
        }.Where(s => s.Length > 0));
        DetailPath = e.Path;
        ShowsProfile = ProfileName == e.Name;
        DetailPartnerPaths = e.PartnerPaths;
        DetailSharedSpots = e.SharedSpotPoints;
        DetailMap = MapFor(e);
        DetailSelf = DetailMap is { } map && pets.Position is { } me && (me.MapId == map.MapId || me.MapId / 100 == map.MapId || me.MapId == 0)
            ? new Avalonia.Point(me.X, me.Y) : null;
        Partners.Clear();
        foreach (var name in e.Partners) Partners.Add(name);
        HasPartners = Partners.Count > 0;
        DetailIsBotGroup = e.IsBotGroup;
        DetailGroupLabel = Loc.T(e.IsBotGroup ? "radar.group_with" : "radar.together_with");
        var stops = e.Path.Where(p => p.Kind == RadarMove.Stop).ToList();
        int laps = Laps(stops);
        var caption = new List<string> { Loc.T("radar.path_caption", e.Path.Count, stops.Count) };
        DetailPathLabel = laps >= 3 ? Loc.T("radar.path_laps", laps) : null;
        if (laps >= 2) caption.Add(Loc.T("radar.path_rings"));
        if (e.PartnerPaths.Count > 0)
        {
            var who = string.Join(", ", e.Partners.Take(e.PartnerPaths.Count));
            caption.Add(Loc.T(e.IsBotGroup ? "radar.path_partners_same" : "radar.path_partners", who));
        }
        caption.Add(Loc.T("radar.path_zoom"));
        DetailPathCaption = string.Join(" ", caption);

        Fill(HardSignals, e.Verdict.Signals.Where(s => s.Hard), soft: false);
        Fill(SoftSignals, e.Verdict.Signals.Where(s => !s.Hard), soft: true);
    }

    private static void Fill(ObservableCollection<BotSignalLine> target, IEnumerable<BotSignal> signals, bool soft)
    {
        target.Clear();
        foreach (var s in signals)
            target.Add(new BotSignalLine(Loc.T("radar.signal." + s.Key), s.Detail, s.Points, s.Weight,
                s.Weight == 0 ? 0 : s.Points / (double)s.Weight, s.Strength >= 0.5, s.HasData, soft));
    }

    /// <summary>
    /// Karte des Spielers: die beim Erscheinen gemerkte (auch Ebenen wie 101001 von Verteron 1010); ohne die – Meter erst
    /// nach dem Einloggen gestartet – die Karte, auf der man selbst gerade ist, solange er in der Nähe ist.
    /// </summary>
    private PetMap? MapFor(RadarEntry e)
    {
        if (e.MapId > 0) return pets.Maps.FirstOrDefault(m => m.MapId != 0 && (e.MapId == m.MapId || e.MapId / 100 == m.MapId));
        return e.Present ? pets.CurrentMap : null;
    }

    /// <summary>Wie oft der Spieler am meistbesuchten Haltepunkt stand (auf 1 m genau) – bei einem Bot die Zahl der Runden.</summary>
    public static int Laps(IReadOnlyList<RadarPoint> stops)
    {
        int best = 0;
        float r2 = BotScore.SameSpot * BotScore.SameSpot;
        for (int i = 0; i < stops.Count; i += Math.Max(1, stops.Count / 60))
        {
            int n = 0;
            foreach (var o in stops)
            {
                float dx = o.X - stops[i].X, dy = o.Y - stops[i].Y;
                if (dx * dx + dy * dy < r2) n++;
            }
            best = Math.Max(best, n);
        }
        return best;
    }

    /// <summary>Klick auf einen Partner: zu ihm springen (klappt Unauffällige auf, falls er dort steht).</summary>
    [RelayCommand]
    private void SelectByName(string? name)
    {
        var row = Rows.FirstOrDefault(r => r.Name == name);
        if (row is null && !ShowCalm)
        {
            ShowCalm = true;
            Refresh(force: true);
            row = Rows.FirstOrDefault(r => r.Name == name);
        }
        if (row is not null) Select(row);
    }

    // ── Umgebung: du in der Mitte, alle in Reichweite ───────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsList), nameof(ShowEmpty), nameof(ShowListGrid))]
    private bool isSurround;
    public bool IsList => !IsSurround;
    /// <summary>Leer-Hinweis nur in der Liste – die Umgebung zeigt auch ohne Spieler die Karte um dich.</summary>
    public bool ShowEmpty => IsEmpty && IsList;
    public bool ShowListGrid => !IsEmpty && IsList;

    [ObservableProperty] private int trailMinutes;
    [ObservableProperty] private int trailCount;
    [ObservableProperty] private bool allNames;
    [ObservableProperty] private IReadOnlyList<Views.SurroundPlayer>? surroundPlayers;
    [ObservableProperty] private PetMap? surroundMap;
    [ObservableProperty] private Avalonia.Point? surroundCenter;
    [ObservableProperty] private bool surroundCenterIsSelf;
    [ObservableProperty] private double sightMeters = 100;
    [ObservableProperty] private string sightText = "";
    [ObservableProperty] private string surroundNote = "";
    [ObservableProperty] private string surroundCount = "";

    /// <summary>Auswahl für „Pfade“ und „von“ (Wert, Text) – die Zahlen bleiben in den Einstellungen.</summary>
    public IReadOnlyList<KeyValuePair<int, string>> TrailMinuteOptions { get; } =
        [new(0, Loc.T("radar.trail_off")), new(1, Loc.T("radar.minutes", 1)), new(5, Loc.T("radar.minutes", 5)), new(15, Loc.T("radar.minutes", 15))];
    public IReadOnlyList<KeyValuePair<int, string>> TrailCountOptions { get; } =
        [new(5, Loc.T("radar.trail_top", 5)), new(10, Loc.T("radar.trail_top", 10)), new(0, Loc.T("radar.trail_all"))];

    public KeyValuePair<int, string> SelectedTrailMinutes
    {
        get => TrailMinuteOptions.FirstOrDefault(o => o.Key == TrailMinutes, TrailMinuteOptions[2]);
        set { TrailMinutes = value.Key; settings.RadarTrailMinutes = value.Key; settings.Save(); Refresh(force: true); }
    }

    public KeyValuePair<int, string> SelectedTrailCount
    {
        get => TrailCountOptions.FirstOrDefault(o => o.Key == TrailCount, TrailCountOptions[1]);
        set { TrailCount = value.Key; settings.RadarTrailCount = value.Key; settings.Save(); Refresh(force: true); }
    }

    partial void OnAllNamesChanged(bool value)
    {
        settings.RadarAllNames = value;
        settings.Save();
        Refresh(force: true);
    }

    [RelayCommand]
    private void ShowList() => SetView(false);

    [RelayCommand]
    private void ShowSurround() => SetView(true);

    private void SetView(bool surround)
    {
        IsSurround = surround;
        settings.RadarSurround = surround;
        settings.Save();
        Refresh(force: true);
    }

    /// <summary>
    /// Im Fokus der Umgebung (per Klick auf einen Punkt): er wird hervorgehoben mit seinem ganzen Weg, alle anderen
    /// verblassen, unter Karte und Legende öffnet sich eine kurze Begründung. null = alle gleich.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFocus))]
    private string? focusName;
    public bool HasFocus => FocusName is not null && IsSurround;

    /// <summary>Die stärksten Merkmale des Spielers im Fokus (höchstens drei, nur die anschlagen).</summary>
    public ObservableCollection<BotSignalLine> FocusSignals { get; } = [];
    [ObservableProperty] private bool focusHasSignals;

    /// <summary>Klick auf einen Punkt in der Umgebung: hervorheben und unten die Begründung zeigen, auf der Karte bleiben.</summary>
    [RelayCommand]
    private void PickFromMap(string? name)
    {
        if (name is null)
        {
            ClearFocus();
            return;
        }
        SelectByName(name);
        FocusName = Selected?.Name == name ? name : null;
        Refresh(force: true);
    }

    [RelayCommand]
    private void ClearFocus()
    {
        FocusName = null;
        Refresh(force: true);
    }

    /// <summary>„Ganze Begründung“: in die Liste mit dem Spieler im Fokus.</summary>
    [RelayCommand]
    private void OpenFocusInList()
    {
        var name = FocusName;
        FocusName = null;
        SetView(false);
        SelectByName(name);
    }

    partial void OnIsSurroundChanged(bool value) => OnPropertyChanged(nameof(HasFocus));

    private void FillSurround(IReadOnlyList<RadarEntry> all, DateTime now)
    {
        var present = all.Where(e => e.Present && e.Path.Count > 0).ToList();
        var me = radar.SelfPosition;
        SurroundCenterIsSelf = me is not null;
        SurroundCenter = me is { } self ? new Avalonia.Point(self.X, self.Y)
            : present.Count > 0 ? new Avalonia.Point(present.Average(e => e.Path[^1].X), present.Average(e => e.Path[^1].Y)) : null;
        SurroundMap = pets.CurrentMap;
        SurroundNote = me is null ? Loc.T("radar.self_unknown") : "";
        if (radar.SightRadius is { } sight)
        {
            SightMeters = Math.Max(30, sight.Meters);
            SightText = Loc.T("radar.sight", Math.Round(sight.Meters));
        }
        else
        {
            SightMeters = 100;
            SightText = Loc.T("radar.sight_unknown");
        }

        // im Fokus zeigt die Plakette, wen man ansieht und wie man herauskommt
        SurroundCount = FocusName is { } focusing ? Loc.T("radar.focus_badge", focusing)
            : Loc.T("radar.in_sight", present.Count, present.Count(e => e.Verdict.Level >= BotLevel.Suspicious));

        // Wege nur der auffälligsten N, nur der letzten Minuten
        long since = new DateTimeOffset(now.AddMinutes(-TrailMinutes)).ToUnixTimeMilliseconds();
        var withTrail = TrailMinutes <= 0 ? [] : present.OrderByDescending(e => e.Verdict.Score)
            .Take(TrailCount > 0 ? TrailCount : int.MaxValue).Select(e => e.Name).ToHashSet();
        // Fokus: verschwindet der Spieler aus der Sicht, bleibt die Leiste offen, sein Punkt fehlt dann einfach
        var focus = FocusName;
        var partners = focus is null ? [] : all.FirstOrDefault(e => e.Name == focus)?.Partners.ToHashSet() ?? [];
        SurroundPlayers = present.Select(e =>
        {
            int band = Band(e.Verdict.Level);
            bool focused = focus == e.Name;
            IReadOnlyList<RadarPoint> trail = focused ? e.Path                                   // im Fokus: der ganze Weg
                : focus is not null ? []                                                          // andere im Fokus-Modus: ohne Weg
                : withTrail.Contains(e.Name) ? e.Path.Where(p => p.Ms >= since).ToList() : [];
            var last = e.Path[^1];
            return new Views.SurroundPlayer(e.Name, trail, last.X, last.Y, band, e.IsBotGroup, focused,
                focus is null ? AllNames || band > 0 : focused || partners.Contains(e.Name),
                Dimmed: focus is not null && !focused, Partner: partners.Contains(e.Name));
        }).ToList();

        FocusSignals.Clear();
        if (focus is not null && all.FirstOrDefault(e => e.Name == focus) is { } f)
            foreach (var s in f.Verdict.Signals.Where(s => s.Points > 0).OrderByDescending(s => s.Points).Take(3))
                FocusSignals.Add(new BotSignalLine(Loc.T("radar.signal." + s.Key), s.Detail, s.Points, s.Weight,
                    s.Weight == 0 ? 0 : s.Points / (double)s.Weight, s.Strength >= 0.5, s.HasData, !s.Hard));
        FocusHasSignals = FocusSignals.Count > 0;
    }

    // ── NCSOFT-Profil (Porträt, Ausrüstung) des gewählten Spielers ───────────

    /// <summary>
    /// Für wen das Profil gilt bzw. geladen wird. Gefragt wird mit dem eigenen Server: in normalen Gebieten sind alle von
    /// dort, und den Server anderer rät der Meter nur (andere Nummern als NCSOFT). Nur auf Klick, wie im Profil-Reiter.
    /// </summary>
    [ObservableProperty] private string? profileName;
    [ObservableProperty] private Avalonia.Media.Imaging.Bitmap? profilePortrait;
    [ObservableProperty] private string profileHead = "";
    [ObservableProperty] private string profileCombat = "";
    [ObservableProperty] private string profileItemLevel = "";
    [ObservableProperty] private string profileStatus = "";
    [ObservableProperty] private bool hasProfile;
    /// <summary>Das geladene Profil gehört zum gerade gezeigten Spieler (sonst Knopf „Profil laden“).</summary>
    [ObservableProperty] private bool showsProfile;
    public ObservableCollection<GearRow> ProfileGear { get; } = [];
    private CancellationTokenSource? profileLoad;

    [RelayCommand]
    private void LoadSelectedProfile()
    {
        if (Selected is { } row) LoadProfile(row.Name);
    }

    private void LoadProfile(string name)
    {
        if (ProfileName == name && (HasProfile || profileLoad is { IsCancellationRequested: false }))
        {
            ShowsProfile = true;
            return;
        }
        profileLoad?.Cancel();
        var cts = profileLoad = new CancellationTokenSource();
        ProfileName = name;
        ShowsProfile = true;
        HasProfile = false;
        ProfilePortrait = null;
        ProfileHead = ProfileCombat = ProfileItemLevel = "";
        ProfileGear.Clear();
        if (Engine.Community.Armory.ServerId(settings.CharacterServer) is not int server)
        {
            ProfileStatus = Loc.T("radar.profile_no_server");
            return;
        }
        ProfileStatus = Loc.T("radar.profile_loading");
        _ = Task.Run(async () =>
        {
            Engine.Community.ArmoryProfile? profile = null;
            try { profile = await armory.LoadAsync(name, server, cts.Token); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { }
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested || ProfileName != name) return;
                ShowProfile(profile);
            });
        });
    }

    private void ShowProfile(Engine.Community.ArmoryProfile? p)
    {
        if (p is null)
        {
            ProfileStatus = Loc.T("radar.profile_missing");
            return;
        }
        ProfileStatus = "";
        HasProfile = true;
        ProfileHead = Loc.T("radar.profile_head", p.ClassName, p.Level);
        ProfileCombat = Loc.T("radar.profile_cp", p.CombatPower.ToString("N0", Loc.Culture));
        ProfileItemLevel = Loc.T("radar.profile_il", p.ItemLevel.ToString("N0", Loc.Culture));
        // Rüstung und Waffe zuerst, dann Schmuck – wie im Profil-Reiter
        foreach (var item in p.Equipment.OrderBy(i => Engine.Community.Armory.IsArmorSlot(i.Slot) ? 0 : 1))
            ProfileGear.Add(new GearRow(item));
        var portrait = p.Portrait;
        _ = Services.RemoteImages.GetAsync(portrait).ContinueWith(t =>
        {
            if (t.Result is { } bitmap)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (ProfileName == p.Name) ProfilePortrait = bitmap; });
        }, TaskScheduler.Default);
    }

    [RelayCommand]
    private void ToggleCalm()
    {
        ShowCalm = !ShowCalm;
        Refresh(force: true);
    }

    [RelayCommand]
    private void ToggleRunning()
    {
        IsRunning = !IsRunning;
        radar.Enabled = IsRunning;
        settings.BotRadar = IsRunning;
        settings.Save();
        UpdateStatus(Rows.Count, Rows.Count(r => r.Level >= BotLevel.Suspicious));
    }

    [RelayCommand]
    private async Task CopyNameAsync()
    {
        if (Selected is null) return;
        if (await CopyAsync(Selected.Name)) Notice = Loc.T("radar.copied", Selected.Name);
    }

    [RelayCommand]
    private async Task CopyFlaggedAsync()
    {
        var names = Rows.Where(r => r.Level >= BotLevel.Suspicious).Select(r => r.Name).ToList();
        if (names.Count == 0) return;
        if (await CopyAsync(string.Join(Environment.NewLine, names))) Notice = Loc.T("radar.copied_all", names.Count);
    }

    private static async Task<bool> CopyAsync(string text)
    {
        var clipboard = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
            ? (d.Windows.FirstOrDefault(w => w.IsActive) ?? d.MainWindow)?.Clipboard : null;
        if (clipboard is null) return false;
        await clipboard.SetTextAsync(text);
        return true;
    }
}

/// <summary>Einstufung (0 unauffällig, 1 beobachten, 2 auffällig, 3 sehr auffällig) für Stilklassen.</summary>
public static class RadarConv
{
    public static readonly Avalonia.Data.Converters.IValueConverter IsWatch =
        new Avalonia.Data.Converters.FuncValueConverter<int, bool>(b => b == 1);
    public static readonly Avalonia.Data.Converters.IValueConverter IsSuspicious =
        new Avalonia.Data.Converters.FuncValueConverter<int, bool>(b => b == 2);
    public static readonly Avalonia.Data.Converters.IValueConverter IsLikely =
        new Avalonia.Data.Converters.FuncValueConverter<int, bool>(b => b == 3);
    public static readonly Avalonia.Data.Converters.IValueConverter IsBad =
        new Avalonia.Data.Converters.FuncValueConverter<int, bool>(b => b >= 2);

    /// <summary>Bot-Gruppe violett (Accent.Phase), „zusammen unterwegs“ gedämpft (Text.Muted).</summary>
    public static readonly Avalonia.Data.Converters.IValueConverter GroupBrush =
        new Avalonia.Data.Converters.FuncValueConverter<bool, Avalonia.Media.IBrush?>(bot => AetherDPS.App.Services.TokenBrush.Get(bot ? "Accent.Phase" : "Text.Muted"));
}
