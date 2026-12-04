namespace AetherDPS.Engine.Replay;

/// <summary>Was eine Boss-Fähigkeit tut, erkannt aus dem Verlauf (die Spieldaten nennen Boss-Skills nur „Angriff“).</summary>
public enum AbilityKind
{
    /// <summary>Normaler Angriff (Skill 0).</summary>
    Basic,
    /// <summary>Trifft immer nur einen Spieler.</summary>
    Single,
    /// <summary>Trifft mehrere Spieler fast gleichzeitig.</summary>
    Area,
    /// <summary>Kommt nach einem verfehlten Stagger und trifft (fast) alle hart – die Wipe-Mechanik.</summary>
    Wipe,
}

/// <summary>Eine Boss-Fähigkeit mit Namen nach ihrem Verhalten; <see cref="Number"/> zählt je Art (für Farbe und Namen).</summary>
public sealed record BossAbility(int Skill, string Name, AbilityKind Kind, int Number);

/// <summary>Eine Boss-Fähigkeit im Versuch: wie oft, wie viele getroffen, wie viel Schaden.</summary>
public sealed record BossSkillUse(int Skill, string Label, int Casts, int Hits, int Targets, int MaxTargets, long Damage);

/// <summary>
/// Flächenschaden oder Wipe-Mechanik: dieselbe Boss-Fähigkeit trifft mehrere Spieler fast gleichzeitig. Ort und Radius
/// umfassen die Getroffenen (bei der Wipe-Mechanik um den Boss, groß genug für alle). <see cref="CastMs"/> ist der Moment,
/// in dem der Boss sie gewirkt hat (bei Wipe-Mechaniken Sekunden vorher), <see cref="Killed"/> wer daran starb.
/// </summary>
public sealed record AoeEvent(int Ms, int Skill, string Label, IReadOnlyList<int> Targets, long Damage, float X, float Y,
    float Radius = 0, AbilityKind Kind = AbilityKind.Area, int CastMs = 0, IReadOnlyList<int>? Killed = null)
{
    public bool IsWipe => Kind == AbilityKind.Wipe;
    public IReadOnlyList<int> Dead => Killed ?? [];
}

/// <summary>Ein Tod: woran (letzter Treffer) und wie viel in den 5 s davor.</summary>
public sealed record DeathInfo(int Ms, int Player, int Skill, string Label, long KillingBlow, long Last5s, int Hits5s);

/// <summary>
/// Ein Spieler im Versuch. <see cref="JoinedMs"/>: ab wann er beim Boss war (wer die Karte abläuft, kommt später dazu);
/// <see cref="ActiveMs"/>: Zeit beim Boss und am Leben, Grundlage der DPS.
/// </summary>
public sealed record PlayerResult(int Player, long Dealt, double Dps, long Taken, int Deaths, int AoeHits, int ActiveMs, int JoinedMs = 0)
{
    /// <summary>Kam erst deutlich nach Kampfbeginn dazu (z. B. als Läufer, der die Teleporter aktiviert).</summary>
    public bool Late { get; init; }
}

/// <summary>Zeitraum, in dem du weit weg vom Boss warst – dann meldet das Spiel Treffer des Bosses auf andere nicht.</summary>
public sealed record AwaySpan(int StartMs, int EndMs);

/// <summary>
/// Stagger-Phase: angekündigt bis gebrochen oder abgelaufen; wie viel der Leiste übrig blieb (0 = gebrochen) und wer
/// wie viel abgebaut hat (Abnahme der Leiste, dem Treffer im selben Moment zugeordnet wie im <see cref="StaggerTracker"/>).
/// </summary>
public sealed record StaggerWindow(int StartMs, int EndMs, bool Broken, int Max, int Left, IReadOnlyDictionary<int, int> ByPlayer)
{
    /// <summary>Lief noch, als der Boss starb – weder gebrochen noch verfehlt.</summary>
    public bool EndedByKill { get; init; }

    /// <summary>Verfehlt: abgelaufen, ohne dass die Leiste brach (und nicht vom Kill abgeschnitten).</summary>
    public bool Failed => !Broken && !EndedByKill;
}

