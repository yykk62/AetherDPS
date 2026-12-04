using System.Collections.ObjectModel;
using AetherDPS.Engine;
using AetherDPS.Engine.Replay;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AetherDPS.App.ViewModels;

/// <summary>Ein gespeicherter Dungeon-Besuch in der Liste; je Boss ein Punkt (grün besiegt, rot nicht).</summary>
public sealed partial class ReplayFileRow : ObservableObject
{
    public required string File { get; init; }
    public required string Title { get; init; }
    public required string Meta { get; init; }
    public IReadOnlyList<bool> Bosses { get; init; } = [];
    [ObservableProperty] private bool isSelected;
}

/// <summary>Ein Versuch an einem Boss (Kill oder Wipe) zum Auswählen; <see cref="Number"/> zählt je Boss.</summary>
public sealed partial class ReplayAttemptRow : ObservableObject
{
    public required ReplayAttempt Attempt { get; init; }
    public required string Number { get; init; }
    public required string Tip { get; init; }
    public bool Kill => Attempt.Kill;
    [ObservableProperty] private bool isSelected;
}

/// <summary>
/// Ein Boss des gewählten Dungeon-Besuchs als Karte über der Ansicht: Wappen mit Anfangsbuchstabe, Rolle (Boss 1, 2 …
/// oder Endboss), Name und Ergebnis. Mehrere Versuche am selben Boss stehen als Nummern darunter.
/// </summary>
public sealed partial class ReplayBossCard : ObservableObject
{
    public required string Name { get; init; }
    /// <summary>Kurzname für die Karte (letztes Wort: „Bakarma“), der volle Name steht im Tooltip.</summary>
    public required string Short { get; init; }
    public required string Role { get; init; }
    public required string Initial { get; init; }
    public required Avalonia.Media.IBrush Brush { get; init; }
    public required string Result { get; init; }
    public required bool Kill { get; init; }
    public required bool IsFinal { get; init; }
    public required IReadOnlyList<ReplayAttemptRow> Tries { get; init; }
    public bool HasTries => Tries.Count > 1;
    /// <summary>Beim Klick auf die Karte: der Kill, sonst der letzte Versuch.</summary>
    public ReplayAttemptRow Main => Tries.LastOrDefault(t => t.Kill) ?? Tries[^1];
    [ObservableProperty] private bool isSelected;
}

/// <summary>Zeile der Spieler-Tabelle im Versuch.</summary>
public sealed record ReplayPlayerLine(string Name, Avalonia.Media.IBrush Brush, bool IsUser, string Dps, string Taken, string Aoe, string Stagger, string Deaths)
{
    /// <summary>„ab 2:10“, wenn jemand erst später zum Boss kam (Läufer), sonst leer.</summary>
    public string Joined { get; init; } = "";
    public string JoinedTip { get; init; } = "";
    public bool IsLate => Joined.Length > 0;
}

/// <summary>Ereignis in der Liste (Tod, Stagger, Flächenschaden, Wipe-Mechanik) – Klick springt hin.</summary>
public sealed record ReplayEventLine(int Ms, string Time, string Text, string Kind);

/// <summary>Boss-Fähigkeit in der Leiste über der Zeitleiste: Farbe wie auf der Karte, Name, wie oft, was sie tut.</summary>
public sealed record ReplayAbilityChip(string Name, Avalonia.Media.IBrush Brush, string Count, string Tip, bool IsWipe);

/// <summary>
/// Kämpfe → Replays: gespeicherte Dungeon-Besuche (<see cref="ReplayRecorder"/>), je Versuch die Ansicht von oben
/// mit Zeitleiste und eine kurze Auswertung (<see cref="ReplayAnalysis"/>). Alles lokal.
/// </summary>
public sealed partial class ReplayViewModel : ObservableObject
{
    private readonly string folder;
    private readonly DispatcherTimer timer;
    private DateTime lastTick;

