using System.Text.Json;
using AionDpsMeter.Services.PacketCapture;
using AionDpsMeter.Services.PacketProcessing.Routing;
using AionDpsMeter.Services.Services.Entity;

namespace AetherDPS.Engine.Radar;

/// <summary>Ein Eintrag der Rangliste: Momentaufnahme eines Spielers mit Bewertung.</summary>
public sealed record RadarEntry(
    string Name, string Server, int ClassId, string ClassName, BotVerdict Verdict, int Trend, DateTime FirstSeen, DateTime LastSeen,
    TimeSpan Streak, TimeSpan Today, int LongDays, bool Present, IReadOnlyList<RadarPoint> Path, int Skills)
{
    /// <summary>Spieler, mit denen er eine Gruppe bildet (<see cref="BotGroups"/>), der stärkste Bezug zuerst.</summary>
    public IReadOnlyList<string> Partners { get; init; } = [];
    /// <summary>Karte, auf der er zuletzt erschien (0 = unbekannt).</summary>
    public int MapId { get; init; }
    /// <summary>Gemeinsame feste Punkte mit dem stärksten Partner; ab <see cref="BotGroups.MinSharedSpots"/> eine Bot-Gruppe, darunter nur „zusammen unterwegs“.</summary>
    public int SharedSpots { get; init; }
    public bool IsBotGroup => Partners.Count > 0 && SharedSpots >= BotGroups.MinSharedSpots;
    /// <summary>Die gemeinsamen festen Punkte mit dem stärksten Partner (für die Karte).</summary>
    public IReadOnlyList<(float X, float Y)> SharedSpotPoints { get; init; } = [];
    /// <summary>Laufwege der ersten Partner, um sie im Laufweg mitzuzeichnen.</summary>
    public IReadOnlyList<IReadOnlyList<RadarPoint>> PartnerPaths { get; init; } = [];
}

/// <summary>
/// Bot-Radar: liest passiv mit, wer in der Nähe ist, wie er läuft und wann er Skills nutzt, und bewertet das mit
/// <see cref="BotScore"/>. Sendet nie etwas und meldet nie selbst. Spielernamen und Laufwege bleiben auf dem Rechner:
/// Wege nur im Speicher (3 Std.), im Datenordner (<c>radar.json</c>) nur Name, Server, Minuten je Tag und die höchste Bewertung.
/// </summary>
public sealed class BotRadar
{
    public static readonly TimeSpan Keep = TimeSpan.FromHours(3);
    /// <summary>Ab so vielen Minuten an einem Tag zählt der Tag als „lang“.</summary>
    public const int LongDayMinutes = 6 * 60;

    private readonly Lock gate = new();
    private readonly EntityTracker entities;
    private readonly SelfIdentity self;
    private readonly ZoneTracker? zone;
    private readonly string? file;
    private readonly Dictionary<string, RadarPlayer> players = [];
    private readonly Dictionary<int, RadarPlayer> byEntity = [];
    private readonly Dictionary<int, RadarPacketsSpawn> pending = [];
    private Dictionary<string, Saved> saved = [];
    private long now;
    private long lastSave;
    private Dictionary<RadarPlayer, GroupInfo>? groups;
    private const ushort OpSelfInfo = 0x3633;
    private int selfEntity;
    private (long Ms, float X, float Y)? selfPos;
    private readonly List<double> sight = [];
    private long groupsAt;
    private bool dirty;

    private sealed record RadarPacketsSpawn(RadarPackets.Spawn Spawn, long Ms, int Tries);

    public sealed class Saved
    {
        public string Name { get; set; } = "";
        public string Server { get; set; } = "";
        public DateTime First { get; set; }
        public DateTime Last { get; set; }
        public int Best { get; set; }
        public Dictionary<string, int> Minutes { get; set; } = [];
    }

    public BotRadar(PacketDispatchService dispatch, TcpStreamBuffer stream, EntityTracker entities, SelfIdentity self, ZoneTracker zone, MeterOptions options)
        : this(dispatch, stream, entities, self, Path.Combine(options.DataDir, "radar.json"), zone) { }

    public BotRadar(PacketDispatchService dispatch, TcpStreamBuffer stream, EntityTracker entities, SelfIdentity self, string? file, ZoneTracker? zone = null)
    {
        this.entities = entities;
        this.self = self;
        this.zone = zone;
        this.file = file;
        Load();
        stream.RawDataAdded += (_, _, at) => Volatile.Write(ref now, at);
        var previous = dispatch.Observer;
        dispatch.Observer = (opcode, data) =>
        {
            previous?.Invoke(opcode, data);
            if (Enabled) Handle(opcode, data);
        };
    }