public sealed record AttemptAnalysis(
    ReplayAttempt Attempt, double BossHpEndPercent, long PartyDamage, double PartyDps,
    IReadOnlyList<PlayerResult> Players, IReadOnlyList<BossSkillUse> BossSkills, IReadOnlyList<AoeEvent> Aoes,
    IReadOnlyList<DeathInfo> Deaths, IReadOnlyList<StaggerWindow> Staggers)
{
    /// <summary>Die Boss-Fähigkeiten, die in diesem Versuch Spieler trafen (Wipe zuerst, dann Flächen, dann Einzelne).</summary>
    public IReadOnlyList<BossAbility> Abilities { get; init; } = [];

    /// <summary>Die Wipe-Mechanik, falls sie in diesem Versuch kam.</summary>
    public AoeEvent? Wipe => Aoes.FirstOrDefault(e => e.IsWipe);

    /// <summary>
    /// Wann du weit weg vom Boss warst. Schaden der Gruppe am Boss und der Stagger kommen trotzdem an, Treffer des
    /// Bosses auf andere aber nur aus der Nähe – in diesen Zeiten fehlen sie.
    /// </summary>
    public IReadOnlyList<AwaySpan> Away { get; init; } = [];

    /// <summary>Du warst im ganzen Versuch nicht beim Boss.</summary>
    public bool AwayAll => Away.Count == 1 && Away[0].StartMs <= Attempt.StartMs + 2_000 && Away[0].EndMs >= Attempt.EndMs - 2_000;
}

/// <summary>
/// Auswertung eines Versuchs aus dem Replay. „Boss-Seite“ ist alles, was kein Spieler ist und Spieler trifft – der Boss
/// selbst und seine Fähigkeits-Objekte (in Draupnir kam der tödliche Flächenschaden von einer eigenen Einheit).
/// </summary>
public static class ReplayAnalysis
{
    /// <summary>Treffer derselben Boss-Fähigkeit innerhalb dieser Zeit gelten als ein Flächenschaden.</summary>
    public const int AoeWindowMs = 700;

    /// <summary>So lange nach dem Ende eines verfehlten Staggers kann die Wipe-Mechanik einschlagen.</summary>
    public const int WipeAfterStaggerMs = 8_000;

    /// <summary>
    /// So weit (Weltkoordinaten, 100 = 1 m) meldet das Spiel Treffer von Mobs auf andere Spieler. Gemessen in Draupnir:
    /// 95 % der Treffer auf Mitspieler kamen aus höchstens 40–65 m, kaum einer aus mehr als 80 m. Schaden der Gruppe am
    /// Boss kommt dagegen aus der ganzen Instanz (über 250 m).
    /// </summary>
    public const float SightRange = 7_000;

    /// <summary>
    /// Wer weiter als das vom Boss steht, kämpft nicht gegen ihn: Treffer auf ihn sind Trash unterwegs (der Läufer, der die
    /// Teleporter aktiviert). Gemessen: Treffer der Boss-Seite kamen bis 77 m vom Boss, Trash auf den Läufer ab 105 m.
    /// </summary>
    public const float FightRange = 9_000;

    /// <summary>Wer mehr als ein Viertel der Kampfzeit (mindestens so viel) nach Beginn dazukommt, gilt als „kam später“.</summary>
    public const int LateMs = 5_000;