    public ObservableCollection<ReplayFileRow> Files { get; } = [];
    public ObservableCollection<ReplayAttemptRow> Attempts { get; } = [];
    public ObservableCollection<ReplayBossCard> Bosses { get; } = [];
    public ObservableCollection<ReplayPlayerLine> PlayerLines { get; } = [];
    public ObservableCollection<ReplayEventLine> Events { get; } = [];
    public ObservableCollection<ReplayAbilityChip> AbilityChips { get; } = [];

    [ObservableProperty] private FightReplay? replay;
    [ObservableProperty] private ReplayAttempt? attempt;
    [ObservableProperty] private AttemptAnalysis? analysis;
    [ObservableProperty] private double timeMs;
    [ObservableProperty] private bool isPlaying;
    [ObservableProperty] private int speed = 2;
    [ObservableProperty] private string timeText = "";
    [ObservableProperty] private string verdict = "";
    [ObservableProperty] private string summary = "";
    /// <summary>Warum der Wipe passiert ist (leer bei Kills oder wenn es unklar ist).</summary>
    [ObservableProperty] private string cause = "";
    [ObservableProperty] private bool hasCause;
    /// <summary>Hinweis, wenn du nicht beim Boss warst – dann fehlen Treffer des Bosses auf andere.</summary>
    [ObservableProperty] private string note = "";
    [ObservableProperty] private bool hasNote;
    [ObservableProperty] private bool hasAbilities;
    [ObservableProperty] private bool hasReplay;
    [ObservableProperty] private bool isEmpty = true;

    public string PlayText => Loc.T(IsPlaying ? "replay.pause" : "replay.play");
    public string SpeedText => $"{Speed}×";

    /// <summary>Nur in Vorschau-Builds (wie das Bot-Radar): Aufzeichnung und Ansicht.</summary>
    public bool Available { get; }