    /// <summary>Radar an (Standard) oder pausiert. Pausiert verwirft es nichts, es sammelt nur nicht weiter.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Uhrzeit der Pakete (live = jetzt, im Mitschnitt = Aufnahmezeit).</summary>
    public DateTime Now => Volatile.Read(ref now) is var ms and > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : DateTime.Now;

    public int Count { get { lock (gate) return players.Count; } }

    /// <summary>
    /// Andere Spieler, die in den letzten <paramref name="window"/> gesehen wurden, ohne Instanzen.
    /// Nur eine Zahl, keine Namen (für die Auslastung in den Community-Daten).
    /// </summary>
    public int NearbyCount(TimeSpan window)
    {
        lock (gate)
        {
            long ms = Volatile.Read(ref now) is var n and > 0 ? n : DateTimeOffset.Now.ToUnixTimeMilliseconds();
            long from = ms - (long)window.TotalMilliseconds;
            return players.Values.Count(p => p.LastMs >= from && !p.InInstance);
        }
    }

    /// <summary>Letzte bekannte eigene Position (Welt) und wann sie kam; null nach Kartenwechsel, bis eine neue kommt.</summary>
    public (float X, float Y, DateTime At)? SelfPosition
    {
        get { lock (gate) return selfPos is { } p ? (p.X, p.Y, Local(p.Ms)) : null; }
    }

    /// <summary>
    /// Sichtweite in Metern: der weiteste Abstand, in dem ein anderer Spieler gesehen wurde (zweitgrößter Wert, gegen
    /// Ausreißer), gemessen nur bei frischer eigener Position. Weiter schickt der Server nichts – EU-Aufnahme 14.10.: 116 m.
    /// Ab 20 Messungen, sonst null.
    /// </summary>
    public (double Meters, int Samples)? SightRadius
    {
        get
        {
            lock (gate)
            {
                if (sight.Count < 20) return null;
                var top = sight.OrderByDescending(d => d).Take(2).ToList();
                return (top[^1], sight.Count);
            }
        }
    }

    private void MeasureSight(float x, float y, long ms)
    {
        if (selfPos is not { } me || ms - me.Ms > 3_000) return;   // eigene Position kommt selten, nur frische zählt
        double d = Math.Sqrt(Math.Pow(x - me.X, 2) + Math.Pow(y - me.Y, 2)) / 100;
        if (d > 400) return;   // Teleport oder veraltete Position
        sight.Add(d);
        if (sight.Count > 3_000) sight.RemoveRange(0, 1_000);
    }

    /// <summary>
    /// Schlüssel eines Spielers: nur der Name. Den Server rät der Meter aus zwei passenden Bytes im Paket
    /// (<c>FindServerId</c> in RATmeter) – live oft falsch, z. B. „anderer Server“ mitten in Verteron, wo alle vom eigenen
    /// Server sind. Derselbe Name auf zwei Servern kommt nur in serverübergreifenden Gebieten vor und wäre dort zu verschmerzen.
    /// </summary>
    public static string KeyOf(string name, string server) => name;

    private void Handle(ushort opcode, byte[] data)
    {
        long ms = Volatile.Read(ref now);
        if (ms == 0) ms = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        lock (gate)
        {
            if (pending.Count > 0) Resolve(ms);
            switch (opcode)
            {
                case RadarPackets.OpStop or RadarPackets.OpStart or RadarPackets.OpMove:
                    if (RadarPackets.ParseMove(opcode, data) is { } move && byEntity.TryGetValue(move.Entity, out var mover))
                    {
                        mover.Add(new RadarPoint(ms, move.X, move.Y, move.Z, move.Kind));
                        MeasureSight(move.X, move.Y, ms);
                    }
                    break;
                case RadarPackets.OpDamage:
                    // Skill-Folge nur aus Treffern: Bewegungs-Skills (Sprint, Flügel) machen keinen Schaden
                    if (RadarPackets.ParseHit(data) is { } hit && byEntity.TryGetValue(hit.Entity, out var caster))
                        caster.AddSkill(ms, hit.Code);
                    break;
                case RadarPackets.OpSpawn:
                    // der Name steht erst nach diesem Paket im EntityTracker (der Prozessor läuft nach dem Beobachter)
                    if (RadarPackets.ParseSpawn(data) is { } spawn) pending[spawn.Entity] = new(spawn, ms, 0);
                    break;
                case ZoneTracker.OpMapLoad:
                    // neue Karte: Entity-Nummern werden neu vergeben, die eigene Position gilt nicht mehr
                    byEntity.Clear();
                    pending.Clear();
                    selfPos = null;
                    break;
                case OpSelfInfo:
                    // eigener Charakter (nach Login, Teleport, Dungeon): seine Entity-Nummer
                    if (RadarPackets.ParseEntity(data) is int me) selfEntity = me;
                    break;
                case Pets.OpPosition:
                    // eigene Position: der Server schickt sie nur ab und zu (Skills, Korrekturen), nie bei jedem Schritt
                    if (Pets.ParsePosition(data) is { } at && (at.Entity == self.SelfId || at.Entity == selfEntity))
                        selfPos = (ms, (float)at.X, (float)at.Y);
                    break;
            }
        }
    }

