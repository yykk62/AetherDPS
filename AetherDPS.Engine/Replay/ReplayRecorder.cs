using AetherDPS.Engine.Radar;
using AionDpsMeter.Services.PacketCapture;
using AionDpsMeter.Services.PacketProcessing.Routing;
using AionDpsMeter.Services.Services.Entity;
using AionDpsMeter.Services.Services.Session;

namespace AetherDPS.Engine.Replay;

/// <summary>
/// Zeichnet in Instanzen (Dungeons) alles fürs Replay auf und speichert es beim Verlassen unter <c>Replays</c>:
/// Positionen aller Einheiten (<c>0x371A/B/C</c>, eigene <c>0x373C</c>, Wirker-Ort aus Effekten <c>0x382A/B</c>),
/// Skill-Nutzungen (<c>0x3802</c>), Treffer mit Schaden (RawDamage), Tode, Boss-Leben (<c>0x8D00</c>) und Stagger
/// (<c>0xE005</c>). Die Versuche (Kill/Wipe) ergeben sich am Ende aus den Kämpfen mit Bossen. Sendet nichts.
/// </summary>
public sealed class ReplayRecorder
{
    private const ushort OpRemainHp = 0x8D00;
    /// <summary>Positionen je Einheit höchstens so oft speichern (Bewegung kommt bis zu 10×/s).</summary>
    private const int MinStepMs = 250;
    /// <summary>Kampfpause, ab der ein neuer Versuch beginnt.</summary>
    public const int AttemptGapMs = 20_000;
    /// <summary>So oft wird eine laufende Aufnahme zwischengespeichert (Absturz, Spiel- oder Meter-Ende im Dungeon).</summary>
    public const int AutosaveMs = 60_000;

    private readonly Lock gate = new();
    private readonly EntityTracker entities;
    private readonly SelfIdentity self;
    private readonly ZoneTracker zone;
    private readonly MeterSettings settings;
    private readonly string folder;
    private FightReplay? current;
    private long startMs;
    private long now;
    private readonly Dictionary<int, int> lastPos = [];
    private readonly Dictionary<int, ReplayActor> known = [];
    private int lastAutosave;
    /// <summary>Schreiben der Dateien (Zwischenstand im Hintergrund, Abschluss) nacheinander; ein Zwischenstand überschreibt nie den Abschluss.</summary>
    private readonly Lock fileGate = new();
    private readonly HashSet<string> finished = [];

    public ReplayRecorder(PacketDispatchService dispatch, TcpStreamBuffer stream, CombatSessionManager sessions, EntityTracker entities,
        SelfIdentity self, ZoneTracker zone, MeterSettings settings, MeterOptions options)
    {
        this.entities = entities;
        this.self = self;
        this.zone = zone;
        this.settings = settings;
        folder = Path.Combine(options.DataDir, "Replays");
        stream.RawDataAdded += (_, _, at) => Volatile.Write(ref now, at);
        var previous = dispatch.Observer;
        dispatch.Observer = (opcode, data) =>
        {
            previous?.Invoke(opcode, data);
            Handle(opcode, data);
        };
        sessions.RawDamage += OnDamage;
        entities.EntityDied += OnDied;
        zone.Changed += inInstance =>
        {
            if (inInstance && Enabled) Begin();
            else if (!inInstance) Finish(save: true);
        };
    }

    /// <summary>Auch außerhalb von Instanzen aufzeichnen (Auswertung von Mitschnitten).</summary>
    public bool Always { get; set; }

    /// <summary>Aufzeichnen überhaupt (die App schaltet es nur in Vorschau-Builds ein).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Laufende Aufnahme jede Minute zwischenspeichern (die Kommandozeile braucht das nicht).</summary>
    public bool Autosave { get; set; } = true;

    /// <summary>Zuletzt gespeichertes Replay (Datei), für die Oberfläche.</summary>
    public string? LastSaved { get; private set; }

    public event Action<string>? Saved;

    public bool IsRecording { get { lock (gate) return current is not null; } }

    public static string Folder(MeterOptions options) => Path.Combine(options.DataDir, "Replays");

    private int Ms()
    {
        long at = Volatile.Read(ref now);
        if (at == 0) at = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        return (int)Math.Max(0, at - startMs);
    }

    private void Begin()
    {
        lock (gate)
        {
            if (current is not null) FinishLocked(save: true);
            long at = Volatile.Read(ref now);
            startMs = at > 0 ? at : DateTimeOffset.Now.ToUnixTimeMilliseconds();
            current = new FightReplay
            {
                Start = DateTimeOffset.FromUnixTimeMilliseconds(startMs).LocalDateTime,
                MapId = zone.MapId,
            };
            lastPos.Clear();
            known.Clear();
            lastAutosave = 0;
        }
    }

    private void EnsureStarted()
    {
        if (current is null && (Always || zone.InInstance)) Begin();
    }

