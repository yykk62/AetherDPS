using System.Text.Encodings.Web;
using System.Text.Json;
using AionDpsMeter.Services.Services.Entity;

namespace AetherDPS.Engine;

/// <summary>Ein PvP-Tod: du bist gestorben (<see cref="YouDied"/>) oder hast ihn getötet.</summary>
public sealed record PvpEvent(DateTime At, bool YouDied, int SkillCode, int MapId);

/// <summary>Ein Gegner mit Bilanz. Name + Server sind der Schlüssel.</summary>
public sealed class PvpOpponent
{
    public string Name { get; set; } = "";
    public int ServerId { get; set; }
    public int ClassId { get; set; }
    public string? Guild { get; set; }
    public int KilledYou { get; set; }
    public int KilledByYou { get; set; }
    public DateTime First { get; set; }
    public DateTime Last { get; set; }
    public List<PvpEvent> Events { get; set; } = [];
}

/// <summary>
/// PvP-Bilanz je Gegner (Wunsch 18.10.2026 nach dem ersten Abyss-Besuch: man trifft an denselben Spots immer dieselben
/// Leute). Aus dem Todes-Paket (<see cref="KillFeed"/>): stirbst du durch einen Spieler, steht sein Name und Server
/// direkt drin; tötest du einen Spieler, kommt der Name aus dem Erscheinen-Paket. Lokal in <c>pvp.json</c>, nichts geht
/// nach außen. Nur Vorschau-Builds zeigen es an (Kämpfe → PvP).
/// </summary>
public sealed class PvpLog
{
    private const int MaxEvents = 40, MaxOpponents = 2000;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string file;
    private readonly SelfIdentity self;
    private readonly EntityTracker entities;
    private readonly ZoneTracker zones;
    private readonly Lock gate = new();
    private State state;

    public PvpLog(MeterOptions options, KillFeed feed, SelfIdentity self, EntityTracker entities, ZoneTracker zones)
        : this(Path.Combine(options.DataDir, "pvp.json"), feed, self, entities, zones) { }

    public PvpLog(string file, KillFeed feed, SelfIdentity self, EntityTracker entities, ZoneTracker zones)
    {
        this.file = file;
        this.self = self;
        this.entities = entities;
        this.zones = zones;
        state = Load(file);
        feed.Killed += OnKilled;
    }

    public event EventHandler? Changed;

    /// <summary>Gegner, zuletzt getroffene zuerst.</summary>
    public IReadOnlyList<PvpOpponent> Opponents
    {
        get { lock (gate) return state.Opponents.Values.OrderByDescending(o => o.Last).ToList(); }
    }

    /// <summary>Getötete Spieler, deren Namen das Spiel nicht geschickt hat.</summary>
    public int UnnamedKills { get { lock (gate) return state.UnnamedKills; } }

    /// <summary>Tode durch NPCs in PvP-Gebieten zählen nicht hierher (die stehen im Todes-Rückblick).</summary>
    private void OnKilled(KillInfo kill)
    {
        if (self.SelfId is not int me || !kill.HasKiller || kill.VictimId == kill.KillerId) return;
        if (kill.VictimId == me && kill.KillerIsPlayer)
            Add(kill.KillerName!, kill.KillerServerId, ClassOf(kill.SkillCode), kill.KillerGuild, youDied: true, kill);
        else if (kill.KillerId == me && entities.GetPlayerEntity(kill.VictimId) is { IsUser: false } victim)
        {
            if (!victim.IsIdentified || victim.Name.StartsWith("Player_", StringComparison.Ordinal))
            {
                lock (gate) state.UnnamedKills++;
                Save();
                Changed?.Invoke(this, EventArgs.Empty);
                return;
            }
            int server = victim.ServerId > 0 ? victim.ServerId
                : victim.ServerName.StartsWith('#') && int.TryParse(victim.ServerName.AsSpan(1), out var id) ? id : 0;
            Add(victim.Name, server, (int)(victim.CharacterClass?.Id ?? 0), null, youDied: false, kill);
        }
    }

    /// <summary>Klasse aus dem Skill-Code (Spieler-Skills beginnen mit der Klasse: 14080340 = Waldläufer).</summary>
    public static int ClassOf(int skillCode) => skillCode / 1_000_000 is var c and >= 10 and <= 19 ? c : 0;

    private void Add(string name, int serverId, int classId, string? guild, bool youDied, KillInfo kill)
    {
        lock (gate)
        {
            var key = $"{serverId}|{name}".ToLowerInvariant();
            if (!state.Opponents.TryGetValue(key, out var o))
                state.Opponents[key] = o = new PvpOpponent { Name = name, ServerId = serverId, First = kill.At };
            if (classId > 0) o.ClassId = classId;
            if (guild is not null) o.Guild = guild;
            if (youDied) o.KilledYou++; else o.KilledByYou++;
            o.Last = kill.At;
            o.Events.Add(new PvpEvent(kill.At, youDied, kill.SkillCode, zones.MapId));
            if (o.Events.Count > MaxEvents) o.Events.RemoveRange(0, o.Events.Count - MaxEvents);
            if (state.Opponents.Count > MaxOpponents)
                foreach (var old in state.Opponents.OrderBy(x => x.Value.Last).Take(state.Opponents.Count - MaxOpponents).ToList())
                    state.Opponents.Remove(old.Key);
        }
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static State Load(string file)
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<State>(File.ReadAllText(file), Json) is { } loaded) return loaded;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new State();
    }

    private void Save()
    {
        try
        {
            string text;
            lock (gate) text = JsonSerializer.Serialize(state, Json);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class State
    {
        public Dictionary<string, PvpOpponent> Opponents { get; set; } = [];
        public int UnnamedKills { get; set; }
    }
}
