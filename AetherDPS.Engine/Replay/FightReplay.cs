using System.Text.Json;
using System.Text.Json.Serialization;

namespace AetherDPS.Engine.Replay;

/// <summary>Wer im Replay vorkommt: Spieler (mit Klasse) oder Mob (mit Code, Boss ja/nein).</summary>
public sealed record ReplayActor(int Id, string Name, bool IsPlayer, bool IsUser, int ClassId, int MobCode, bool IsBoss, long MaxHp);

/// <summary>Position zu einem Zeitpunkt (ms seit Beginn, Weltkoordinaten, 100 = 1 m).</summary>
public readonly record struct ReplayPos(int Ms, int Actor, float X, float Y);

/// <summary>Treffer: wer, wen, mit welchem Skill, wie viel. Skill 0 = normaler Angriff eines Mobs.</summary>
public readonly record struct ReplayHit(int Ms, int Actor, int Target, int Skill, long Damage);

/// <summary>Skill benutzt (auch ohne Treffer) – für die Zeitleiste der Boss-Fähigkeiten.</summary>
public readonly record struct ReplayCast(int Ms, int Actor, int Skill);

public readonly record struct ReplayDeath(int Ms, int Actor);

/// <summary>Leben eines Mobs (Rest-HP).</summary>
public readonly record struct ReplayHp(int Ms, int Actor, long Hp);

/// <summary>Stagger-Leiste: Zustand 3 = angekündigt, 2 = läuft, 0/1 = vorbei; gebrochen = <see cref="Broken"/>.</summary>
public readonly record struct ReplayStagger(int Ms, int Boss, int Max, int Current, int State, bool Broken);

/// <summary>Ein Versuch an einem Boss: von der ersten Berührung bis Kill oder Wipe/Reset.</summary>
public sealed record ReplayAttempt(int Index, int StartMs, int EndMs, bool Kill, int Boss, string BossName)
{
    public TimeSpan Duration => TimeSpan.FromMilliseconds(EndMs - StartMs);
}

/// <summary>
/// Aufzeichnung eines Dungeon-Besuchs für das Replay von oben: wer, wo, wann, welche Boss-Fähigkeit wen traf,
/// Stagger, Tode, Boss-Leben, eingeteilt in Versuche. Bleibt lokal im Datenordner (<c>Replays</c>), enthält
/// Namen der Mitspieler und wird wie Mitschnitte nie geteilt.
/// </summary>
public sealed class FightReplay
{
    public int Version { get; set; } = 1;
    public DateTime Start { get; set; }
    public int MapId { get; set; }
    public string Dungeon { get; set; } = "";
    public int LengthMs { get; set; }
    public List<ReplayActor> Actors { get; set; } = [];
    public List<ReplayPos> Positions { get; set; } = [];
    public List<ReplayHit> Hits { get; set; } = [];
    public List<ReplayCast> Casts { get; set; } = [];
    public List<ReplayDeath> Deaths { get; set; } = [];
    public List<ReplayHp> Hp { get; set; } = [];
    public List<ReplayStagger> Stagger { get; set; } = [];
    public List<ReplayAttempt> Attempts { get; set; } = [];

    [JsonIgnore] public IEnumerable<ReplayActor> Players => Actors.Where(a => a.IsPlayer);
    public ReplayActor? Actor(int id) => Actors.FirstOrDefault(a => a.Id == id);

    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(this, Json));
    }

    public static FightReplay? Load(string file)
    {
        try { return JsonSerializer.Deserialize<FightReplay>(File.ReadAllText(file), Json); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Position eines Spielers/Mobs zum Zeitpunkt (letzte bekannte, höchstens <paramref name="maxAge"/> ms alt).</summary>
    public (float X, float Y)? PositionAt(int actor, int ms, int maxAge = 15_000)
    {
        var track = Track(actor);
        int i = UpperBound(track, ms) - 1;
        if (i < 0 || ms - track[i].Ms > maxAge) return null;
        // zwischen zwei Punkten gleiten lassen, wenn der nächste nah ist
        if (i + 1 < track.Count && track[i + 1].Ms - track[i].Ms is > 0 and < 3_000)
        {
            float f = (ms - track[i].Ms) / (float)(track[i + 1].Ms - track[i].Ms);
            return (track[i].X + (track[i + 1].X - track[i].X) * f, track[i].Y + (track[i + 1].Y - track[i].Y) * f);
        }
        return (track[i].X, track[i].Y);
    }

    /// <summary>Weg eines Spielers in einem Zeitfenster.</summary>
    public IEnumerable<ReplayPos> TrackBetween(int actor, int fromMs, int toMs) => Track(actor).Where(p => p.Ms >= fromMs && p.Ms <= toMs);

    public long? HpAt(int actor, int ms)
    {
        ReplayHp? last = null;
        foreach (var h in Hp)
        {
            if (h.Ms > ms) break;
            if (h.Actor == actor) last = h;
        }
        return last?.Hp;
    }

    private Dictionary<int, List<ReplayPos>>? tracks;

    private List<ReplayPos> Track(int actor)
    {
        tracks ??= Positions.GroupBy(p => p.Actor).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Ms).ToList());
        return tracks.TryGetValue(actor, out var t) ? t : [];
    }

    private static int UpperBound(List<ReplayPos> list, int ms)
    {
        int lo = 0, hi = list.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (list[mid].Ms <= ms) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
}
