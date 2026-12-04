using System.Text.Json;

namespace AetherDPS.Engine.Capture;

/// <summary>
/// Paket-ABC (nur Vorschau, Wunsch 18.10.2026): eine Aufgabenliste für die laufende Testaufnahme. Der Spieler macht im
/// Spiel genau eine Sache (Rüstung anlegen, etwas kaufen, Quest abgeben …) und drückt danach F8. Die Marke
/// <c>abc_&lt;schlüssel&gt;</c> im Mitschnitt sagt dann, welches Paket kurz davor kam; <c>aetherdps-cli atlas</c> sammelt das
/// über alle Mitschnitte. Jede Aufgabe kommt <see cref="Rounds"/>-mal dran; übersprungene beim nächsten Start wieder.
/// Fortschritt in <c>paket-abc.json</c>.
/// Texte: <c>abc.task.&lt;schlüssel&gt;</c> in den Sprachdateien.
/// </summary>
public sealed class PacketAbc
{
    /// <summary>Eine Runde reicht (Wunsch des Nutzers 18.10.2026); bestätigt wird über die Dauer-Aufnahme und den Atlas.</summary>
    public const int Rounds = 1;

    public static readonly IReadOnlyList<string> Tasks =
    [
        "equip", "unequip", "buy", "sell", "loot", "inventory_move", "warehouse", "mail",
        "quest_accept", "quest_step", "quest_done", "reward",
        "scroll", "potion", "food",
        "teleport", "channel", "mount", "glide", "rest", "emote",
        "pet", "title", "skill_change", "gather", "craft", "enchant",
        "party_invite", "party_leave", "revive", "relog",
    ];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string file;
    private readonly ResearchRecorder recorder;
    private readonly Dictionary<string, int> done;
    private readonly HashSet<string> skipped = [];

    public PacketAbc(MeterOptions options, ResearchRecorder recorder)
    {
        this.recorder = recorder;
        file = Path.Combine(options.DataDir, "paket-abc.json");
        done = Load(file);
    }

    public event EventHandler? Changed;

    /// <summary>Läuft gerade (gestartet in dieser Sitzung, Aufnahme läuft, noch Aufgaben offen)?</summary>
    public bool Active { get; private set; }

    /// <summary>Aktuelle Aufgabe: die mit den wenigsten Durchgängen, in dieser Sitzung nicht übersprungen.</summary>
    public string? Current =>
        Tasks.Where(t => !skipped.Contains(t) && done.GetValueOrDefault(t) < Rounds)
            .OrderBy(t => done.GetValueOrDefault(t)).FirstOrDefault();

    /// <summary>Runde der aktuellen Aufgabe (1 = zum ersten Mal).</summary>
    public int Round => Current is { } t ? done.GetValueOrDefault(t) + 1 : Rounds;

    /// <summary>Wie viele Aufgaben in dieser Runde schon erledigt sind.</summary>
    public int DoneInRound => Tasks.Count(t => done.GetValueOrDefault(t) >= Round);

    public int Count(string task) => done.GetValueOrDefault(task);

    public bool Start()
    {
        if (!recorder.IsRecording || Current is null) return false;
        Active = true;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Pause()
    {
        Active = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Aktuelle Aufgabe erledigt (F8 oder Knopf) oder übersprungen. Gibt die erledigte Aufgabe zurück.</summary>
    public string? Complete(bool ok)
    {
        if (!Active || Current is not { } task) return null;
        recorder.MarkStep("abc_" + task, ok, $"Runde {done.GetValueOrDefault(task) + 1}");
        if (ok) done[task] = done.GetValueOrDefault(task) + 1;
        else skipped.Add(task);
        Save();
        if (Current is null) Active = false;
        Changed?.Invoke(this, EventArgs.Empty);
        return task;
    }

    private static Dictionary<string, int> Load(string file)
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(file)) is { } loaded) return loaded;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return [];
    }

    private void Save()
    {
        try { File.WriteAllText(file, JsonSerializer.Serialize(done, Json)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
