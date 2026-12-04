using AetherDPS.App.Services;
using AetherDPS.Engine;

namespace AetherDPS.App.ViewModels;

/// <summary>Ein Boss im Lauf: ab wann, wie lange, Gruppen-DPS, gelegt oder nicht, Hinweis (Versuche, Erfassung), DPS je Spieler.</summary>
public sealed record BossLine(string Name, string From, string Duration, string GroupDps, bool Killed, string Note = "",
    IReadOnlyList<BossPlayerChip>? Players = null)
{
    public bool HasPlayers => Players is { Count: > 0 };
}

/// <summary>Ein Spieler an einem Boss: Klassenbild, Name, DPS (deine in Gold).</summary>
public sealed record BossPlayerChip(string Name, string Dps, bool IsUser, Avalonia.Media.Imaging.Bitmap? ClassIcon);

/// <summary>
/// Ein Lauf im Vergleich zu deinen früheren Läufen: DPS gegen alle Läufe derselben Kategorie (Expedition,
/// Transzendenz, täglicher Dungeon, Abyss), Zeit und Bestzeit nur gegen denselben Dungeon. Freie Welt,
/// unbekannte Instanzen (Quest-Dungeons) und alte Läufe ohne erkennbaren Dungeon werden nicht verglichen.
/// Gemeinsam für „Jetzt“ und „Kämpfe“, damit beide dieselben Worte und Formate benutzen.
/// </summary>
public sealed class RunComparison
{
    public RunKind Kind { get; }
    public bool Comparable { get; }
    /// <summary>„Expeditionen“, „Transzendenz“ … für Legende und Überschrift.</summary>
    public string KindText { get; }
    public ArchivedPlayer? User { get; }
    /// <summary>
    /// Verglichen wird die Boss-DPS (Schaden auf Bosse durch Bosskampfzeit), sobald es genug frühere Läufe mit
    /// Boss-DPS gibt; sonst wie früher die DPS über den ganzen Lauf (Läufe vor dem 19.10.2026 kennen keine Boss-DPS).
    /// </summary>
    public bool BossMetric { get; }
    /// <summary>Dein Wert in der gewählten Größe (Boss-DPS oder Lauf-DPS).</summary>
    public double UserDps { get; }
    public IReadOnlyList<double> DpsHistory { get; }
    public double DpsAverage { get; }
    public double DpsBest { get; }
    public IReadOnlyList<double> TimeHistory { get; }
    public double TimeAverage { get; }
    public double TimeBest { get; }
    public bool IsBestTime { get; }
    public int Rank { get; }
    public int PartySize { get; }
    public int BossCount { get; }
    public int BossesKilled { get; }
    public string Verdict { get; }

    public RunComparison(ArchivedRun run, IReadOnlyList<ArchivedRun> all)
    {
        Kind = RunCategory.Of(run);
        Comparable = RunCategory.IsComparable(Kind);
        KindText = Loc.T(RunCategory.Key(Kind));
        User = run.Players.FirstOrDefault(p => p.IsUser);

        var earlier = Comparable
            ? all.Where(r => r.Id != run.Id && r.StartedAt < run.StartedAt && RunCategory.Of(r) == Kind).ToList()
            : [];
        // DPS: alle Läufe derselben Kategorie (mehr Vergleichswerte); Zeit: nur derselbe Dungeon
        var bossHistory = earlier.Select(r => r.Players.FirstOrDefault(p => p.IsUser)?.BossDps).OfType<double>().ToList();
        var runHistory = earlier.Select(r => r.Players.FirstOrDefault(p => p.IsUser)?.Dps).OfType<double>().ToList();
        BossMetric = User?.BossDps is not null && (bossHistory.Count >= 2 || bossHistory.Count >= runHistory.Count);
        DpsHistory = BossMetric ? bossHistory : runHistory;
        UserDps = User is null ? double.NaN : BossMetric ? User.BossDps!.Value : User.Dps;
        DpsAverage = DpsHistory.Count > 0 ? DpsHistory.Average() : double.NaN;
        DpsBest = DpsHistory.Count > 0 ? DpsHistory.Max() : double.NaN;

        var bosses = Significant(run);
        BossCount = bosses.Count;
        BossesKilled = bosses.Count(b => b.Killed);
        var sameDungeon = earlier.Where(r => r.Name == run.Name && r.BossesKilled > 0 && r.BossesKilled == r.Bosses.Count).ToList();
        TimeHistory = sameDungeon.Select(r => r.DurationSeconds).ToList();
        TimeAverage = TimeHistory.Count > 0 ? TimeHistory.Average() : double.NaN;
        TimeBest = TimeHistory.Count > 0 ? TimeHistory.Min() : double.NaN;
        IsBestTime = TimeHistory.Count > 0 && BossCount > 0 && BossesKilled == BossCount && run.DurationSeconds < TimeBest;

        var ranked = run.Players.OrderByDescending(p => p.Damage).ToList();
        PartySize = ranked.Count;
        Rank = User is null ? 0 : ranked.IndexOf(User) + 1;

        var parts = new List<string>();
        if (TimeHistory.Count > 0)
            parts.Add(IsBestTime ? Loc.T("now.verdict_best")
                : Loc.T("now.verdict_behind", Dur(TimeSpan.FromSeconds(Math.Max(0, run.DurationSeconds - TimeBest)))));
        if (User is not null && double.IsFinite(DpsAverage) && DpsAverage > 0)
        {
            double diff = (UserDps / DpsAverage - 1) * 100;
            string key = BossMetric ? (diff >= 0 ? "now.verdict_boss_up" : "now.verdict_boss_down")
                : (diff >= 0 ? "now.verdict_dps_up" : "now.verdict_dps_down");
            parts.Add(Loc.T(key, Math.Abs(diff).ToString("0", Loc.Culture)));
        }
        Verdict = !Comparable ? Loc.T("now.verdict_not_comparable", KindText)
            : parts.Count > 0 ? string.Join(Loc.T("now.verdict_join"), parts)
            : Loc.T("now.verdict_first_in", KindText);
    }

