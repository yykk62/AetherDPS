namespace AetherDPS.Engine.Radar;

/// <summary>Was das Radar über die Gruppe eines Spielers weiß: mit wem, wie viele gemeinsame feste Punkte, wie lange dicht beieinander.</summary>
public sealed record GroupInfo(IReadOnlyList<RadarPlayer> Partners, int SharedSpots, double Together, TimeSpan TogetherTime)
{
    public static readonly GroupInfo None = new([], 0, 0, TimeSpan.Zero);
}

/// <summary>
/// Bot-Gruppen: Bots laufen mit demselben Programm dieselben Bahnen (NCSOFT, BotTRep 2025: „collectively behaving bots“).
/// Zwei Merkmale, paarweise verglichen:
/// <list type="bullet">
/// <item><b>Gemeinsame feste Punkte</b>: Haltepunkte, an denen beide immer wieder auf 1 m genau stehen bleiben – auch zu
///   verschiedenen Zeiten. Menschen treffen sich an NPCs, aber nicht an mehreren freien Punkten auf den Meter genau. Hart.</item>
/// <item><b>Zusammen unterwegs</b>: über Minuten näher als 10 m, während sich mindestens einer bewegt (Follow-Bot).
///   Das tun Freunde auch, deshalb allein höchstens ein Hinweis.</item>
/// </list>
/// </summary>
public static class BotGroups
{
    public const float TogetherDistance = 1_000f;   // 10 m
    public const int Step = 5_000;                  // Raster für „zusammen unterwegs“
    public const int MinSharedSpots = 3;
    public const double MinTogether = 0.8;
    public static readonly TimeSpan MinTogetherTime = TimeSpan.FromMinutes(5);

    public static Dictionary<RadarPlayer, GroupInfo> Find(IReadOnlyList<RadarPlayer> all)
    {
        // nur offene Welt: in Instanzen laufen Gruppen zwangsläufig zusammen (gleiche Türen, gleiche Bosse)
        var players = all.Where(p => !p.InInstance).ToList();
        var spots = players.ToDictionary(p => p, p => Spots(p.Points));
        var grids = players.ToDictionary(p => p, p => Grid.Of(p.Points));
        var links = new Dictionary<RadarPlayer, List<(RadarPlayer Other, int Shared, double Together, TimeSpan Time)>>();
        for (int i = 0; i < players.Count; i++)
            for (int j = i + 1; j < players.Count; j++)
            {
                RadarPlayer a = players[i], b = players[j];
                int shared = Math.Min(SharedSpots(spots[a], spots[b]), SharedSpots(spots[b], spots[a]));
                var (together, samples) = Together(grids[a], grids[b]);
                var time = TimeSpan.FromMilliseconds((double)samples * Step);
                bool linked = shared >= MinSharedSpots || (together >= MinTogether && time >= MinTogetherTime);
                if (!linked) continue;
                (links.TryGetValue(a, out var la) ? la : links[a] = []).Add((b, shared, together, time));
                (links.TryGetValue(b, out var lb) ? lb : links[b] = []).Add((a, shared, together, time));
            }

        var result = new Dictionary<RadarPlayer, GroupInfo>();
        foreach (var (p, list) in links)
        {
            var best = list.MaxBy(l => l.Together * l.Time.TotalMinutes)!;
            result[p] = new GroupInfo(
                list.OrderByDescending(l => l.Shared).ThenByDescending(l => l.Together).Select(l => l.Other).ToList(),
                list.Max(l => l.Shared), best.Together, best.Time);
        }
        return result;
    }

    /// <summary>Feste Punkte eines Spielers: Haltepunkte, an denen er mindestens zweimal stand (auf 1 m genau), je Punkt einmal.</summary>
    public static List<(float X, float Y)> Spots(IReadOnlyList<RadarPoint> points)
    {
        var stops = points.Where(p => p.Kind == RadarMove.Stop).TakeLast(400).ToList();
        float r2 = BotScore.SameSpot * BotScore.SameSpot;
        var spots = new List<(float X, float Y)>();
        for (int i = 0; i < stops.Count; i++)
        {
            var s = stops[i];
            if (spots.Any(o => D2(o.X, o.Y, s.X, s.Y) < r2)) continue;
            int visits = 0;
            for (int k = 0; k < stops.Count && visits < 2; k++)
                if (D2(stops[k].X, stops[k].Y, s.X, s.Y) < r2) visits++;
            if (visits >= 2) spots.Add((s.X, s.Y));
        }
        return spots;
    }