    public static AttemptAnalysis Analyze(FightReplay r, ReplayAttempt a)
    {
        var players = r.Players.Select(p => p.Id).ToHashSet();
        bool In(int ms) => ms >= a.StartMs && ms <= a.EndMs + 1_500;
        var abilities = Abilities(r, a.BossName);
        string Name(int code) => abilities.TryGetValue(code, out var ab) ? ab.Name : code.ToString();
        AbilityKind Kind(int code) => abilities.TryGetValue(code, out var ab) ? ab.Kind : AbilityKind.Single;

        var bossSide = BossSide(r, players).Where(h => In(h.Ms) && !FarFromBoss(r, a, h.Target, h.Ms)).ToList();
        var dealt = r.Hits.Where(h => In(h.Ms) && players.Contains(h.Actor) && h.Target == a.Boss).ToList();
        var bossCasts = r.Casts.Where(c => In(c.Ms) && (c.Actor == a.Boss || bossSide.Any(h => h.Actor == c.Actor))).ToList();
        var playerDeaths = r.Deaths.Where(d => players.Contains(d.Actor) && In(d.Ms)).ToList();

        // Flächenschaden: gleiche Fähigkeit, mehrere Ziele, kurz hintereinander (Wipe-Mechanik: bis 1,5 s)
        var aoes = new List<AoeEvent>();
        foreach (var bySkill in bossSide.Where(h => h.Skill != 0).GroupBy(h => h.Skill))
        {
            var kind = Kind(bySkill.Key);
            int window = kind == AbilityKind.Wipe ? 1_500 : AoeWindowMs;
            foreach (var burst in Bursts(bySkill.ToList(), window))
            {
                var targets = burst.Select(h => h.Target).Distinct().ToList();
                if (targets.Count < 2 && kind != AbilityKind.Wipe) continue;
                int ms = burst[0].Ms;
                var killed = targets.Where(t => playerDeaths.Any(d => d.Actor == t && d.Ms >= ms && d.Ms <= burst[^1].Ms + 1_500)).ToList();
                int cast = r.Casts.Where(c => c.Skill == bySkill.Key && c.Ms <= ms && c.Ms >= ms - (kind == AbilityKind.Wipe ? 6_000 : 3_000))
                    .Select(c => c.Ms).DefaultIfEmpty(ms).Max();
                var spots = targets.Select(t => PlayerAt(r, a, t, ms)).Where(p => p is not null).Select(p => p!.Value).ToList();
                float x, y, radius;
                if (kind == AbilityKind.Wipe && BossAt(r, a, cast) is { } boss)
                {
                    // um den Boss, so groß, dass alle Lebenden darin stehen
                    (x, y) = (boss.X, boss.Y);
                    // alle beim Wirken und die Getroffenen beim Einschlag
                    var everyone = r.Players.Where(p => players.Contains(p.Id) && bossSide.Any(h => h.Target == p.Id) || targets.Contains(p.Id))
                        .Select(p => PlayerAt(r, a, p.Id, cast)).Concat(targets.Select(id => PlayerAt(r, a, id, ms)))
                        .Where(p => p is not null).Select(p => p!.Value);
                    float bx = x, by = y;
                    radius = Math.Max(1_500, everyone.Select(p => Dist(p.X, p.Y, bx, by)).DefaultIfEmpty(0).Max() + 300);
                }
                else if (spots.Count > 0)
                {
                    x = spots.Average(p => p.X);
                    y = spots.Average(p => p.Y);
                    float cx = x, cy = y;
                    radius = Math.Max(300, spots.Max(p => Dist(p.X, p.Y, cx, cy)) + 200);
                }
                else (x, y, radius) = (float.NaN, float.NaN, 0);
                aoes.Add(new AoeEvent(ms, bySkill.Key, Name(bySkill.Key), targets, burst.Sum(h => h.Damage), x, y, radius, kind, cast, killed));
            }
        }
        aoes.Sort((p, q) => p.Ms.CompareTo(q.Ms));

        var deaths = playerDeaths.Select(d =>
        {
            var before = bossSide.Where(h => h.Target == d.Actor && h.Ms <= d.Ms && h.Ms >= d.Ms - 5_000).ToList();
            var blow = before.LastOrDefault();
            return new DeathInfo(d.Ms, d.Actor, blow.Skill, before.Count > 0 ? Name(blow.Skill) : "?", blow.Damage, before.Sum(h => h.Damage), before.Count);
        }).ToList();

        int length = Math.Max(1, a.EndMs - a.StartMs);
        var results = r.Players.Select(p =>
        {
            long done = dealt.Where(h => h.Actor == p.Id).Sum(h => h.Damage);
            var (joined, active) = Presence(r, a, p.Id, dealt, bossSide, deaths);
            bool late = joined - a.StartMs > Math.Max(LateMs, length / 4);
            return new PlayerResult(p.Id, done, done / (Math.Max(1_000, active) / 1000.0), bossSide.Where(h => h.Target == p.Id).Sum(h => h.Damage),
                deaths.Count(d => d.Player == p.Id), aoes.Count(e => e.Targets.Contains(p.Id)), active, joined) { Late = late };
        }).Where(p => p.Dealt > 0 || p.Taken > 0).OrderByDescending(p => p.Dealt).ToList();

        var skills = bossSide.GroupBy(h => h.Skill).Select(g => new BossSkillUse(g.Key, Name(g.Key),
                bossCasts.Count(c => c.Skill == g.Key), g.Count(), g.Select(h => h.Target).Distinct().Count(),
                aoes.Where(e => e.Skill == g.Key).Select(e => e.Targets.Count).DefaultIfEmpty(1).Max(), g.Sum(h => h.Damage)))
            .OrderByDescending(s => s.Damage).ToList();

        var staggers = Staggers(r, a, players);
        long maxHp = ReplayRecorder.MaxHp(r, a.Boss);
        double hpEnd = a.Kill ? 0 : r.HpAt(a.Boss, a.EndMs) is long hp && maxHp > 0 ? hp * 100.0 / maxHp : double.NaN;
        long party = dealt.Sum(h => h.Damage);
        var used = bossSide.Select(h => h.Skill).Distinct().Where(abilities.ContainsKey).Select(c => abilities[c])
            .OrderByDescending(ab => ab.Kind).ThenBy(ab => ab.Number).ToList();
        return new AttemptAnalysis(a, hpEnd, party, party / (length / 1000.0), results, skills, aoes, deaths, staggers)
        {
            Abilities = used,
            Away = r.Actors.FirstOrDefault(x => x.IsUser) is { } me ? AwaySpans(r, a, me.Id) : [],
        };
    }