    private void Resolve(long ms)
    {
        foreach (var (entity, item) in pending.ToList())
        {
            var player = entities.GetPlayerEntity(entity);
            if (player is not { IsIdentified: true })
            {
                if (item.Tries >= 50) pending.Remove(entity);
                else pending[entity] = item with { Tries = item.Tries + 1 };
                continue;
            }
            pending.Remove(entity);
            if (player.IsUser || entity == self.SelfId || entity == selfEntity) continue;
            MeasureSight(item.Spawn.X, item.Spawn.Y, ms);
            var p = Find(player.Name, player.ServerName);
            if (byEntity.TryGetValue(entity, out var old) && old != p) old.Entity = 0;
            byEntity[entity] = p;
            p.Entity = entity;
            if (zone is { MapId: > 0 }) p.MapId = zone.MapId;   // Karte, auf der er zuletzt gesehen wurde (für die Kartenansicht)
            p.InInstance = zone?.InInstance ?? false;
            if (player.CharacterClass is { } cls) { p.ClassId = (int)cls.Id; p.ClassName = cls.Name; }
            p.Look = item.Spawn.Look.Count >= 20 ? item.Spawn.Look : p.Look;
            p.Add(new RadarPoint(item.Ms, item.Spawn.X, item.Spawn.Y, item.Spawn.Z, RadarMove.Spawn));
        }
    }

    /// <summary>
    /// Spieler zum Namen (siehe <see cref="KeyOf"/>). Vorher zählte derselbe Charakter doppelt, wenn sein Server einmal
    /// gelesen wurde und einmal nicht, und „sah aus wie“ sich selbst.
    /// </summary>
    private RadarPlayer Find(string name, string server)
    {
        if (!players.TryGetValue(KeyOf(name, server), out var p)) players[KeyOf(name, server)] = p = new RadarPlayer(name, server);
        if (!string.IsNullOrEmpty(server)) p.Server = server;   // nur zur Info, nicht angezeigt
        return p;
    }

