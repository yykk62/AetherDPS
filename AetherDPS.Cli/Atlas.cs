using System.Text;
using System.Text.Json;
using AetherDPS.Engine;
using AetherDPS.Engine.Capture;
using AionDpsMeter.Services.PacketProcessing.Routing;
using AionDpsMeter.Services.Services.Entity;

/// <summary>
/// Opcode-Atlas über viele Mitschnitte (Wunsch 18.10.2026: die Vorschau zeichnet immer auf, und über die Zeit soll sich
/// zeigen, was die unbekannten Pakete bedeuten). Je Opcode: wie oft, wie lang, wie regelmäßig, ob er deine Entity-Id
/// oder die Karten-Id enthält, und vor allem, um welche erkannten Ereignisse herum er gehäuft kommt (Karte geladen,
/// eigener Tod, Tod anderer Spieler, Kampfbeginn, Gruppe, F8-Marken …). „Häufung“ = wie viel öfter er im Fenster
/// −2…+3 s um das Ereignis auftaucht als in einer beliebigen Sekunde.
/// Ergebnis: <c>atlas.json</c> (je Mitschnitt, wird beim nächsten Lauf ergänzt) und <c>atlas.md</c> (Bericht über alle).
/// </summary>
static class Atlas
{
    private const int Before = 2, After = 3, SampleCount = 40, SampleBytes = 256, MarkWindow = 25;
    /// <summary>„Selten“ für die Marken: in höchstens 2 % der aktiven Sekunden.</summary>
    private const double RareShare = 0.02;
    private static readonly string[] LoadEvents = ["Karte geladen", "Dungeon betreten", "Dungeon verlassen"];

    private sealed class OpStats
    {
        public long Count { get; set; }
        public Dictionary<int, long> Lengths { get; set; } = [];
        public int Seconds { get; set; }
        public int? PeriodSeconds { get; set; }
        public double PeriodShare { get; set; }
        public int SelfIdHits { get; set; }
        public int MapIdHits { get; set; }
        public int Samples { get; set; }
        public int DistinctSamples { get; set; }
        /// <summary>Ereignis → (Ereignisse, davon mit diesem Opcode im Fenster).</summary>
        public Dictionary<string, int[]> Near { get; set; } = [];
        /// <summary>Aktive Sekunden, davon mit diesem Opcode im Fenster (Grundrate).</summary>
        public int[] Base { get; set; } = [0, 0];
        public List<string> Rare { get; set; } = [];
        public string? Example { get; set; }
    }

