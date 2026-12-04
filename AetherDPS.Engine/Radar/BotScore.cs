namespace AetherDPS.Engine.Radar;

public enum BotLevel { Collecting, Normal, Watch, Suspicious, Likely }

/// <summary>Ein Merkmal: wie stark es anschlägt (0–1), wie viel es zählt, was genau gesehen wurde.</summary>
public sealed record BotSignal(string Key, double Strength, int Weight, string Detail, bool Hard, bool HasData)
{
    public int Points => (int)Math.Round(Strength * Weight);
}

public sealed record BotVerdict(int Score, BotLevel Level, IReadOnlyList<BotSignal> Signals);

/// <summary>
/// Bewertung „wirkt wie ein Bot“. Merkmale aus Spielerberichten (Steam-Forum AION 2: Zufallsnamen, gleiche Optik,
/// gleiche Wege) und Forschung (NCSOFT, BotTRep 2025: Bots laufen gemeinsam dieselben Bahnen; Kang u. a. 2015:
/// Bots folgen festen Wegen, Menschen streuen). Harte Merkmale: Route, Wegpunkte, Anwesenheit, Takt.
/// Name und Optik sind schwach und heben allein nie über „Beobachten“. „Sehr auffällig“ erst, wenn drei harte
/// Merkmale zusammenkommen. Es bleibt ein Verdacht, kein Beweis.
/// </summary>
public static class BotScore
{
    public const int WRoute = 25, WWaypoints = 20, WPresence = 20, WRhythm = 15, WGroup = 15, WName = 10, WLook = 10;
    /// <summary>Kantenlänge der Kacheln für den Routenvergleich (5 m).</summary>
    public const float Cell = 500f;
    /// <summary>Zwei Halte gelten als „derselbe Punkt“, wenn sie näher als 1 m beieinander liegen.</summary>
    public const float SameSpot = 100f;

    public static BotVerdict Evaluate(RadarPlayer p, int lookalikes, TimeSpan presenceToday, int longDays, GroupInfo? group = null)
    {
        var signals = new List<BotSignal>
        {
            Route(p.Points),
            Waypoints(p.Points),
            Presence(p.Streak, presenceToday, longDays),
            Rhythm(p.Skills),
            Group(group ?? GroupInfo.None, p.Points.Count > 0),
            Name(p.Name),
            Look(lookalikes, p.Look is not null),
        };
        int score = Math.Min(100, signals.Sum(s => s.Points));
        int hard = signals.Count(s => s.Hard && s.Strength >= 0.5);
        var observed = TimeSpan.FromMilliseconds(p.LastMs - p.FirstMs);
        var level = score switch
        {
            >= 70 when hard >= 3 => BotLevel.Likely,
            >= 45 when hard >= 2 => BotLevel.Suspicious,
            >= 25 => BotLevel.Watch,
            _ when observed < TimeSpan.FromMinutes(3) => BotLevel.Collecting,
            _ => BotLevel.Normal,
        };
        return new BotVerdict(score, level, signals);   // feste Reihenfolge: Verhalten zuerst, dann Name und Aussehen
    }

    // ── Route: läuft dieselbe Runde immer wieder ─────────────────────────────