    /// <summary>Die festen Punkte von <paramref name="a"/>, die auch feste Punkte von <paramref name="b"/> sind.</summary>
    public static List<(float X, float Y)> SharedSpotPoints(IReadOnlyList<RadarPoint> a, IReadOnlyList<RadarPoint> b)
    {
        var sb = Spots(b);
        float r2 = BotScore.SameSpot * BotScore.SameSpot;
        return Spots(a).Where(s => sb.Any(o => D2(o.X, o.Y, s.X, s.Y) < r2)).ToList();
    }

    /// <summary>Gemeinsame feste Punkte zählen nur, wenn sie mindestens 5 m auseinander liegen (eine Route, kein Pulk an einem Boss).</summary>
    public const float SpotSpread = 500f;

    /// <summary>
    /// Wie viele feste Punkte von <paramref name="a"/> auch feste Punkte von <paramref name="b"/> sind (auf 1 m), gezählt nur,
    /// wenn sie über die Strecke verteilt sind (<see cref="SpotSpread"/>). Gemessen: eine Gruppe im Dungeon steht oft am selben
    /// Fleck (Tür, Boss) und kam sonst auf 15/15.
    /// </summary>
    public static int SharedSpots(List<(float X, float Y)> a, List<(float X, float Y)> b)
    {
        float r2 = BotScore.SameSpot * BotScore.SameSpot, spread2 = SpotSpread * SpotSpread;
        var counted = new List<(float X, float Y)>();
        foreach (var s in a)
            if (b.Any(o => D2(o.X, o.Y, s.X, s.Y) < r2) && counted.All(c => D2(c.X, c.Y, s.X, s.Y) >= spread2))
                counted.Add(s);
        return counted.Count;
    }

    /// <summary>Anteil der gemeinsamen, bewegten Zeit (5-s-Raster), in der beide näher als 10 m sind; dazu die Zahl der Rasterpunkte.</summary>
    public static (double Share, int Samples) Together(Grid a, Grid b)
    {
        long from = Math.Max(a.Start, b.Start), to = Math.Min(a.End, b.End);
        if (to <= from) return (0, 0);
        int close = 0, counted = 0;
        float r2 = TogetherDistance * TogetherDistance;
        for (long t = from; t <= to; t += Step)
        {
            int ia = (int)((t - a.Start) / Step), ib = (int)((t - b.Start) / Step);
            if (!a.Valid[ia] || !b.Valid[ib] || !(a.Moving[ia] || b.Moving[ib])) continue;
            counted++;
            if (D2(a.X[ia], a.Y[ia], b.X[ib], b.Y[ib]) < r2) close++;
        }
        return counted == 0 ? (0, 0) : (close / (double)counted, close);
    }

    private static float D2(float x1, float y1, float x2, float y2) => (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2);

    /// <summary>Position im 5-s-Raster: letzte bekannte Position (höchstens 30 s alt), und ob sich der Spieler gerade bewegt.</summary>
    public sealed class Grid
    {
        public long Start, End;
        public float[] X = [], Y = [];
        public bool[] Valid = [], Moving = [];

        public static Grid Of(IReadOnlyList<RadarPoint> points)
        {
            var g = new Grid();
            if (points.Count == 0) return g;
            g.Start = points[0].Ms / Step * Step;
            g.End = points[^1].Ms / Step * Step;
            int n = (int)((g.End - g.Start) / Step) + 1;
            g.X = new float[n]; g.Y = new float[n]; g.Valid = new bool[n]; g.Moving = new bool[n];
            int k = 0;
            for (int i = 0; i < n; i++)
            {
                long t = g.Start + (long)i * Step;
                bool moved = false;
                while (k + 1 < points.Count && points[k + 1].Ms <= t)
                {
                    k++;
                    if (points[k].Ms > t - Step && points[k].Kind is RadarMove.Move or RadarMove.Start) moved = true;
                }
                var p = points[k];
                if (p.Ms > t || t - p.Ms > 30_000 && p.Kind != RadarMove.Stop) continue;
                g.X[i] = p.X; g.Y[i] = p.Y; g.Valid[i] = true; g.Moving[i] = moved;
            }
            return g;
        }
    }
}