    /// <summary>Rangliste: alle Spieler der letzten 3 Stunden, bewertet, die auffälligsten zuerst.</summary>
    public IReadOnlyList<RadarEntry> Snapshot()
    {
        long ms = Volatile.Read(ref now);
        if (ms == 0) ms = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        var result = new List<RadarEntry>();
        lock (gate)
        {
            Prune(ms);
            var list = players.Values.ToList();
            var today = Day(ms);
            if (groups is null || ms - groupsAt >= 10_000 || ms < groupsAt)
            {
                groups = BotGroups.Find(list);
                groupsAt = ms;
            }
            foreach (var p in list)
            {
                // gleicher Name = derselbe Charakter (Server fehlt oft), der zählt nicht als Doppelgänger
                int lookalikes = p.Look is null ? 0 : list.Count(o => o != p && o.Name != p.Name && RadarPackets.Similarity(p.Look, o.Look) >= 0.6);
                var mem = Remember(p, ms);
                var todayTime = TimeSpan.FromMinutes(mem.Minutes.GetValueOrDefault(today));
                int longDays = mem.Minutes.Count(d => d.Value >= LongDayMinutes);
                var group = groups.GetValueOrDefault(p) ?? GroupInfo.None;
                group = group with { Partners = group.Partners.Where(players.ContainsValue).ToList() };
                var verdict = BotScore.Evaluate(p, lookalikes, todayTime, longDays, group);
                p.Verdict = verdict;
                if (p.Scores.Count == 0 || ms - p.Scores[^1].Ms >= 30_000) p.Scores.Add((ms, verdict.Score));
                if (p.Scores.Count > 400) p.Scores.RemoveRange(0, 100);
                if (verdict.Score > mem.Best) { mem.Best = verdict.Score; dirty = true; }
                int trend = verdict.Score - (p.Scores.LastOrDefault(s => ms - s.Ms >= 5 * 60_000).Score is var before && before > 0 ? before : verdict.Score);
                result.Add(new RadarEntry(p.Name, p.Server, p.ClassId, p.ClassName, verdict, trend,
                    Local(p.FirstMs), Local(p.LastMs), p.Streak, todayTime, longDays,
                    p.Entity != 0 && ms - p.LastMs < 2 * 60_000, p.Points.ToArray(), p.Skills.Count)
                {
                    MapId = p.MapId,
                    Partners = group.Partners.Select(o => o.Name).ToList(),
                    SharedSpots = group.SharedSpots,
                    SharedSpotPoints = group.SharedSpots >= BotGroups.MinSharedSpots && group.Partners.Count > 0
                        ? BotGroups.SharedSpotPoints(p.Points, group.Partners[0].Points) : [],
                    PartnerPaths = group.Partners.Take(4).Select(o => (IReadOnlyList<RadarPoint>)o.Points.ToArray()).ToList(),
                });
            }
            if (dirty && ms - lastSave > 60_000) Save(ms);
        }
        return result.OrderByDescending(e => e.Verdict.Score).ThenByDescending(e => e.Present).ThenByDescending(e => e.Streak)
            .ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Anwesenheit in Minuten je Tag fortschreiben (aus den Zeitpunkten seit dem letzten Aufruf).</summary>
    private Saved Remember(RadarPlayer p, long ms)
    {
        if (!saved.TryGetValue(p.Key, out var mem))
            saved[p.Key] = mem = new Saved { Name = p.Name, Server = p.Server, First = Local(p.FirstMs) };
        mem.Last = Local(p.LastMs);
        // gezählt wird die laufende Anwesenheit; je Spieler die bis jetzt gezählten Minuten merken
        long counted = countedUntil.GetValueOrDefault(p.Key, p.StreakStartMs);
        if (counted < p.StreakStartMs) counted = p.StreakStartMs;
        long minutes = (p.LastMs - counted) / 60_000;
        if (minutes > 0)
        {
            var day = Day(p.LastMs);
            mem.Minutes[day] = mem.Minutes.GetValueOrDefault(day) + (int)minutes;
            countedUntil[p.Key] = counted + minutes * 60_000;
            dirty = true;
        }
        return mem;
    }

    private readonly Dictionary<string, long> countedUntil = [];

    private void Prune(long ms)
    {
        long cut = ms - (long)Keep.TotalMilliseconds;
        foreach (var (key, p) in players.ToList())
        {
            if (p.LastMs < cut)
            {
                players.Remove(key);
                if (p.Entity != 0 && byEntity.GetValueOrDefault(p.Entity) == p) byEntity.Remove(p.Entity);
                continue;
            }
            int drop = p.Points.FindIndex(pt => pt.Ms >= cut);
            if (drop > 0) p.Points.RemoveRange(0, drop);
            int dropSkills = p.Skills.FindIndex(s => s.Ms >= cut);
            if (dropSkills > 0) p.Skills.RemoveRange(0, dropSkills);
        }
    }

    /// <summary>Gespeicherte Spieler (für „früher schon gesehen“), die auffälligsten zuerst.</summary>
    public IReadOnlyList<Saved> History()
    {
        lock (gate) return saved.Values.OrderByDescending(s => s.Best).ThenByDescending(s => s.Last).ToList();
    }

    public void Clear()
    {
        lock (gate)
        {
            players.Clear();
            byEntity.Clear();
            pending.Clear();
            saved.Clear();
            countedUntil.Clear();
            groups = null;
            dirty = true;
            Save(Volatile.Read(ref now));
        }
    }

    public void Flush()
    {
        lock (gate) if (dirty) Save(Volatile.Read(ref now));
    }

    private void Load()
    {
        if (file is null || !File.Exists(file)) return;
        try { saved = JsonSerializer.Deserialize<Dictionary<string, Saved>>(File.ReadAllText(file)) ?? []; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { saved = []; }
    }

    private void Save(long ms)
    {
        dirty = false;
        lastSave = ms;
        if (file is null) return;
        // 14 Tage Minuten, 30 Tage Spieler
        var cutDay = Day(ms - 14L * 24 * 3600_000);
        var cutPlayer = Local(ms).AddDays(-30);
        foreach (var (key, s) in saved.ToList())
        {
            foreach (var d in s.Minutes.Keys.Where(d => string.CompareOrdinal(d, cutDay) < 0).ToList()) s.Minutes.Remove(d);
            if (s.Last < cutPlayer) saved.Remove(key);
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(saved));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static DateTime Local(long ms) => ms <= 0 ? DateTime.MinValue : DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
    private static string Day(long ms) => Local(Math.Max(ms, 1)).ToString("yyyy-MM-dd");
}