    /// <summary>
    /// Weg als Folge von 5-m-Kacheln; Anteil der Abschnitte aus 5 Kacheln (mindestens 4 verschiedene, also kein
    /// Hin-und-her am selben Fleck), die schon einmal genau so gelaufen wurden. Menschen kommen an denselben Ort
    /// zurück, aber selten auf derselben Bahn.
    /// </summary>
    public static BotSignal Route(IReadOnlyList<RadarPoint> points)
    {
        var cells = new List<long>();
        foreach (var pt in points)
        {
            long cell = ((long)MathF.Floor(pt.X / Cell) << 32) ^ (uint)(int)MathF.Floor(pt.Y / Cell);
            if (cells.Count == 0 || cells[^1] != cell) cells.Add(cell);
        }
        const int n = 5;
        var seen = new HashSet<string>();
        int counted = 0, repeated = 0;
        for (int i = 0; i + n <= cells.Count; i++)
        {
            var window = cells.GetRange(i, n);
            if (window.Distinct().Count() < 4) continue;
            counted++;
            if (!seen.Add(string.Join(',', window))) repeated++;
        }
        if (counted < 40) return new("route", 0, WRoute, Loc.T("radar.sig.route_none"), true, false);
        double ratio = repeated / (double)counted;
        return new("route", Clamp((ratio - 0.35) / 0.45), WRoute,
            repeated == 0 ? Loc.T("radar.sig.route_clean") : Loc.T("radar.sig.route", (int)Math.Round(ratio * 100)), true, true);
    }

    // ── Wegpunkte: hält immer wieder auf denselben Punkt an ──────────────────

    /// <summary>Anteil der Halte, die auf 1 m genau dort liegen, wo der Spieler schon früher (vor über 60 s) stand.</summary>
    public static BotSignal Waypoints(IReadOnlyList<RadarPoint> points)
    {
        var stops = points.Where(pt => pt.Kind == RadarMove.Stop).ToList();
        if (stops.Count < 8) return new("waypoints", 0, WWaypoints, Loc.T("radar.sig.waypoints_none"), true, false);
        int same = 0;
        for (int i = 1; i < stops.Count; i++)
        {
            for (int j = 0; j < i; j++)
            {
                if (stops[i].Ms - stops[j].Ms < 60_000) break;
                float dx = stops[i].X - stops[j].X, dy = stops[i].Y - stops[j].Y;
                if (dx * dx + dy * dy < SameSpot * SameSpot) { same++; break; }
            }
        }
        double ratio = same / (double)stops.Count;
        return new("waypoints", Clamp((ratio - 0.15) / 0.45), WWaypoints,
            same == 0 ? Loc.T("radar.sig.waypoints_clean", stops.Count) : Loc.T("radar.sig.waypoints", same, stops.Count), true, true);
    }

    // ── Anwesenheit: stundenlang ohne Pause, Tag für Tag ─────────────────────

    public static BotSignal Presence(TimeSpan streak, TimeSpan today, int longDays)
    {
        double s = Math.Max(Clamp((streak.TotalHours - 1) / 3), Clamp((today.TotalHours - 4) / 6));
        if (longDays >= 2) s = Math.Max(s, Clamp(longDays / 4.0));
        string detail = longDays >= 2
            ? Loc.T("radar.sig.presence_days", Hours(streak), longDays)
            : Loc.T("radar.sig.presence", Hours(streak));
        return new("presence", s, WPresence, detail, true, streak > TimeSpan.FromMinutes(20) || longDays > 0);
    }

    // ── Takt: dieselbe Skill-Folge im immer gleichen Abstand ─────────────────