    private void Handle(ushort opcode, byte[] data)
    {
        lock (gate)
        {
            if (!Enabled) return;
            if (current is null)
            {
                if (!(Always || zone.InInstance)) return;
                Begin();
            }
            var r = current!;
            int ms = Ms();
            switch (opcode)
            {
                case RadarPackets.OpStop or RadarPackets.OpStart or RadarPackets.OpMove:
                    if (RadarPackets.ParseMove(opcode, data) is { } m) AddPos(ms, m.Entity, m.X, m.Y, force: m.Kind != RadarMove.Move);
                    break;
                case Pets.OpPosition:
                    if (Pets.ParsePosition(data) is { } p) AddPos(ms, (int)p.Entity, (float)p.X, (float)p.Y, force: true);
                    break;
                case Pets.OpEffectOn or Pets.OpEffectRenewed:
                    if (Pets.ParseEffectCaster(data, opcode == Pets.OpEffectRenewed) is { } e) AddPos(ms, (int)e.Caster, (float)e.X, (float)e.Y, force: false);
                    break;
                case RadarPackets.OpSkill:
                    if (RadarPackets.ParseSkill(data) is { } s) r.Casts.Add(new ReplayCast(ms, s.Entity, s.Code));
                    break;
                case OpRemainHp:
                    if (ParseHp(data) is { } hp) r.Hp.Add(new ReplayHp(ms, hp.Entity, hp.Hp));
                    break;
                case StaggerTracker.OpStagger:
                    if (StaggerTracker.TryParse(data, out int boss, out int kind, out int max, out int cur, out int state))
                        r.Stagger.Add(new ReplayStagger(ms, boss, max, cur, state, Broken: kind == 0 && max == 0));
                    break;
                case ZoneTracker.OpMapLoad:
                    if (ZoneTracker.ParseMapId(data) is int map && map > 0) r.MapId = map;
                    break;
            }
            if (Autosave && ms - lastAutosave >= AutosaveMs)
            {
                lastAutosave = ms;
                // Kopie unter der Sperre (schnell), Schreiben im Hintergrund
                var copy = Snapshot(r, ms);
                if (copy.Attempts.Count > 0) ThreadPool.QueueUserWorkItem(_ => Write(copy, final: false));
            }
        }
    }

    private FightReplay Snapshot(FightReplay r, int ms)
    {
        var copy = new FightReplay
        {
            Start = r.Start, MapId = r.MapId, LengthMs = ms,
            Positions = [.. r.Positions], Hits = [.. r.Hits], Casts = [.. r.Casts], Deaths = [.. r.Deaths], Hp = [.. r.Hp], Stagger = [.. r.Stagger],
        };
        Complete(copy);
        return copy;
    }

    /// <summary>Namen auflösen, Versuche bilden, Dungeon benennen.</summary>
    private void Complete(FightReplay r)
    {
        ResolveActors(r);
        r.Attempts = FindAttempts(r);
        r.Dungeon = (r.MapId >= 600_000 ? GameText.DungeonName(r.MapId) : null) ?? "";
    }

    private string FileFor(FightReplay r) => Path.Combine(folder, $"{r.Start:yyyyMMdd_HHmmss}_{r.MapId}.json");