    public bool HasHistory => User is not null && DpsHistory.Count > 0;

    /// <summary>Skala erst ab zwei früheren Läufen – mit einem einzigen ist „Strich = Schnitt = Bestwert“ nur verwirrend.</summary>
    public bool HasScale => User is not null && DpsHistory.Count >= 2;

    /// <summary>„Alle 3 Bosse gelegt.“ / „2 von 3 Bossen gelegt.“ / leer</summary>
    public string BossText => BossCount == 0 ? ""
        : BossesKilled == BossCount ? (BossCount == 1 ? Loc.T("now.boss_one") : Loc.T("now.bosses_all", BossCount))
        : Loc.T("now.bosses_some", BossesKilled, BossCount);

    public string RankText => Rank > 0 && PartySize > 1 ? Loc.T("now.rank", Rank, PartySize) : "";

    public static List<RunBoss> Significant(ArchivedRun run) => run.Bosses.Where(b => b.IsSignificant(run.TotalDamage)).ToList();

    /// <summary>Wert, den Liste und Messlatte für dich zeigen: Boss-DPS, wenn der Lauf sie kennt, sonst Lauf-DPS.</summary>
    public static double ShownDps(ArchivedPlayer p) => p.BossDps ?? p.Dps;

    /// <param name="withPlayers">DPS je Spieler unter jedem Boss (Kämpfe), auf „Jetzt“ ohne.</param>
    public static IEnumerable<BossLine> BossLines(ArchivedRun run, bool withPlayers = false) => Significant(run).Select(b =>
    {
        var notes = new List<string>();
        if (b.Attempts > 1) notes.Add(Loc.T("runs.attempts", b.Attempts));
        if (b.Coverage is double c && c < 99.5) notes.Add(Loc.T("fights.coverage", Math.Min(100, c).ToString("0", Loc.Culture)));
        List<BossPlayerChip>? chips = null;
        if (withPlayers && b.Players is { Count: > 0 })
        {
            var byId = run.Players.ToDictionary(p => p.PlayerId);
            chips = b.Players.Where(bp => byId.ContainsKey(bp.PlayerId))
                .OrderByDescending(bp => bp.Dps)
                .Select(bp =>
                {
                    var p = byId[bp.PlayerId];
                    string name = p.Name.StartsWith("Player_", StringComparison.Ordinal) ? Loc.T("player.unknown", p.PlayerId) : p.Name;
                    return new BossPlayerChip(name, Format.CompactFixed(bp.Dps) + "/s", p.IsUser, ClassVisuals.Icon(p.ClassId));
                }).ToList();
        }
        return new BossLine(b.Name, Loc.T("now.boss_from", RunArchive.Fmt(b.StartOffset)), Dur(b.Duration),
            Format.CompactFixed(b.GroupDps) + "/s", b.Killed, string.Join(Loc.T("now.verdict_join"), notes), chips);
    });

    /// <summary>Dauer mit Einheit, damit „18:18“ nicht wie eine Uhrzeit aussieht.</summary>
    public static string Dur(TimeSpan t) => Loc.T(t.TotalHours >= 1 ? "now.dur_hours" : "now.dur_minutes", RunArchive.Fmt(t));

    /// <summary>„Heute um 15:45 Uhr“, „Gestern um …“, sonst Datum.</summary>
    public static string When(DateTime at) => Loc.T("now.when", Day(at), at.ToString("HH:mm"));

    public static string Day(DateTime at) =>
        at.Date == DateTime.Today ? Loc.T("now.today") : at.Date == DateTime.Today.AddDays(-1) ? Loc.T("now.yesterday") : at.ToString("d", Loc.Culture);
}