    /// <summary>Name des Bosses in der eingestellten Sprache (aus dem NPC-Code), sonst wie aufgezeichnet.</summary>
    public static string BossName(FightReplay r, ReplayAttempt a) =>
        r.Actor(a.Boss) is { MobCode: > 0 } boss && GameText.NpcName(boss.MobCode) is { Length: > 0 } name ? name : a.BossName;

    /// <summary>Weiter als <see cref="FightRange"/> vom Boss (nur wenn beide Positionen bekannt sind).</summary>
    private static bool FarFromBoss(FightReplay r, ReplayAttempt a, int player, int ms) =>
        DistanceToBoss(r, a, player, ms) is { } d && d > FightRange;

    private static float? DistanceToBoss(FightReplay r, ReplayAttempt a, int player, int ms) =>
        BossAt(r, a, ms) is { Guessed: false } b && PlayerAt(r, a, player, ms) is { } p ? Dist(p.X, p.Y, b.X, b.Y) : null;

    /// <summary>
    /// Ab wann ein Spieler beim Boss war (erster Treffer auf ihn, erster Treffer der Boss-Seite auf ihn oder erste
    /// Position in Sichtweite) und wie lange er dort lebte – Tote zählen bis zu ihrer nächsten Aktion nicht mit.
    /// </summary>
    private static (int Joined, int Active) Presence(FightReplay r, ReplayAttempt a, int id, List<ReplayHit> dealt, List<ReplayHit> bossSide, List<DeathInfo> deaths)
    {
        int joined = a.EndMs;
        foreach (var h in dealt)
            if (h.Actor == id) { joined = Math.Min(joined, h.Ms); break; }
        foreach (var h in bossSide)
            if (h.Target == id) { joined = Math.Min(joined, h.Ms); break; }
        for (int ms = a.StartMs; ms < joined; ms += 1_000)
            if (DistanceToBoss(r, a, id, ms) is { } d && d <= SightRange) { joined = ms; break; }
        // die ersten Sekunden zählen nicht als „später“: der Kampf beginnt mit dem ersten Treffer irgendeines Spielers
        if (joined - a.StartMs < 3_000) joined = a.StartMs;

        int active = a.EndMs - joined;
        foreach (var d in deaths.Where(d => d.Player == id && d.Ms >= joined))
        {
            // tot bis zur nächsten eigenen Aktion (wiederbelebt), sonst bis zum Ende
            int back = r.Casts.Where(c => c.Actor == id && c.Ms > d.Ms).Select(c => c.Ms)
                .Concat(dealt.Where(h => h.Actor == id && h.Ms > d.Ms).Select(h => h.Ms)).DefaultIfEmpty(a.EndMs).Min();
            active -= Math.Min(back, a.EndMs) - d.Ms;
        }
        return (joined, Math.Max(0, active));
    }

    /// <summary>Zeiträume (ab 5 s), in denen du weiter als <see cref="SightRange"/> vom Boss warst.</summary>
    public static List<AwaySpan> AwaySpans(FightReplay r, ReplayAttempt a, int me)
    {
        var spans = new List<AwaySpan>();
        int? from = null;
        for (int ms = a.StartMs; ms <= a.EndMs; ms += 1_000)
        {
            bool away = DistanceToBoss(r, a, me, ms) is { } d && d > SightRange;
            if (away) from ??= ms;
            else if (from is { } f)
            {
                if (ms - f >= 5_000) spans.Add(new AwaySpan(f, ms));
                from = null;
            }
        }
        if (from is { } open && a.EndMs - open >= 5_000) spans.Add(new AwaySpan(open, a.EndMs));
        return spans;
    }

