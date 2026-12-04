using AetherDPS.Engine.Replay;

namespace AetherDPS.Engine.Testing;

/// <summary>
/// Künstliches Boss-Replay (Tests, Oberflächenbilder): fünf Spieler mit ausgedachten Namen um einen Boss, ein Wipe
/// (Stagger nicht gebrochen, danach trifft „Fähigkeit A“ alle tödlich) und ein Kill. Keine echten Daten.
/// </summary>
public static class ReplayDemo
{
    public const int Boss = 5000, Add = 5001;
    private const int BigSkill = 1800655, Cone = 1800650, Slam = 1800500;
    public static readonly (int Id, string Name, int Class, bool User)[] Crew =
        [(201, "Elyndra", 14, true), (202, "Nachtfalke", 13, false), (203, "Lunaria", 15, false), (204, "Kaelthar", 11, false), (205, "Seraphin", 17, false)];

    public static FightReplay Build()
    {
        var r = new FightReplay { Start = new DateTime(2026, 10, 14, 2, 46, 0), MapId = 600032, Dungeon = "Draupnir" };
        r.Actors.Add(new ReplayActor(Boss, "Transcendent Bakarma", false, false, 0, 2300471, true, 5_000_000));
        r.Actors.Add(new ReplayActor(Add, "Bakarma", false, false, 0, 0, false, 0));
        foreach (var c in Crew) r.Actors.Add(new ReplayActor(c.Id, c.Name, true, c.User, c.Class, 0, false, 0));
        var rnd = new Random(14);

        Attempt(r, rnd, startMs: 10_000, lengthMs: 150_000, kill: false);
        Attempt(r, rnd, startMs: 220_000, lengthMs: 170_000, kill: true);
        r.LengthMs = 400_000;
        r.Attempts = ReplayRecorder.FindAttempts(r);
        return r;
    }

    private static void Attempt(FightReplay r, Random rnd, int startMs, int lengthMs, bool kill)
    {
        const float bx = 12_000, by = -8_000;
        long hp = 5_000_000;
        int end = startMs + lengthMs;
        var dead = new HashSet<int>();
        int wipeAt = kill ? int.MaxValue : startMs + lengthMs - 8_000;
        for (int t = startMs; t <= end; t += 500)
        {
            // Boss kreist langsam, Spieler stehen im Halbkreis und weichen gelegentlich aus
            double ang = (t - startMs) / 30_000.0;
            float x = bx + (float)(Math.Cos(ang) * 300), y = by + (float)(Math.Sin(ang) * 300);
            // der Boss steht die ersten 12 s still – das Spiel meldet ihn dann nicht (erst, wenn er sich bewegt)
            if (t - startMs >= 12_000) r.Positions.Add(new ReplayPos(t, Boss, x, y));
            for (int i = 0; i < Crew.Length; i++)
            {
                var c = Crew[i];
                if (dead.Contains(c.Id)) continue;
                double a = ang + i * 0.9 + Math.Sin((t + i * 7_000) / 4_000.0) * 0.25;
                double dist = (c.Class == 17 ? 1_400 : 700) + rnd.Next(-60, 60);
                r.Positions.Add(new ReplayPos(t, c.Id, x + (float)(Math.Cos(a) * dist), y + (float)(Math.Sin(a) * dist)));
                if (t % 1_500 == 0)
                {
                    long dmg = 9_000 + rnd.Next(0, 6_000);
                    r.Hits.Add(new ReplayHit(t, c.Id, Boss, 14_000_000 + i, dmg));
                    hp -= kill ? dmg * 3 / 2 : dmg;
                }
            }
            r.Hp.Add(new ReplayHp(t, Boss, Math.Max(kill ? 0 : 3_800_000, hp)));
            // Kegel auf zwei, Stampfer auf drei Spieler
            if ((t - startMs) % 9_000 == 0 && t > startMs)
                foreach (var c in Crew.Where(c => !dead.Contains(c.Id)).Take(2)) r.Hits.Add(new ReplayHit(t, Add, c.Id, Cone, 6_000 + rnd.Next(2_000)));
            if ((t - startMs) % 14_000 == 0 && t > startMs)
                foreach (var c in Crew.Where(c => !dead.Contains(c.Id)).Skip(1).Take(3)) r.Hits.Add(new ReplayHit(t + 100, Add, c.Id, Slam, 4_000 + rnd.Next(2_000)));
            if (!kill && t == startMs + 40_000)
            {
                // ein früher Tod: Kaelthar fehlt später beim Stagger
                r.Hits.Add(new ReplayHit(t, Add, 204, Cone, 31_000));
                r.Deaths.Add(new ReplayDeath(t + 100, 204));
                dead.Add(204);
            }
        }

        // Stagger: im Wipe zuerst gebrochen, dann knapp nicht; im Kill beide gebrochen
        Stagger(r, startMs + 30_000, broken: true);
        Stagger(r, wipeAt == int.MaxValue ? startMs + 100_000 : wipeAt - 22_000, broken: kill, leftPercent: kill ? 0 : 8);
        if (!kill)
            foreach (var c in Crew.Where(c => !dead.Contains(c.Id)))
            {
                r.Hits.Add(new ReplayHit(wipeAt, Add, c.Id, BigSkill, 72_000 + rnd.Next(25_000)));
                r.Deaths.Add(new ReplayDeath(wipeAt + 50, c.Id));
            }
        else r.Deaths.Add(new ReplayDeath(end, Boss));
        r.Casts.Add(new ReplayCast(wipeAt == int.MaxValue ? end : wipeAt - 1_500, Boss, BigSkill));
    }

    private static void Stagger(FightReplay r, int at, bool broken, int leftPercent = 0)
    {
        const int max = 1_000;
        r.Stagger.Add(new ReplayStagger(at, Boss, max, max, 3, false));
        int steps = 16, current = max;
        int target = max * leftPercent / 100;
        for (int i = 1; i <= steps; i++)
        {
            int t = at + i * 1_000;
            int next = max - (max - target) * i / steps;
            // jede Abnahme einem Spieler zuordnen (Treffer im selben Moment)
            var who = Crew[i % 3].Id;
            r.Hits.Add(new ReplayHit(t, who, Boss, 14_100_000, 20_000));
            current = next;
            r.Stagger.Add(new ReplayStagger(t, Boss, max, current, 2, false));
        }
        r.Stagger.Add(broken ? new ReplayStagger(at + 17_000, Boss, 0, 0, 0, true) : new ReplayStagger(at + 18_000, Boss, max, current, 0, false));
    }
}