    private sealed class CaptureStats
    {
        public DateTime Start { get; set; }
        public double Hours { get; set; }
        public Dictionary<string, int> Events { get; set; } = [];
        public Dictionary<string, OpStats> Ops { get; set; } = [];
        /// <summary>Marke (Paket-ABC-Aufgabe oder freie F8-Marke) → je Vorkommen die seltenen Opcodes kurz davor.</summary>
        public Dictionary<string, List<List<string>>> Marks { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static int Run(string input, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var store = Path.Combine(outDir, "atlas.json");
        var all = File.Exists(store)
            ? JsonSerializer.Deserialize<Dictionary<string, CaptureStats>>(File.ReadAllText(store)) ?? []
            : new Dictionary<string, CaptureStats>();

        var files = Directory.Exists(input)
            ? Directory.GetFiles(input, "*.txt").Concat(Directory.GetFiles(input, "*.txt.gz")).OrderBy(f => f).ToList()
            : [input];
        foreach (var f in files)
        {
            var key = Path.GetFileName(f).Replace(".gz", "");
            var size = new FileInfo(f).Length;
            if (all.ContainsKey(key) && !f.EndsWith(".txt", StringComparison.Ordinal)) continue;   // gepackt = fertig, schon ausgewertet
            Console.WriteLine($"Werte aus: {Path.GetFileName(f)} ({size / 1024 / 1024} MB)");
            try { all[key] = Analyze(f); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { Console.WriteLine($"  übersprungen: {ex.Message}"); }
        }
        File.WriteAllText(store, JsonSerializer.Serialize(all, Json));
        var report = Report(all);
        File.WriteAllText(Path.Combine(outDir, "atlas.md"), report);
        Console.WriteLine(report);
        Console.WriteLine($"\nAtlas: {Path.Combine(outDir, "atlas.md")}");
        return 0;
    }

    private static CaptureStats Analyze(string path)
    {
        var marks = ResearchRecorder.ReadMarks(path).ToList();
        var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli-atlas");
        using var host = new MeterHost(new MeterOptions { DataDir = dataDir });
        var processor = host.Get<AionDpsMeter.Services.PacketProcessing.PacketProcessor>();
        var split = typeof(AionDpsMeter.Services.PacketProcessing.PacketProcessor).GetMethod("ProcessPacket",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var self = host.Get<SelfIdentity>();
        var zones = host.Get<ZoneTracker>();
        var entities = host.Get<EntityTracker>();

        long now = 0, first = 0;
        var seconds = new Dictionary<ushort, HashSet<long>>();
        var counts = new Dictionary<ushort, long>();
        var lengths = new Dictionary<ushort, Dictionary<int, long>>();
        var samples = new Dictionary<ushort, List<byte[]>>();
        var selfHits = new Dictionary<ushort, int>();
        var mapHits = new Dictionary<ushort, int>();
        var rareTimes = new Dictionary<ushort, List<long>>();
        var active = new HashSet<long>();
        var events = new List<(long Sec, string Kind)>();
        long Sec(long ms) => ms / 1000;

        host.StreamBuffer.PacketExtracted += (_, e) =>
        {
            foreach (Packet frame in (System.Collections.IEnumerable)split.Invoke(processor, [e.Payload])!)
            {
                var data = frame.Data;
                int pos = 0;
                while (pos < data.Length && (data[pos] & 0x80) != 0) pos++;
                pos++;
                if (pos + 2 > data.Length) continue;
                ushort op = (ushort)(data[pos] | (data[pos + 1] << 8));
                var body = data.AsSpan(pos + 2);
                long s = Sec(now);
                active.Add(s);
                counts[op] = counts.GetValueOrDefault(op) + 1;
                if (!seconds.TryGetValue(op, out var set)) seconds[op] = set = [];
                set.Add(s);
                if (!lengths.TryGetValue(op, out var len)) lengths[op] = len = [];
                len[body.Length] = len.GetValueOrDefault(body.Length) + 1;
                if (!rareTimes.TryGetValue(op, out var times)) rareTimes[op] = times = [];
                if (times.Count < 60) times.Add(now);
                if (!samples.TryGetValue(op, out var list)) samples[op] = list = [];
                if (list.Count < SampleCount)
                {
                    list.Add(body[..Math.Min(body.Length, SampleBytes)].ToArray());
                    if (self.SelfId is int id && Contains(body, id)) selfHits[op] = selfHits.GetValueOrDefault(op) + 1;
                    if (zones.MapId is int map and >= 100_000 && Contains(body, map)) mapHits[op] = mapHits.GetValueOrDefault(op) + 1;
                }
            }
        };

        // Erkannte Ereignisse als Anker
        entities.EntityDied += id =>
        {
            var player = entities.GetPlayerEntity(id);
            if (id == self.SelfId) events.Add((Sec(now), "eigener Tod"));
            else if (player is not null) events.Add((Sec(now), "Tod anderer Spieler"));
            else if (entities.GetTargetMob(id) is { MobCode: > 0, IsBoss: true }) events.Add((Sec(now), "Boss besiegt"));
        };
        zones.Changed += entered => events.Add((Sec(now), entered ? "Dungeon betreten" : "Dungeon verlassen"));
        host.Get<PartyRoster>().Updated += (_, _) => events.Add((Sec(now), "Gruppe geändert"));
        long lastOwnHit = long.MinValue;
        host.Sessions.RawDamage += (target, actor, skill, damage) =>
        {
            if (actor != self.SelfId) return;
            if (now - lastOwnHit > 15_000) events.Add((Sec(now), "Kampfbeginn"));
            lastOwnHit = now;
        };
        var dispatch = host.Get<PacketDispatchService>();
        var previous = dispatch.Observer;
        dispatch.Observer = (op, data) =>
        {
            previous?.Invoke(op, data);
            if (op == ZoneTracker.OpMapLoad) events.Add((Sec(now), "Karte geladen"));
        };

        foreach (var chunk in CaptureFile.Read(path))
        {
            now = chunk.ArrivedAtMs;
            if (first == 0) first = now;
            host.Feed(chunk.Payload, chunk.ArrivedAtMs, chunk.StreamKey);
        }
        var markSeconds = new List<(long Sec, string Label)>();
        foreach (var m in marks)
        {
            long s = new DateTimeOffset(DateTime.SpecifyKind(m.At, DateTimeKind.Utc)).ToUnixTimeSeconds();
            if (m.Key.StartsWith("abc_", StringComparison.Ordinal) && m.Result == "erledigt") markSeconds.Add((s, "ABC " + m.Key[4..]));
            else if (m.Key.StartsWith("f8_", StringComparison.Ordinal)) markSeconds.Add((s, "Marke " + m.Key[3..]));
            else if (m.Result == "erledigt") markSeconds.Add((s, "Schritt " + m.Key));
            else continue;
            events.Add((s, "F8-Marke"));
        }

        var result = new CaptureStats
        {
            Start = first > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(first).LocalDateTime : DateTime.MinValue,
            Hours = Math.Round((now - first) / 3_600_000.0, 2),
            Events = events.GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Count()),
        };
        var kinds = events.GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Select(e => e.Sec).Distinct().ToList());
        var activeList = active.ToList();
        foreach (var (op, set) in seconds)
        {
            bool Near(long s) { for (long t = s - Before; t <= s + After; t++) if (set.Contains(t)) return true; return false; }
            var stats = new OpStats
            {
                Count = counts[op],
                Lengths = lengths[op].OrderByDescending(l => l.Value).Take(5).ToDictionary(),
                Seconds = set.Count,
                SelfIdHits = selfHits.GetValueOrDefault(op),
                MapIdHits = mapHits.GetValueOrDefault(op),
                Samples = samples[op].Count,
                DistinctSamples = samples[op].Select(Convert.ToHexString).Distinct().Count(),
                Base = [activeList.Count, activeList.Count(Near)],
                Example = Convert.ToHexString(samples[op][0].AsSpan(0, Math.Min(samples[op][0].Length, 64))),
            };
            foreach (var (kind, secs) in kinds) stats.Near[kind] = [secs.Count, secs.Count(Near)];
            if (set.Count >= 6)
            {
                var sorted = set.Order().ToList();
                var gaps = sorted.Zip(sorted.Skip(1), (a, b) => (int)(b - a)).ToList();
                var top = gaps.GroupBy(g => g).OrderByDescending(g => g.Count()).First();
                stats.PeriodSeconds = top.Key;
                stats.PeriodShare = Math.Round(top.Count() / (double)gaps.Count, 2);
            }
            if (counts[op] <= 30)
                stats.Rare = rareTimes[op].Select(ms => $"{DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime:dd.MM. HH:mm:ss} {NearestEvent(events, Sec(ms))}").ToList();
            result.Ops[$"{op:X4}"] = stats;
        }
        // Je Marke: Opcodes, die in den Sekunden davor kamen (die Aktion passiert vor dem F8) und sonst selten sind
        // Fenster: seit der vorigen Marke (höchstens 25 s) – Aufgaben kurz hintereinander teilen sich sonst die Pakete
        long previousMark = long.MinValue;
        foreach (var (s, label) in markSeconds.OrderBy(m => m.Sec))
        {
            long from = Math.Max(s - MarkWindow, previousMark + 1);
            previousMark = s;
            var rare = seconds.Where(o => o.Value.Count < Math.Max(3, active.Count * RareShare))
                .Where(o => o.Value.Any(t => t >= from && t <= s + 1))
                .Select(o => $"{o.Key:X4}").Order().ToList();
            if (!result.Marks.TryGetValue(label, out var list)) result.Marks[label] = list = [];
            list.Add(rare);
        }
        return result;
    }

    private static string NearestEvent(List<(long Sec, string Kind)> events, long s)
    {
        if (events.Count == 0) return "";
        var e = events.MinBy(e => Math.Abs(e.Sec - s));
        long d = s - e.Sec;
        return Math.Abs(d) > 30 ? "" : $"({e.Kind} {(d >= 0 ? "+" : "")}{d} s)";
    }

    /// <summary>Enthält der Inhalt den Wert als int32 (LE) oder als Varint?</summary>
    private static bool Contains(ReadOnlySpan<byte> body, int value)
    {
        Span<byte> le = stackalloc byte[4];
        BitConverter.TryWriteBytes(le, value);
        if (body.IndexOf(le) >= 0) return true;
        Span<byte> varint = stackalloc byte[5];
        int n = 0;
        uint v = (uint)value;
        do { byte b = (byte)(v & 0x7F); v >>= 7; varint[n++] = (byte)(v != 0 ? b | 0x80 : b); } while (v != 0);
        return n >= 2 && body.IndexOf(varint[..n]) >= 0;
    }

    private static HashSet<string> KnownOps()
    {
        var known = new HashSet<string>();
        foreach (var asm in new[] { typeof(PacketOpcodes).Assembly, typeof(ZoneTracker).Assembly })
            foreach (var type in asm.GetTypes())
                foreach (var f in type.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                    if (f.IsLiteral && f.FieldType == typeof(ushort) && f.GetRawConstantValue() is ushort v) known.Add($"{v:X4}");
        return known;
    }

    private static string Report(Dictionary<string, CaptureStats> all)
    {
        var known = KnownOps();
        var sb = new StringBuilder();
        double hours = all.Values.Sum(c => c.Hours);
        sb.AppendLine($"# Opcode-Atlas ({all.Count} Mitschnitte, {hours:0.#} Std.)");
        sb.AppendLine();
        sb.AppendLine("Ereignisse: " + string.Join(", ", all.Values.SelectMany(c => c.Events).GroupBy(e => e.Key).Select(g => $"{g.Key} {g.Sum(x => x.Value)}")));
        sb.AppendLine();

        var merged = all.SelectMany(c => c.Value.Ops.Select(o => (Capture: c.Key, Op: o.Key, o.Value))).GroupBy(x => x.Op).Select(g =>
        {
            var near = g.SelectMany(x => x.Value.Near).GroupBy(n => n.Key).ToDictionary(n => n.Key, n => (Events: n.Sum(v => v.Value[0]), Hits: n.Sum(v => v.Value[1])));
            int baseN = g.Sum(x => x.Value.Base[0]), baseHits = g.Sum(x => x.Value.Base[1]);
            double baseRate = baseN > 0 ? baseHits / (double)baseN : 0;
            var lifts = near.Where(n => n.Value.Events >= 2 && n.Value.Hits >= 2 && baseRate > 0)
                .Select(n => (n.Key, Rate: n.Value.Hits / (double)n.Value.Events, Lift: n.Value.Hits / (double)n.Value.Events / baseRate, n.Value.Hits, n.Value.Events))
                .Where(l => l.Lift >= 3 && l.Rate >= 0.5).OrderByDescending(l => l.Lift).ToList();
            return new
            {
                Op = g.Key,
                Count = g.Sum(x => x.Value.Count),
                Captures = g.Count(),
                Lengths = g.SelectMany(x => x.Value.Lengths).GroupBy(l => l.Key).OrderByDescending(l => l.Sum(v => v.Value)).Take(3).Select(l => l.Key).ToList(),
                Period = g.Where(x => x.Value.PeriodShare >= 0.6).Select(x => x.Value.PeriodSeconds).FirstOrDefault(),
                Self = g.Sum(x => x.Value.SelfIdHits), Map = g.Sum(x => x.Value.MapIdHits), Samples = g.Sum(x => x.Value.Samples),
                Constant = g.All(x => x.Value.DistinctSamples == 1),
                BaseRate = baseRate,
                Lifts = lifts,
                Rare = g.SelectMany(x => x.Value.Rare).ToList(),
                Example = g.First().Value.Example,
            };
        }).ToList();

        var unknown = merged.Where(m => !known.Contains(m.Op)).ToList();
        sb.AppendLine($"Opcodes: {merged.Count}, davon bekannt {merged.Count - unknown.Count}, unbekannt {unknown.Count}.");
        sb.AppendLine();
        // Beim Laden einer Karte schickt das Spiel Dutzende Zustandspakete auf einmal (Inventar, Quests, Ruf …)
        var load = unknown.Where(m => m.Lifts.Count > 0 && LoadEvents.Contains(m.Lifts[0].Key)).ToList();
        var marked = all.Values.SelectMany(c => c.Marks).GroupBy(m => m.Key).OrderBy(g => g.Key).ToList();
        if (marked.Count > 0)
        {
            sb.AppendLine("## Marken (Paket-ABC und F8)");
            sb.AppendLine($"Seltene Opcodes seit der vorigen Marke (höchstens {MarkWindow} s); Zahl = bei wie vielen Wiederholungen dabei. Fett = unbekannt.");
            sb.AppendLine();
            foreach (var g in marked)
            {
                var runs = g.SelectMany(x => x.Value).ToList();
                var ops = runs.SelectMany(r => r).GroupBy(o => o).OrderByDescending(o => o.Count()).ThenBy(o => o.Key)
                    .Select(o => $"{(known.Contains(o.Key) ? o.Key : $"**{o.Key}**")}{(runs.Count > 1 ? $" {o.Count()}/{runs.Count}" : "")}").Take(12);
                sb.AppendLine($"- {g.Key}: {string.Join(", ", ops)}");
            }
            sb.AppendLine();
        }
        sb.AppendLine("## Unbekannte Opcodes mit klarem Anlass");
        sb.AppendLine("Kommen deutlich gehäuft um ein erkanntes Ereignis (Fenster −2…+3 s). Die besten Kandidaten zum Entschlüsseln.");
        sb.AppendLine();
        if (load.Count > 0)
            sb.AppendLine($"- Beim Kartenwechsel ({load.Count} Opcodes, Zustand nach dem Laden): " + string.Join(", ", load.OrderBy(m => m.Op).Select(m => $"{m.Op} ({m.Count}×)")));
        foreach (var m in unknown.Where(m => m.Lifts.Count > 0 && !load.Contains(m)).OrderByDescending(m => m.Lifts[0].Lift))
            sb.AppendLine($"- **{m.Op}** ({m.Count}×, Länge {string.Join("/", m.Lengths)}): " + string.Join("; ", m.Lifts.Take(3).Select(l => $"{l.Key} {l.Hits}/{l.Events} ({l.Lift:0}× häufiger)"))
                + Hints(m.Self, m.Map, m.Samples));
        sb.AppendLine();
        sb.AppendLine("## Unbekannte Opcodes mit deiner Entity-Id oder der Karten-Id");
        foreach (var m in unknown.Where(m => m.Self > 0 || m.Map > 0).OrderByDescending(m => m.Count))
            sb.AppendLine($"- {m.Op} ({m.Count}×, Länge {string.Join("/", m.Lengths)}){Hints(m.Self, m.Map, m.Samples)}");
        sb.AppendLine();
        sb.AppendLine("## Seltene unbekannte Opcodes (höchstens 30×), mit nächstem Ereignis");
        foreach (var m in unknown.Where(m => m.Count <= 30).OrderBy(m => m.Count))
            sb.AppendLine($"- {m.Op} ({m.Count}×, Länge {string.Join("/", m.Lengths)}): {string.Join(", ", m.Rare.Take(6))}");
        sb.AppendLine();
        sb.AppendLine("## Alle unbekannten Opcodes nach Menge");
        sb.AppendLine("| Opcode | Anzahl | /Std. | Mitschnitte | Länge | Takt | Inhalt |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var m in unknown.OrderByDescending(m => m.Count))
            sb.AppendLine($"| {m.Op} | {m.Count} | {(hours > 0 ? m.Count / hours : 0):0} | {m.Captures} | {string.Join("/", m.Lengths)} | {(m.Period is int p ? $"alle {p} s" : "")} | {(m.Constant ? "immer gleich" : "")} |");
        return sb.ToString();
    }

    private static string Hints(int self, int map, int samples) =>
        (self > 0 ? $", enthält deine Entity-Id ({self}/{samples})" : "") + (map > 0 ? $", enthält die Karten-Id ({map}/{samples})" : "");
}