    /// <summary>
    /// Wo der Boss steht. Der Spieler meldet ihn erst, wenn er sich bewegt; bis dahin steht er dort, wo er
    /// später losläuft (erste bekannte Stelle im Versuch). Ganz ohne Position: in der Mitte der Gruppe (<c>Guessed</c>).
    /// </summary>
    public static (float X, float Y, bool Guessed)? BossAt(FightReplay r, ReplayAttempt a, int ms)
    {
        if (r.PositionAt(a.Boss, ms, 60_000) is { } known) return (known.X, known.Y, false);
        if (r.TrackBetween(a.Boss, ms, a.EndMs).FirstOrDefault() is { Ms: > 0 } next) return (next.X, next.Y, false);
        if (r.TrackBetween(a.Boss, 0, ms).LastOrDefault() is { Ms: > 0 } before) return (before.X, before.Y, false);
        var group = r.Players.Select(p => PlayerAt(r, a, p.Id, ms)).Where(p => p is not null).Select(p => p!.Value).ToList();
        return group.Count > 0 ? (group.Average(p => p.X), group.Average(p => p.Y), true) : null;
    }

    /// <summary>
    /// Wo ein Spieler steht. Wie beim Boss kommt eine Position nur bei Bewegung: wer still steht (Caster, Heiler),
    /// bleibt an seiner letzten Stelle im Versuch; vor der ersten Meldung dort, wo er zum ersten Mal auftaucht.
    /// </summary>
    public static (float X, float Y)? PlayerAt(FightReplay r, ReplayAttempt a, int id, int ms)
    {
        if (r.PositionAt(id, ms) is { } p) return p;
        if (r.TrackBetween(id, a.StartMs - 30_000, ms).LastOrDefault() is { Ms: > 0 } last) return (last.X, last.Y);
        if (r.TrackBetween(id, ms, a.EndMs).FirstOrDefault() is { Ms: > 0 } next) return (next.X, next.Y);
        return null;
    }

    /// <summary>Stagger-Phasen eines Versuchs mit dem Anteil je Spieler.</summary>
    public static List<StaggerWindow> Staggers(FightReplay r, ReplayAttempt a, ISet<int> players)
    {
        var staggers = new List<StaggerWindow>();
        var samples = r.Stagger.Where(s => s.Boss == a.Boss && s.Ms >= a.StartMs && s.Ms <= a.EndMs + 1_500).OrderBy(s => s.Ms).ToList();
        int? open = null;
        int max = 0, left = 0, prev = -1;
        var by = new Dictionary<int, int>();
        void Close(int end, bool broken)
        {
            staggers.Add(new StaggerWindow(open!.Value, end, broken, max, broken ? 0 : left, by));
            open = null;
            by = [];
            prev = -1;
        }
        foreach (var s in samples)
        {
            if (s.State is 3 or 2 && !s.Broken)
            {
                open ??= s.Ms;
                max = Math.Max(max, s.Max);
                if (prev >= 0 && s.Current < prev)
                {
                    // Abnahme dem Spieler zuschreiben, der im selben Moment getroffen hat
                    var hit = r.Hits.Where(h => h.Target == a.Boss && players.Contains(h.Actor) && Math.Abs(h.Ms - s.Ms) <= 80)
                        .OrderBy(h => Math.Abs(h.Ms - s.Ms)).FirstOrDefault();
                    if (hit != default) by[hit.Actor] = by.GetValueOrDefault(hit.Actor) + (prev - s.Current);
                }
                prev = s.Current;
                left = s.Current;
            }
            else if (open is not null) Close(s.Ms, s.Broken);
        }
        if (open is not null) Close(a.EndMs, false);
        // beim Kill noch offen: der Boss starb mitten im Stagger – das ist kein verfehlter
        if (a.Kill)
            for (int i = 0; i < staggers.Count; i++)
                if (!staggers[i].Broken && staggers[i].EndMs >= a.EndMs - 1_500) staggers[i] = staggers[i] with { EndedByKill = true };
        return staggers;
    }

