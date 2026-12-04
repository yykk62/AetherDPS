namespace AetherDPS.Engine.Testing;

/// <summary>
/// Künstliche Szene fürs Bot-Radar (Tests, Oberflächenbilder): drei Bots mit gleicher Optik und Zufallsnamen,
/// die 80 Minuten lang dieselbe Runde über feste Wegpunkte laufen und immer dieselbe Skill-Folge drücken,
/// dazu vier Menschen, die frei herumlaufen. Namen sind ausgedacht.
/// </summary>
public static class RadarDemo
{
    public const int Server = 2002;
    /// <summary>Das Monster, auf das alle schlagen (Skill-Folge kommt aus den Treffern).</summary>
    private const int Mob = 70_001;
    public static readonly string[] BotNames = ["Xkqvtrz", "Brzlkmw", "Qwdfgh"];
    public static readonly string[] HumanNames = ["Lunaria", "Kaelthorn", "Mirabel", "Theodric"];

    public static IEnumerable<(long Ms, byte[] Packet)> Scene(long startMs, TimeSpan length)
    {
        // in Verteron (Karte 1010), damit die Kartenansicht Kacheln hat
        var events = new List<(long Ms, byte[] Packet)> { (startMs, SyntheticPackets.Heartbeat()), (startMs + 500, SyntheticPackets.MapLoad(1010)) };
        var outfit = Look(7);
        for (int b = 0; b < BotNames.Length; b++)
            Bot(events, 9001 + b, BotNames[b], outfit, startMs + 2_000 + b * 9_000, length, new Random(b + 1));
        for (int h = 0; h < HumanNames.Length; h++)
            Human(events, 9101 + h, HumanNames[h], startMs + 5_000 + h * 60_000, TimeSpan.FromMinutes(18 + h * 9), new Random(100 + h));
        Friends(events, 9201, startMs + 30_000, TimeSpan.FromMinutes(25), new Random(300));
        return events.OrderBy(e => e.Ms);
    }

    /// <summary>Zwei Freunde, die zusammen frei herumlaufen (immer ein paar Meter auseinander) – dürfen nicht auffallen.</summary>
    public static readonly string[] FriendNames = ["Seraphina", "Corvin"];

    private static void Friends(List<(long, byte[])> events, int id, long start, TimeSpan length, Random rnd)
    {
        long t = start, end = start + (long)length.TotalMilliseconds;
        float x = 110_000, y = -48_000, fx = x + 250, fy = y + 150;
        events.Add((t, SyntheticPackets.PlayerSpawn(id, FriendNames[0], Server, x, y, Look(501))));
        events.Add((t, SyntheticPackets.PlayerSpawn(id + 1, FriendNames[1], Server, fx, fy, Look(502))));
        int[] skills = [15010001, 15010002, 15010003, 15010004, 15010005, 18010001, 18010002, 18010003];
        while (t < end)
        {
            float tx = 106_000 + rnd.Next(0, 12_000), ty = -54_000 + rnd.Next(0, 10_000);
            long done = Walk(events, id, ref x, ref y, tx, ty, t, wobble: rnd);
            long done2 = Walk(events, id + 1, ref fx, ref fy, tx + rnd.Next(-400, 400), ty + rnd.Next(-400, 400), t + 300, wobble: rnd);
            t = Math.Max(done, done2);
            for (int i = rnd.Next(2, 10); i > 0; i--)
            {
                t += 500 + rnd.Next(0, 2_500);
                events.Add((t, SyntheticPackets.Damage(Mob, id + rnd.Next(2), skills[rnd.Next(skills.Length)], 5_000)));
            }
            t += rnd.Next(1_000, 8_000);
        }
    }

    private static readonly (float X, float Y)[] Loop =
        [(110_000, -46_000), (112_400, -45_200), (114_100, -46_900), (114_600, -49_300), (112_900, -51_000), (110_300, -50_600), (108_800, -48_700), (109_200, -47_100)];

    private static void Bot(List<(long, byte[])> events, int id, string name, byte[] look, long start, TimeSpan length, Random rnd)
    {
        long t = start, end = start + (long)length.TotalMilliseconds;
        var (x, y) = Loop[0];
        events.Add((t, SyntheticPackets.PlayerSpawn(id, name, Server, x, y, look)));
        int[] rotation = [14020001, 14020002, 14020047, 14020340];
        int wp = 0;
        while (t < end)
        {
            var (tx, ty) = Loop[(wp + 1) % Loop.Length];
            // auf 5 Einheiten (5 cm) genau am Wegpunkt
            tx += (float)(rnd.NextDouble() * 10 - 5);
            ty += (float)(rnd.NextDouble() * 10 - 5);
            t = Walk(events, id, ref x, ref y, tx, ty, t);
            // kämpfen: immer dieselbe Folge, fast gleicher Abstand
            for (int round = 0; round < 3; round++)
                foreach (var code in rotation)
                {
                    t += 1_450 + rnd.Next(0, 100);
                    events.Add((t, SyntheticPackets.Damage(Mob, id, code, 5_000)));
                }
            wp = (wp + 1) % Loop.Length;
        }
    }

    private static void Human(List<(long, byte[])> events, int id, string name, long start, TimeSpan length, Random rnd)
    {
        long t = start, end = start + (long)length.TotalMilliseconds;
        float x = 108_000 + rnd.Next(0, 8_000), y = -52_000 + rnd.Next(0, 8_000);
        events.Add((t, SyntheticPackets.PlayerSpawn(id, name, Server, x, y, Look(200 + id))));
        int[] skills = [17010001, 17010002, 17010003, 17010004, 17010005, 17010006, 17010007, 17010008];
        while (t < end)
        {
            float tx = 106_000 + rnd.Next(0, 12_000), ty = -54_000 + rnd.Next(0, 10_000);
            t = Walk(events, id, ref x, ref y, tx, ty, t, wobble: rnd);
            int casts = rnd.Next(0, 9);
            for (int i = 0; i < casts; i++)
            {
                t += 500 + rnd.Next(0, 2_800);
                events.Add((t, SyntheticPackets.Damage(Mob, id, skills[rnd.Next(skills.Length)], 5_000)));
            }
            t += rnd.Next(1_000, 20_000);
        }
    }

    /// <summary>Losgehen, jede Sekunde eine Position, stehen bleiben (wie das Spiel es schickt, etwa 6 m/s).</summary>
    private static long Walk(List<(long, byte[])> events, int id, ref float x, ref float y, float tx, float ty, long t, Random? wobble = null)
    {
        events.Add((t, SyntheticPackets.Move(0x371B, id, x, y)));
        float dx = tx - x, dy = ty - y, dist = MathF.Sqrt(dx * dx + dy * dy);
        int steps = Math.Max(1, (int)(dist / 600));
        for (int s = 1; s <= steps; s++)
        {
            t += 1_000;
            float f = s / (float)steps;
            float jx = wobble is null ? 0 : (float)(wobble.NextDouble() * 300 - 150);
            float jy = wobble is null ? 0 : (float)(wobble.NextDouble() * 300 - 150);
            events.Add((t, SyntheticPackets.Move(s == steps ? (ushort)0x371A : (ushort)0x371C, id, x + dx * f + (s == steps ? 0 : jx), y + dy * f + (s == steps ? 0 : jy))));
        }
        x = tx;
        y = ty;
        return t;
    }

    private static byte[] Look(int seed)
    {
        var bytes = new byte[600];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