    public ReplayViewModel(ReplayRecorder recorder, MeterOptions options, Engine.Updates.UpdateService updates)
    {
        Available = updates.PreviewFeatures;
        recorder.Enabled = Available;
        folder = ReplayRecorder.Folder(options);
        recorder.Saved += _ => Dispatcher.UIThread.Post(() => LoadFiles());
        // dieser Konstruktor startet den Timer sofort – angehalten, bis „Abspielen“ gedrückt wird
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Render, (_, _) => Tick());
        timer.Stop();
        LoadFiles();
    }

    public void LoadFiles()
    {
        var selected = Files.FirstOrDefault(f => f.IsSelected)?.File;
        Files.Clear();
        if (Directory.Exists(folder))
            foreach (var file in Directory.EnumerateFiles(folder, "*.json").OrderByDescending(f => f))
            {
                var r = FightReplay.Load(file);
                if (r is null || r.Attempts.Count == 0) continue;
                Files.Add(new ReplayFileRow
                {
                    File = file,
                    Title = string.IsNullOrEmpty(r.Dungeon) ? Loc.T("replay.unknown_place", r.MapId) : r.Dungeon,
                    Meta = r.Start.ToString("dd.MM. HH:mm", Loc.Culture),
                    Bosses = r.Attempts.GroupBy(a => a.BossName).Select(g => g.Any(a => a.Kill)).ToList(),
                });
            }
        IsEmpty = Files.Count == 0;
        if (Files.FirstOrDefault(f => f.File == selected) is { } again) again.IsSelected = true;
        else if (Files.Count > 0 && Replay is null) Open(Files[0]);
    }

    [RelayCommand]
    private void Open(ReplayFileRow? row)
    {
        if (row is null) return;
        foreach (var f in Files) f.IsSelected = f == row;
        var r = FightReplay.Load(row.File);
        if (r is null) return;
        Replay = r;
        HasReplay = true;
        Attempts.Clear();
        Bosses.Clear();
        // je Boss eine Karte, in der Reihenfolge des ersten Versuchs; der letzte ist der Endboss, wenn er das meiste Leben hat
        var groups = r.Attempts.GroupBy(a => a.BossName).ToList();
        long Hp(IGrouping<string, ReplayAttempt> g) => g.Max(a => ReplayRecorder.MaxHp(r, a.Boss));
        bool lastIsFinal = groups.Count > 1 && Hp(groups[^1]) >= groups.Max(Hp);
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            var tries = g.Select((a, n) => new ReplayAttemptRow
            {
                Attempt = a,
                Number = (n + 1).ToString(Loc.Culture),
                Tip = Loc.T(a.Kill ? "replay.kill_meta" : "replay.wipe_meta", Clock(a.EndMs - a.StartMs)),
            }).ToList();
            foreach (var t in tries) Attempts.Add(t);
            var kill = g.FirstOrDefault(a => a.Kill);
            string name = ReplayAnalysis.BossName(r, g.First());
            string shortName = name.Split(' ', '-').LastOrDefault(p => p.Length > 0) ?? name;
            bool final = lastIsFinal && i == groups.Count - 1;
            Bosses.Add(new ReplayBossCard
            {
                Name = name,
                Short = shortName,
                Role = final ? Loc.T("replay.role_final") : groups.Count > 1 ? Loc.T("replay.role_boss", i + 1) : Loc.T("replay.role_single"),
                Initial = shortName.Length > 0 ? char.ToUpper(shortName[0], Loc.Culture).ToString() : "?",
                Brush = BossBrush(i, final),
                Result = kill is null ? Loc.T("replay.boss_wipes", g.Count())
                    : g.Count() > 1 ? Loc.T("replay.boss_kill_after", tries.FindIndex(t => t.Attempt == kill) + 1, Clock(kill.EndMs - kill.StartMs))
                    : Loc.T("replay.boss_kill", Clock(kill.EndMs - kill.StartMs)),
                Kill = kill is not null,
                IsFinal = final,
                Tries = tries,
            });
        }
        // zuerst den letzten Wipe zeigen (darum geht es meistens), sonst den letzten Versuch
        SelectAttempt(Attempts.LastOrDefault(a => !a.Kill) ?? Attempts.LastOrDefault());
    }

    /// <summary>Wappenfarbe je Boss: Vorbosse kühl und unterscheidbar, der Endboss in tiefem Rot (Gold bleibt dir).</summary>
    private static Avalonia.Media.IBrush BossBrush(int index, bool final)
    {
        if (final) return new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(178, 58, 72));
        Avalonia.Media.Color[] colors =
        [
            Avalonia.Media.Color.FromRgb(62, 128, 194),   // Blau
            Avalonia.Media.Color.FromRgb(52, 156, 120),   // Jade
            Avalonia.Media.Color.FromRgb(132, 92, 204),   // Violett
            Avalonia.Media.Color.FromRgb(196, 96, 62),    // Glut
            Avalonia.Media.Color.FromRgb(184, 70, 130),   // Rose
        ];
        return new Avalonia.Media.SolidColorBrush(colors[index % colors.Length]);
    }

    [RelayCommand]
    private void SelectBoss(ReplayBossCard? card)
    {
        if (card is not null) SelectAttempt(card.Main);
    }

    [RelayCommand]
    private void SelectAttempt(ReplayAttemptRow? row)
    {
        if (row is null || Replay is null) return;
        foreach (var a in Attempts) a.IsSelected = a == row;
        foreach (var b in Bosses) b.IsSelected = b.Tries.Contains(row);
        IsPlaying = false;
        Attempt = row.Attempt;
        var an = ReplayAnalysis.Analyze(Replay, row.Attempt);
        Analysis = an;
        TimeMs = row.Attempt.StartMs;
        FillSummary(Replay, an);
    }

    private string Who(int id) => Replay?.Actor(id) is { } a ? (a.IsUser ? Loc.T("now.you") : a.Name) : $"#{id}";

    private void FillSummary(FightReplay r, AttemptAnalysis an)
    {
        var a = an.Attempt;
        string boss = ReplayAnalysis.BossName(r, a);
        Verdict = a.Kill ? Loc.T("replay.verdict_kill", boss, Clock(a.EndMs - a.StartMs))
            : double.IsNaN(an.BossHpEndPercent) ? Loc.T("replay.verdict_wipe_nohp", boss, Clock(a.EndMs - a.StartMs))
            : Loc.T("replay.verdict_wipe", boss, Clock(a.EndMs - a.StartMs), Math.Round(an.BossHpEndPercent));
        Summary = Loc.T("replay.summary", an.PartyDps.ToString("N0", Loc.Culture), an.Deaths.Count, an.Staggers.Count(s => s.Broken), an.Staggers.Count(s => !s.EndedByKill), an.Aoes.Count(e => !e.IsWipe));
        var failed = an.Staggers.LastOrDefault(s => s.Failed);
        Cause = a.Kill ? ""
            : an.Wipe is { } w && failed is not null && w.Ms >= failed.EndMs - 1_000 ? Loc.T("replay.cause_stagger", failed.Left * 100 / Math.Max(1, failed.Max), w.Label)
            : an.Wipe is { } w2 ? Loc.T("replay.cause_mechanic", w2.Label)
            : "";
        HasCause = Cause.Length > 0;
        Note = an.AwayAll ? Loc.T("replay.away_all")
            : an.Away.FirstOrDefault() is { } first && first.StartMs <= a.StartMs + 2_000 ? Loc.T("replay.away_until", Clock(first.EndMs - a.StartMs))
            : an.Away.Count > 0 ? Loc.T("replay.away_some", Clock(an.Away.Sum(s => s.EndMs - s.StartMs)))
            : "";
        HasNote = Note.Length > 0;

        AbilityChips.Clear();
        foreach (var ab in an.Abilities.Where(ab => ab.Kind != AbilityKind.Basic))
        {
            // wie oft gewirkt; ohne gemeldetes Wirken: wie oft sie traf
            var use = an.BossSkills.FirstOrDefault(k => k.Skill == ab.Skill);
            int count = use is { Casts: > 0 } ? use.Casts : Math.Max(an.Aoes.Count(e => e.Skill == ab.Skill), ab.Kind == AbilityKind.Single ? use?.Hits ?? 1 : 1);
            int most = use?.MaxTargets ?? 1;
            string tip = ab.Kind switch
            {
                AbilityKind.Wipe => Loc.T("replay.kind_wipe"),
                AbilityKind.Area => Loc.T("replay.kind_area", most),
                _ => Loc.T("replay.kind_single"),
            };
            AbilityChips.Add(new ReplayAbilityChip(ab.Name, Views.ReplayPalette.Brush(ab), $"{count}×", tip, ab.Kind == AbilityKind.Wipe));
        }
        HasAbilities = AbilityChips.Count > 0;

        PlayerLines.Clear();
        foreach (var p in an.Players)
        {
            var actor = r.Actor(p.Player);
            int share = an.Staggers.Sum(s => s.ByPlayer.GetValueOrDefault(p.Player));
            int total = Math.Max(1, an.Staggers.Sum(s => s.ByPlayer.Values.Sum()));
            PlayerLines.Add(new ReplayPlayerLine(Who(p.Player), ClassVisuals.Brush(actor?.ClassId ?? 0), actor?.IsUser == true,
                Services.Format.Compact(p.Dps), Services.Format.Compact(p.Taken), p.AoeHits.ToString(Loc.Culture),
                $"{share * 100 / total} %", p.Deaths > 0 ? p.Deaths.ToString(Loc.Culture) : "")
            {
                Joined = p.Late ? Loc.T("replay.joined", Clock(p.JoinedMs - a.StartMs)) : "",
                JoinedTip = p.Late ? Loc.T("replay.joined_tip", Clock(p.JoinedMs - a.StartMs)) : "",
            });
        }

        Events.Clear();
        var list = new List<ReplayEventLine>();
        // Tode durch die Wipe-Mechanik stehen schon in ihrer Zeile
        foreach (var d in an.Deaths.Where(d => an.Wipe is not { } w || !w.Dead.Contains(d.Player) || Math.Abs(d.Ms - w.Ms) > 2_000))
            list.Add(new(d.Ms, Clock(d.Ms - a.StartMs), Loc.T("replay.event_death", Who(d.Player), d.Label), "death"));
        foreach (var s in an.Staggers)
            list.Add(new(s.StartMs, Clock(s.StartMs - a.StartMs), s.Broken ? Loc.T("replay.event_stagger_ok", Clock(s.EndMs - s.StartMs))
                : s.EndedByKill ? Loc.T("replay.event_stagger_kill")
                : Loc.T("replay.event_stagger_fail", s.Left * 100 / Math.Max(1, s.Max)), s.Failed ? "fail" : "stagger"));
        // wer später dazukam (Läufer)
        foreach (var p in an.Players.Where(p => p.Late))
            list.Add(new(p.JoinedMs, Clock(p.JoinedMs - a.StartMs), Loc.T("replay.event_joined", Who(p.Player)), "stagger"));
        int alive = an.Players.Count;
        foreach (var e in an.Aoes)
        {
            string who = e.Targets.Count >= alive && alive > 2 ? Loc.T("replay.everyone", e.Targets.Count) : string.Join(", ", e.Targets.Select(Who));
            if (e.IsWipe)
            {
                if (e.CastMs < e.Ms - 500)
                    list.Add(new(e.CastMs, Clock(e.CastMs - a.StartMs), Loc.T("replay.event_wipe_cast", e.Label, Math.Round((e.Ms - e.CastMs) / 1000.0, 1)), "wipe"));
                list.Add(new(e.Ms, Clock(e.Ms - a.StartMs), Loc.T("replay.event_wipe", e.Label, who, e.Dead.Count), "wipe"));
            }
            else list.Add(new(e.Ms, Clock(e.Ms - a.StartMs), Loc.T("replay.event_aoe", e.Label, who), "aoe"));
        }
        foreach (var line in list.OrderBy(l => l.Ms)) Events.Add(line);
        UpdateTimeText();
    }

    [RelayCommand]
    private void Seek(object? ms)
    {
        if (Attempt is not { } a) return;
        double target = ms switch { int i => i, double d => d, ReplayEventLine e => e.Ms - 2_000, _ => TimeMs };
        TimeMs = Math.Clamp(target, a.StartMs, a.EndMs);
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (Attempt is not { } a) return;
        if (!IsPlaying && TimeMs >= a.EndMs - 100) TimeMs = a.StartMs;
        IsPlaying = !IsPlaying;
    }

    [RelayCommand]
    private void CycleSpeed() => Speed = Speed switch { 1 => 2, 2 => 4, 4 => 8, _ => 1 };

    partial void OnIsPlayingChanged(bool value)
    {
        OnPropertyChanged(nameof(PlayText));
        lastTick = DateTime.Now;
        if (value) timer.Start();
        else timer.Stop();
    }

    partial void OnSpeedChanged(int value) => OnPropertyChanged(nameof(SpeedText));
    partial void OnTimeMsChanged(double value) => UpdateTimeText();

    private void Tick()
    {
        if (!IsPlaying || Attempt is not { } a) return;
        var now = DateTime.Now;
        double step = (now - lastTick).TotalMilliseconds * Speed;
        lastTick = now;
        double next = TimeMs + step;
        if (next >= a.EndMs)
        {
            next = a.EndMs;
            IsPlaying = false;
        }
        TimeMs = next;
    }

    private void UpdateTimeText()
    {
        if (Attempt is not { } a) return;
        TimeText = $"{Clock((int)TimeMs - a.StartMs)} / {Clock(a.EndMs - a.StartMs)}";
    }

    private static string Clock(int ms) => TimeSpan.FromMilliseconds(Math.Max(0, ms)).ToString(@"m\:ss", Loc.Culture);
}

/// <summary>Ereignis-Art als Stilklasse: <c>Converter={x:Static vm:ReplayConv.Is}, ConverterParameter=death</c>.</summary>
public static class ReplayConv
{
    public static readonly Avalonia.Data.Converters.IValueConverter Is =
        new Avalonia.Data.Converters.FuncValueConverter<string?, string?, bool>((kind, wanted) => kind == wanted);
}