    /// <summary>
    /// Boss-Fähigkeiten mit Namen nach ihrem Verhalten, gezählt in der Reihenfolge, in der sie zum ersten Mal Spieler
    /// treffen – je Boss (<paramref name="boss"/>, gleich über alle seine Versuche), sonst über das ganze Replay:
    /// „Wipe-Mechanik“ kommt nach einem verfehlten Stagger und trifft hart, „Flächenangriff 1, 2 …“ trifft mehrere
    /// zugleich, „Einzelangriff 1, 2 …“ immer nur einen.
    /// </summary>
    public static Dictionary<int, BossAbility> Abilities(FightReplay r, string? boss = null)
    {
        var players = r.Players.Select(p => p.Id).ToHashSet();
        var attempts = r.Attempts.Where(a => boss is null || a.BossName == boss).ToList();
        // nur Treffer in diesen Bosskämpfen – Trash und andere Bosse sollen die Nummern nicht verbrauchen
        bool InFight(int ms) => r.Attempts.Count == 0 || attempts.Any(a => ms >= a.StartMs && ms <= a.EndMs + 1_500);
        // ohne Trash unterwegs: wer weit weg vom Boss getroffen wird, kämpft gerade nicht gegen ihn
        var side = BossSide(r, players).Where(h => InFight(h.Ms)
            && !attempts.Any(a => h.Ms >= a.StartMs && h.Ms <= a.EndMs + 1_500 && FarFromBoss(r, a, h.Target, h.Ms))).ToList();
        var order = side.Select(h => h.Skill).Distinct().ToList();

        // Wipe: Treffer kurz nach einem verfehlten Stagger, entweder gewirkt beim Ende des Staggers oder viel härter als sonst
        var perHit = side.Where(h => h.Damage > 0).Select(h => h.Damage).OrderBy(d => d).ToList();
        long median = perHit.Count > 0 ? perHit[perHit.Count / 2] : 0;
        var wipes = new HashSet<int>();
        foreach (var a in attempts)
            foreach (var fail in Staggers(r, a, players).Where(s => s.Failed))
                foreach (var g in side.Where(h => h.Skill != 0 && h.Ms >= fail.EndMs - 1_000 && h.Ms <= fail.EndMs + WipeAfterStaggerMs).GroupBy(h => h.Skill))
                {
                    bool castAtEnd = r.Casts.Any(c => c.Skill == g.Key && c.Ms >= fail.EndMs - 1_500 && c.Ms <= fail.EndMs + 3_000);
                    long hardest = g.GroupBy(h => h.Target).Select(t => t.Sum(h => h.Damage)).Max();
                    if (castAtEnd || (median > 0 && hardest >= median * 4)) wipes.Add(g.Key);
                }

        var result = new Dictionary<int, BossAbility>();
        var counts = new Dictionary<AbilityKind, int>();
        var kinds = order.ToDictionary(code => code, code =>
            code == 0 ? AbilityKind.Basic
            : wipes.Contains(code) ? AbilityKind.Wipe
            : Bursts(side.Where(h => h.Skill == code).ToList(), AoeWindowMs).Any(b => b.Select(h => h.Target).Distinct().Count() >= 2) ? AbilityKind.Area
            : AbilityKind.Single);
        foreach (var code in order)
        {
            var kind = kinds[code];
            int n = counts[kind] = counts.GetValueOrDefault(kind) + 1;
            bool alone = kinds.Values.Count(k => k == kind) == 1;
            string name = kind switch
            {
                AbilityKind.Basic => Loc.T("replay.skill_basic"),
                AbilityKind.Wipe => alone ? Loc.T("replay.skill_wipe") : Loc.T("replay.skill_wipe_n", n),
                AbilityKind.Area => Loc.T("replay.skill_area", n),
                _ => Loc.T("replay.skill_single", n),
            };
            result[code] = new BossAbility(code, name, kind, n);
        }
        return result;
    }

    /// <summary>Nur die Namen (für die Kommandozeile und ältere Aufrufer).</summary>
    public static Dictionary<int, string> Labels(FightReplay r) => Abilities(r).ToDictionary(kv => kv.Key, kv => kv.Value.Name);

    private static IEnumerable<ReplayHit> BossSide(FightReplay r, HashSet<int> players) =>
        r.Hits.Where(h => players.Contains(h.Target) && !players.Contains(h.Actor)).OrderBy(h => h.Ms);

    /// <summary>Treffer (nach Zeit sortiert) in Gruppen, die höchstens <paramref name="window"/> ms nach ihrem ersten beginnen.</summary>
    private static IEnumerable<List<ReplayHit>> Bursts(List<ReplayHit> hits, int window)
    {
        hits.Sort((p, q) => p.Ms.CompareTo(q.Ms));
        for (int i = 0; i < hits.Count;)
        {
            int j = i;
            while (j + 1 < hits.Count && hits[j + 1].Ms - hits[i].Ms <= window) j++;
            yield return hits.GetRange(i, j - i + 1);
            i = j + 1;
        }
    }

    private static float Dist(float x1, float y1, float x2, float y2) => MathF.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));
}