    public static BotSignal Rhythm(IReadOnlyList<(long Ms, int Code)> raw)
    {
        // derselbe Skill mehrmals hintereinander (Kanalisieren, Standardangriff) zählt als einer, sonst wirkt
        // „A A A A“ wie eine feste Folge (live gesehen: echte Spieler kamen so auf 95 %)
        var skills = new List<(long Ms, int Code)>(raw.Count);
        foreach (var cast in raw)
            if (skills.Count == 0 || skills[^1].Code != cast.Code) skills.Add(cast);
        if (skills.Count < 30) return new("rhythm", 0, WRhythm, Loc.T("radar.sig.rhythm_none"), true, false);
        var gaps = new List<double>();
        for (int i = 1; i < skills.Count; i++)
        {
            double g = (skills[i].Ms - skills[i - 1].Ms) / 1000.0;
            if (g is > 0.2 and < 8) gaps.Add(g);
        }
        if (gaps.Count < 20) return new("rhythm", 0, WRhythm, Loc.T("radar.sig.rhythm_none"), true, false);
        // robust gegen Laufpausen zwischen den Kämpfen: mittlere Abweichung vom Median statt Standardabweichung
        gaps.Sort();
        double median = gaps[gaps.Count / 2];
        var deviations = gaps.Select(g => Math.Abs(g - median)).OrderBy(d => d).ToList();
        double spread = deviations[deviations.Count / 2];
        double relative = spread / median;

        const int n = 4;
        var seen = new HashSet<string>();
        int counted = 0, repeated = 0;
        for (int i = 0; i + n <= skills.Count; i++)
        {
            counted++;
            var key = string.Join(',', Enumerable.Range(i, n).Select(k => skills[k].Code));
            if (!seen.Add(key)) repeated++;
        }
        double rep = repeated / (double)counted;
        // In AION 2 sind die Abstände auch bei Menschen gleichmäßig (Animationen), echte Kämpfer gemessen: ±0,05–0,15 s.
        // Deshalb zählt vor allem, ob sich die Folge wiederholt (Menschen 10–26 %, ein Bot mit fester Folge fast 100 %).
        double strength = 0.25 * Clamp((0.06 - relative) / 0.05) + 0.75 * Clamp((rep - 0.55) / 0.35);
        return new("rhythm", strength, WRhythm, rep < 0.3
            ? Loc.T("radar.sig.rhythm_clean")
            : Loc.T("radar.sig.rhythm", (int)Math.Round(rep * 100), spread.ToString("0.00", Loc.Culture)), true, true);
    }

    // ── Gruppe: dieselben festen Punkte wie andere, oder ständig dicht bei jemandem ──

    /// <summary>
    /// Gemeinsame feste Punkte (<see cref="BotGroups"/>) zählen: ab 3 Punkten, voll bei 6. „Zusammen unterwegs“ allein
    /// zählt nichts (Freunde laufen auch zusammen) und wird nur genannt; zusammen mit festen Punkten verstärkt es.
    /// </summary>
    public static BotSignal Group(GroupInfo g, bool known)
    {
        double spots = g.SharedSpots >= BotGroups.MinSharedSpots ? Clamp((g.SharedSpots - 2) / 4.0) : 0;
        bool together = g.Together >= BotGroups.MinTogether && g.TogetherTime >= BotGroups.MinTogetherTime;
        double s = spots > 0 ? Math.Min(1, spots + (together ? 0.2 : 0)) : 0;
        var names = string.Join(", ", g.Partners.Take(3).Select(p => p.Name)) + (g.Partners.Count > 3 ? " …" : "");
        string detail = spots > 0 ? Loc.T("radar.sig.group_spots", g.SharedSpots, names)
            : together ? Loc.T("radar.sig.group_together", Hours(g.TogetherTime), names)
            : Loc.T("radar.sig.group_none");
        return new("group", s, WGroup, detail, true, known);
    }

    // ── Name: wirkt zufällig getippt ─────────────────────────────────────────

    public static BotSignal Name(string name)
    {
        double s = NameRandomness(name);
        return new("name", s, WName, Loc.T(s >= 0.5 ? "radar.sig.name" : "radar.sig.name_ok"), false, true);
    }