    private bool Write(FightReplay r, bool final)
    {
        var file = FileFor(r);
        lock (fileGate)
        {
            if (!final && finished.Contains(file)) return false;
            try
            {
                r.Save(file);
                if (final) finished.Add(file);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    private void AddPos(int ms, int entity, float x, float y, bool force)
    {
        if (!force && lastPos.TryGetValue(entity, out int last) && ms - last < MinStepMs) return;
        lastPos[entity] = ms;
        current!.Positions.Add(new ReplayPos(ms, entity, x, y));
    }

    private void OnDamage(int target, int actor, int skill, long damage)
    {
        lock (gate)
        {
            if (!Enabled || (current is null && !(Always || zone.InInstance))) return;
            EnsureStarted();
            // Beschwörungen zählen für ihren Besitzer
            if (entities.GetSummonOwner(actor) is int owner) actor = owner;
            current!.Hits.Add(new ReplayHit(Ms(), actor, target, skill, damage));
        }
    }

    private void OnDied(int entity)
    {
        lock (gate)
        {
            if (current is null) return;
            current.Deaths.Add(new ReplayDeath(Ms(), entity));
        }
    }

    /// <summary>Aufzeichnung abschließen: Namen auflösen, Versuche bilden, speichern (wenn es Bosskämpfe gab).</summary>
    public FightReplay? Finish(bool save)
    {
        lock (gate) return FinishLocked(save);
    }

    private FightReplay? FinishLocked(bool save)
    {
        var r = current;
        current = null;
        if (r is null) return null;
        r.LengthMs = Ms();
        Complete(r);
        if (save && r.Attempts.Count > 0 && Write(r, final: true))
        {
            LastSaved = FileFor(r);
            Saved?.Invoke(LastSaved);
        }
        return r;
    }

    private void ResolveActors(FightReplay r)
    {
        var ids = r.Positions.Select(p => p.Actor).Concat(r.Hits.SelectMany(h => new[] { h.Actor, h.Target }))
            .Concat(r.Casts.Select(c => c.Actor)).Concat(r.Deaths.Select(d => d.Actor)).Concat(r.Hp.Select(h => h.Actor)).Distinct();
        foreach (var id in ids)
        {
            if (entities.GetPlayerEntity(id) is { IsIdentified: true } p)
            {
                bool user = p.IsUser || id == self.SelfId;
                int cls = (int)(p.CharacterClass?.Id ?? 0);
                if (cls == 0 && user) cls = settings.CharacterClassId;   // eigene Klasse aus den Einstellungen, falls der Meter sie nicht sah
                r.Actors.Add(new ReplayActor(id, user && !string.IsNullOrEmpty(settings.CharacterName) ? settings.CharacterName! : p.Name,
                    true, user, cls, 0, false, 0));
            }
            else if (entities.GetTargetMob(id) is { } m)
                r.Actors.Add(new ReplayActor(id, m.Name, false, false, 0, m.MobCode, m.IsBoss, m.HpTotal));
        }
    }

    /// <summary>
    /// Versuche: Kämpfe zwischen Spielern und einem Boss, getrennt durch Pausen über <see cref="AttemptGapMs"/>.
    /// Kill = der Boss stirbt im Versuch, sonst Wipe/Reset.
    /// </summary>
    public static List<ReplayAttempt> FindAttempts(FightReplay r)
    {
        var players = r.Actors.Where(a => a.IsPlayer).Select(a => a.Id).ToHashSet();
        var bosses = r.Actors.Where(a => a.IsBoss).ToDictionary(a => a.Id);
        var found = new List<ReplayAttempt>();
        foreach (var (id, boss) in bosses)
        {
            var times = r.Hits.Where(h => (h.Actor == id && players.Contains(h.Target)) || (h.Target == id && players.Contains(h.Actor)))
                .Select(h => h.Ms).OrderBy(t => t).ToList();
            if (times.Count < 5) continue;
            // Reset des Bosses (Leben springt um mehr als 30 % nach oben) beendet einen Versuch, auch ohne lange Pause
            // (Höchstwert aus den Paketen, die gemeldete Max-HP stimmt nicht immer; Reset = zurück auf fast voll)
            var resets = new List<int>();
            long max = MaxHp(r, id);
            long? prevHp = null;
            foreach (var h in r.Hp.Where(h => h.Actor == id))
            {
                if (prevHp is long p && max > 0 && h.Hp - p > max * 0.3 && h.Hp >= max * 0.9) resets.Add(h.Ms);
                prevHp = h.Hp;
            }
            int start = times[0], last = times[0];
            void Close(int end)
            {
                var death = r.Deaths.FirstOrDefault(d => d.Actor == id && d.Ms >= start - 1_000 && d.Ms <= end + 5_000);
                bool kill = death != default;
                found.Add(new ReplayAttempt(0, start, kill ? death.Ms : end + 2_000, kill, id, boss.Name));
            }
            foreach (var t in times.Skip(1))
            {
                if (t - last > AttemptGapMs || resets.Any(x => x > last && x <= t))
                {
                    Close(last);
                    start = t;
                }
                last = t;
            }
            Close(last);
        }
        return found.OrderBy(a => a.StartMs).Select((a, i) => a with { Index = i + 1 }).ToList();
    }

    /// <summary>Volles Leben eines Mobs: das größere aus gemeldetem Höchstwert und höchstem gesehenen Wert.</summary>
    public static long MaxHp(FightReplay r, int id)
    {
        long seen = r.Hp.Where(h => h.Actor == id).Select(h => h.Hp).DefaultIfEmpty(0).Max();
        return Math.Max(r.Actor(id)?.MaxHp ?? 0, seen);
    }

    private static (int Entity, long Hp)? ParseHp(byte[] data)
    {
        // wie RATmeters RemainHpProcessor: Einheit, drei VarInts, dann u64 Leben
        int p = 0;
        if (!VarInt(data, ref p, out _)) return null;
        p += 2;
        if (!VarInt(data, ref p, out int entity)) return null;
        for (int i = 0; i < 3; i++) if (!VarInt(data, ref p, out _)) return null;
        if (p + 8 > data.Length) return null;
        long hp = (long)BitConverter.ToUInt64(data, p);
        return hp is >= 0 and < 1_000_000_000_000 ? (entity, hp) : null;
    }

    private static bool VarInt(byte[] data, ref int p, out int value)
    {
        value = 0;
        for (int shift = 0; shift < 35 && p < data.Length; shift += 7)
        {
            byte b = data[p++];
            value |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
        }
        return false;
    }
}
