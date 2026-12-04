using System.Buffers.Binary;
using System.Text.Json;
using AionDpsMeter.Services.PacketProcessing.Routing;

namespace AetherDPS.Engine;

/// <summary>Ertrag einer Tätigkeit (Riss, Dungeon-Art, offene Welt) in dieser Sitzung.</summary>
public sealed record ActivityEarnings(RunKind Kind, int Visits, TimeSpan Time, IReadOnlyDictionary<int, long> Gained);

/// <summary>Stand einer Währung in dieser Sitzung.</summary>
public sealed record CurrencyState(int Id, long Start, long Current, DateTime FirstSeen, DateTime LastChange)
{
    public long Gained => Current - Start;
}

/// <summary>
/// Währungen im Inventar (entschlüsselt am 18.10.2026 aus dem Paket-ABC und einem Raumzeit-Riss): Das Spiel führt sie
/// als Gegenstände mit Nummern 930100001…930100099. Beim Laden der Karte kommt das ganze Inventar (0x5611) mit dem
/// Stand, danach bei jeder Änderung ein Update (0x561B). In beiden steht <c>Gegenstand u32 | Anzahl i64</c>.
/// Beispiel: 930100001 (Kinah, gebunden) sank beim Kauf um 11 000; 930100031 (Kinah) steigt bei fast jedem Kill.
/// Namen in <c>GameData/currencies.json</c> (nur bestätigte), sonst „Währung &lt;nummer&gt;“. Bleibt lokal.
/// </summary>
public sealed class Currencies
{
    public const ushort OpInventory = 0x5611, OpUpdate = 0x561B;

    /// <summary>Kinah und Kinah (Gebunden); das Spiel zeigt die Summe als „Kinah (Gesamt)“ (bestätigt 18.10.2026).</summary>
    public static readonly int[] KinahParts = [930_100_031, 930_100_001];
    private const int First = 930_100_000, Last = 930_100_099;

    private static Dictionary<int, Dictionary<string, string>>? names;
    private readonly Lock gate = new();
    private readonly Dictionary<int, CurrencyState> states = [];
    private readonly ZoneTracker zones;
    private readonly Dictionary<RunKind, Dictionary<int, long>> gainedBy = [];
    private readonly Dictionary<RunKind, int> visits = [];
    private readonly Dictionary<RunKind, TimeSpan> time = [];
    private RunKind? activity;
    private DateTime activitySince;

    public Currencies(PacketDispatchService dispatch, ZoneTracker zones)
    {
        this.zones = zones;
        // Tätigkeit wechselt beim Betreten/Verlassen einer Instanz (Riss, Dungeon …); Zeit und Besuche je Tätigkeit
        zones.Changed += entered => { lock (gate) Switch(Clock(), countVisit: entered); };
        var previous = dispatch.Observer;
        dispatch.Observer = (opcode, data) =>
        {
            previous?.Invoke(opcode, data);
            if (opcode is OpInventory or OpUpdate) Apply(Parse(data), Clock());
        };
    }

    public event EventHandler? Changed;

    /// <summary>Uhr – für die Auswertung von Mitschnitten auf Paketzeit umstellbar.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    /// <summary>Alle gesehenen Währungen, die mit Bewegung in dieser Sitzung zuerst.</summary>
    public IReadOnlyList<CurrencyState> All
    {
        get { lock (gate) return states.Values.OrderByDescending(s => s.Gained != 0).ThenBy(s => s.Id).ToList(); }
    }

    /// <summary>Ertrag je Tätigkeit, die mit Zeit zuerst.</summary>
    public IReadOnlyList<ActivityEarnings> ByActivity()
    {
        var now = Clock();
        lock (gate)
        {
            var kinds = gainedBy.Keys.Union(time.Keys).Union(activity is { } a ? [a] : []).ToList();
            return kinds.Select(k => new ActivityEarnings(k, visits.GetValueOrDefault(k),
                    time.GetValueOrDefault(k) + (activity == k ? now - activitySince : TimeSpan.Zero),
                    gainedBy.TryGetValue(k, out var g) ? new Dictionary<int, long>(g) : new Dictionary<int, long>()))
                .OrderByDescending(e => e.Time).ToList();
        }
    }

    /// <summary>Aktuelle Tätigkeit abschließen und die neue beginnen (unter gate).</summary>
    private void Switch(DateTime now, bool countVisit)
    {
        if (activity is { } old && states.Count > 0) time[old] = time.GetValueOrDefault(old) + (now - activitySince);
        var kind = RunCategory.OfMap(zones.MapId, zones.InInstance);
        if (countVisit && kind != RunKind.World) visits[kind] = visits.GetValueOrDefault(kind) + 1;
        activity = kind;
        activitySince = now;
    }

    /// <summary>Gegenstand u32 im Bereich der Währungen, direkt gefolgt von der Anzahl als i64.</summary>
    public static List<(int Id, long Amount)> Parse(byte[] data)
    {
        var found = new List<(int, long)>();
        for (int i = 3; i + 12 <= data.Length; i++)
        {
            int id = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i));
            if (id < First || id > Last) continue;
            long amount = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(i + 4));
            if (amount is < 0 or > 1_000_000_000_000) continue;
            found.Add((id, amount));
            i += 11;
        }
        return found;
    }

    private void Apply(List<(int Id, long Amount)> items, DateTime now)
    {
        if (items.Count == 0) return;
        bool changed = false;
        lock (gate)
            foreach (var (id, amount) in items)
            {
                if (states.Count == 0 && activity is null) Switch(now, countVisit: false);   // Zeit zählt ab dem ersten Stand
                if (!states.TryGetValue(id, out var s)) { states[id] = new CurrencyState(id, amount, amount, now, now); changed = true; }
                else if (s.Current != amount)
                {
                    states[id] = s with { Current = amount, LastChange = now };
                    var kind = activity ?? RunKind.World;
                    if (!gainedBy.TryGetValue(kind, out var g)) gainedBy[kind] = g = [];
                    g[id] = g.GetValueOrDefault(id) + (amount - s.Current);
                    changed = true;
                }
            }
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Name in der App-Sprache, falls bestätigt; sonst null.</summary>
    public static string? Name(int id)
    {
        names ??= LoadNames();
        return names.TryGetValue(id, out var n) ? n.GetValueOrDefault(Loc.Language) ?? n.GetValueOrDefault("en") : null;
    }

    private static Dictionary<int, Dictionary<string, string>> LoadNames()
    {
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "GameData", "currencies.json");
            if (File.Exists(file))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                return doc.RootElement.GetProperty("names").EnumerateObject()
                    .Where(p => int.TryParse(p.Name, out _))
                    .ToDictionary(p => int.Parse(p.Name), p => p.Value.EnumerateObject().ToDictionary(l => l.Name, l => l.Value.GetString() ?? ""));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException) { }
        return [];
    }
}