    private static readonly string[] KeyRows = ["qwertyuiop", "asdfghjkl", "yxcvbnm", "zxcvbnm", "qwertzuiop"];
    private static readonly HashSet<string> CommonPairs = [.. (
        "th he in er an re on at en nd ti es or te of ed is it al ar st to nt ng se ha as ou io le ve co me de hi ri ro ic ne ea ra ce li " +
        "ch ll be ma si om ur ca el ta la ns di fo ho pe ec pr no ct us ac ot il tr ly nc et ut ss so rs un lo wa ge ie wh ee wi em ad ol " +
        "rt po we na ul ni ts mo ow pa im mi ai sh ir su id os iv ia am fi ci vi pl ig tu ev ld ry mp fe bl ab gh ty op wo sa ay ex ke fr " +
        "oo av ag if ap gr od bo sp rd do uc bu ei ov by rm ep tt oc fa ef cu rn sc gi da yo cr cl du ga qu ue ff ba ey ls va um pp ua up " +
        "lu go ht ru ug ds lt pi rc rr eg au ck ew mu br bi pt ak pu ui rg ib tl ny ki rk ys ob mm fu ph og ms ye ud mb ip ub oi rl gu dr " +
        "hr cc tw ft wn nu eu ae oe tz ka ko ku ja jo ju ya yu ry ny ri ka sa na ta ki mi zu ze za zi el ae yr ia ni ly an ay ey iy oa"
        ).Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>0 = wie ein ausgedachter Name, 1 = wie zufällig getippte Buchstaben. Nicht-lateinische Namen: 0.</summary>
    public static double NameRandomness(string name)
    {
        if (name.Length < 3 || name.Any(c => c > 0x24F)) return 0;
        var lower = name.ToLowerInvariant();
        var letters = lower.Where(char.IsLetter).ToArray();
        if (letters.Length < 3) return 0.3;
        double s = 0;

        double vowels = letters.Count(c => "aeiouyäöüéèáíóú".Contains(c)) / (double)letters.Length;
        if (vowels < 0.2) s += 0.45;
        else if (vowels < 0.28) s += 0.2;

        int run = 0, longest = 0;
        foreach (var c in lower)
        {
            run = char.IsLetter(c) && !"aeiouyäöüéèáíóú".Contains(c) ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        if (longest >= 5) s += 0.4;
        else if (longest == 4) s += 0.25;

        int digits = lower.Count(char.IsDigit);
        if (digits > 0)
        {
            bool inside = lower.TrimEnd("0123456789".ToCharArray()).Any(char.IsDigit);
            s += inside ? 0.35 : digits >= 2 ? 0.25 : 0.1;
        }

        foreach (var row in KeyRows)
            for (int i = 0; i + 4 <= row.Length; i++)
                if (lower.Contains(row.Substring(i, 4)) || lower.Contains(new string(row.Substring(i, 4).Reverse().ToArray())))
                {
                    s += 0.4;
                    goto rowsDone;
                }
        rowsDone:

        int pairs = 0, rare = 0;
        for (int i = 0; i + 1 < letters.Length; i++)
        {
            pairs++;
            if (!CommonPairs.Contains(new string([letters[i], letters[i + 1]]))) rare++;
        }
        double rareShare = pairs == 0 ? 0 : rare / (double)pairs;
        if (rareShare > 0.6) s += 0.35;
        else if (rareShare > 0.45) s += 0.15;

        int switches = 0;
        for (int i = 2; i < name.Length; i++)
            if (char.IsUpper(name[i]) && char.IsLower(name[i - 1])) switches++;
        if (switches >= 2) s += 0.2;

        for (int i = 2; i < lower.Length; i++)
            if (lower[i] == lower[i - 1] && lower[i] == lower[i - 2]) { s += 0.15; break; }

        return Clamp(s);
    }

    // ── Optik: sieht genauso aus wie andere hier ─────────────────────────────

    public static BotSignal Look(int lookalikes, bool known)
    {
        double s = lookalikes switch { >= 3 => 1, 2 => 0.75, 1 => 0.5, _ => 0 };
        return new("look", s, WLook, Loc.T(lookalikes > 0 ? "radar.sig.look" : "radar.sig.look_none", lookalikes), false, known);
    }

    private static double Clamp(double v) => Math.Clamp(v, 0, 1);

    private static string Hours(TimeSpan t) =>
        t.TotalHours >= 1 ? Loc.T("radar.hours", t.TotalHours.ToString("0.#", Loc.Culture)) : Loc.T("radar.minutes", (int)t.TotalMinutes);
}
