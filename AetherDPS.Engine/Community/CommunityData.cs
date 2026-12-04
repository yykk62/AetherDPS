using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AetherDPS.Engine.Radar;

namespace AetherDPS.Engine.Community;

/// <summary>Eine gesendete Sendung (für die Ansicht „Was gesendet wird“).</summary>
public sealed record CommunitySent(DateTime At, int Items, bool Ok, string Json);

/// <summary>
/// Community-Daten (nur mit Zustimmung <see cref="MeterSettings.CommunityData"/>, vorerst nur Vorschau-Builds):
/// Spieldaten ohne Namen und ohne Kennungen an den AetherDPS-Server, damit es Live-Feldboss-Timer je Server,
/// eine Auslastungskarte und Auswertungen über viele Läufe geben kann.
/// <list type="bullet">
/// <item><b>fb</b> Feldbosse: Server, Slot, lebt/tot, Respawn-Zeit (wenn im Spiel die Karte offen war)</item>
/// <item><b>load</b> Auslastung: Server, Karte, Feld (200 m), Zahl anderer Spieler in der Nähe je Viertelstunde</item>
/// <item><b>run</b> Kampf: Dungeon, Bosse (NPC-Code), Gruppe als Plätze mit Klasse und Werten, Stagger, eigene Rotation</item>
/// <item><b>health</b> einmal am Tag: Version, Läufe, Erfassungsquote, „versteht das Spiel nicht mehr“</item>
/// </list>
/// Nie: Namen (eigene oder fremde), Charakter-Ids, Chat, Rohpakete. Mitspieler sind nur Plätze 1–4.
/// Zeiten auf die Viertelstunde gerundet, Kampfkraft in Stufen. Eine Kennung des Rechners gibt es nicht.
/// </summary>
public sealed class CommunityData : IDisposable
{
    public const int Schema = 1;
    /// <summary>Feldgröße der Auslastung in Weltkoordinaten (Zentimeter): 200 m.</summary>
    public const int Cell = 20_000;
    /// <summary>Kampfkraft auf diese Stufen gerundet.</summary>
    public const int PowerStep = 2_000;
    private const int MaxOutbox = 500, BatchSize = 50, KeepSent = 20;
    private static readonly TimeSpan FlushEvery = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly MeterSettings settings;
    private readonly FieldBosses bosses;
    private readonly RunArchive archive;
    private readonly PartyRoster roster;
    private readonly BotRadar radar;
    private readonly ZoneTracker zone;
    private readonly PatchDetector patch;
    private readonly ProfileHistory profiles;
    private readonly Func<string> api;
    private readonly string version;
    private readonly HttpClient http;
    private readonly string outboxFile, sentFile;
    private readonly Lock gate = new();
    private readonly List<JsonObject> outbox;
    private readonly List<CommunitySent> sent;
    private readonly List<StaggerPhase> staggers = [];
    private readonly List<DeathReport> deaths = [];
    private readonly Dictionary<(long Quarter, int Map, int Cx, int Cy), (int Samples, int Sum, int Max)> load = [];
    private Timer? sampleTimer, flushTimer;
    private string? lastBossKey;
    private DateTime bossDue = DateTime.MinValue;
    private int healthRuns, healthCovN, healthBroken;
    private double healthCovSum;
    private readonly SemaphoreSlim flushLock = new(1, 1);

    /// <summary>Neue Sendung (oder Warteschlange geändert).</summary>
    public event EventHandler? Changed;

    public CommunityData(MeterSettings settings, MeterOptions options, FieldBosses bosses, RunTracker tracker, RunArchive archive,
        PartyRoster roster, StaggerTracker stagger, DeathRecap deathRecap, BotRadar radar, ZoneTracker zone, PatchDetector patch,
        ProfileHistory profiles, Func<string> api, Version version, HttpMessageHandler? handler = null)
    {
        this.settings = settings;
        this.bosses = bosses;
        this.archive = archive;
        this.roster = roster;
        this.radar = radar;
        this.zone = zone;
        this.patch = patch;
        this.profiles = profiles;
        this.api = api;
        this.version = $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromSeconds(20);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AetherDPS", this.version));
        outboxFile = Path.Combine(options.DataDir, "community-ausgang.json");
        sentFile = Path.Combine(options.DataDir, "community-gesendet.json");
        outbox = Load<List<JsonObject>>(outboxFile) ?? [];
        sent = Load<List<CommunitySent>>(sentFile) ?? [];

        bosses.Changed += (_, _) => { if (Enabled) bossDue = DateTime.Now.AddSeconds(30); };
        tracker.Completed += snapshot => { if (Enabled) OnRun(snapshot); };
        stagger.Finished += phase => { lock (gate) { staggers.Add(phase); Trim(staggers, p => p.End); } };
        deathRecap.Died += report => { lock (gate) { deaths.Add(report); Trim(deaths, d => d.At); } };
        patch.Changed += broken => { if (broken) Interlocked.Increment(ref healthBroken); };
    }

    /// <summary>Nur wenn zugestimmt und gestartet (<see cref="Start"/>, vorerst nur Vorschau-Builds).</summary>
    public bool Enabled => Started && settings.CommunityData == true;

    public bool Started { get; private set; }

    /// <summary>Wartet noch auf das Senden.</summary>
    public int Pending { get { lock (gate) return outbox.Count; } }

    /// <summary>Die letzten Sendungen, die neueste zuerst.</summary>
    public IReadOnlyList<CommunitySent> Sent { get { lock (gate) return sent.AsEnumerable().Reverse().ToList(); } }

    /// <summary>Was in der Warteschlange liegt, so wie es gesendet würde.</summary>
    public string PendingJson() { lock (gate) return Envelope(outbox.Take(BatchSize)).ToJsonString(Pretty); }

    /// <summary>Messen und Senden starten (ein Takt je Minute für die Auslastung, alle 5 Min. senden).</summary>
    public void Start()
    {
        if (Started) return;
        Started = true;
        sampleTimer = new Timer(_ => Safe(Sample), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        flushTimer = new Timer(_ => _ = FlushAsync(), null, TimeSpan.FromSeconds(30), FlushEvery);
    }

    public void Dispose()
    {
        sampleTimer?.Dispose();
        flushTimer?.Dispose();
        http.Dispose();
        flushLock.Dispose();
    }

    // ---------- Pakete ----------

    /// <summary>Server-Nummer aus dem erkannten Charakter („#1317“ → 1317), 0 = unbekannt.</summary>
    private int ServerId => settings.CharacterServer is { } s && s.StartsWith('#') && int.TryParse(s.AsSpan(1), out var id) ? id : 0;

    private static long Unix(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds();

    /// <summary>Auf die Viertelstunde abgerundet (Unix-Sekunden, UTC).</summary>
    public static long Quarter(DateTime local) => Unix(local) / 900 * 900;

    /// <summary>A · Feldbosse: der vom Server gemeldete Stand (keine eigenen Schätzungen), nur wenn er sich geändert hat.</summary>
    public JsonObject? BossItem(DateTime now)
    {
        if (ServerId == 0) return null;
        var list = new JsonArray();
        var key = new StringBuilder();
        foreach (var v in bosses.Views(now).OrderBy(v => v.Boss.Slot))
        {
            if (v.Estimated || v.Status is not (FieldBossStatus.Alive or FieldBossStatus.Respawning or FieldBossStatus.ProbablyUp)) continue;
            bool alive = v.Status == FieldBossStatus.Alive;
            long t = v.Time is DateTime time ? Unix(time) : 0;
            list.Add(new JsonObject { ["s"] = v.Boss.Slot, ["a"] = alive, ["t"] = t });
            key.Append(v.Boss.Slot).Append(alive ? 'a' : 'd').Append(t).Append(';');
        }
        if (list.Count == 0 || key.ToString() == lastBossKey) return null;
        lastBossKey = key.ToString();
        return new JsonObject { ["k"] = "fb", ["srv"] = ServerId, ["at"] = Unix(now) / 60 * 60, ["list"] = list };
    }

    /// <summary>B · Auslastung: einmal je Minute eigene Karte und Feld plus Zahl der anderen Spieler in der Nähe.</summary>
    private void Sample()
    {
        if (!Enabled) return;
        var now = DateTime.Now;
        if (now >= bossDue && BossItem(now) is { } fb) { Enqueue(fb); bossDue = DateTime.MaxValue; }

        long quarter = Quarter(now);
        lock (gate)
        {
            // Abgeschlossene Viertelstunden als Pakete
            foreach (var done in load.Where(kv => kv.Key.Quarter < quarter).ToList())
            {
                load.Remove(done.Key);
                var (samples, sum, max) = done.Value;
                if (samples < 3) continue;   // kurz durchgeflogen: nicht aussagekräftig
                outbox.Add(new JsonObject
                {
                    ["k"] = "load", ["srv"] = ServerId, ["q"] = done.Key.Quarter, ["map"] = done.Key.Map,
                    ["cx"] = done.Key.Cx, ["cy"] = done.Key.Cy, ["n"] = samples,
                    ["avg"] = Math.Round((double)sum / samples, 1), ["max"] = max,
                });
            }
        }
        if (zone.InInstance || zone.MapId <= 0 || ServerId == 0 || !radar.Enabled) return;
        if (radar.SelfPosition is not { } me || now - me.At > TimeSpan.FromMinutes(2)) return;
        int count = radar.NearbyCount(TimeSpan.FromMinutes(1));
        var key = (quarter, zone.MapId, (int)Math.Floor(me.X / Cell), (int)Math.Floor(me.Y / Cell));
        lock (gate)
        {
            var (s, sum, max) = load.GetValueOrDefault(key);
            load[key] = (s + 1, sum + count, Math.Max(max, count));
        }
    }

    /// <summary>C + D · Kampf: nur Instanzen mit mindestens einem echten Bosskampf.</summary>
    private void OnRun(RunSnapshot snapshot)
    {
        try
        {
            var run = archive.Build(snapshot);
            if (BuildRun(run, DateTime.Now) is { } item) Enqueue(item);
            lock (gate)
            {
                healthRuns++;
                foreach (var b in run.Bosses)
                    if (b.Coverage is double c) { healthCovSum += c; healthCovN++; }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Community-Daten: Lauf nicht verarbeitet: {ex.Message}");
        }
    }

    public JsonObject? BuildRun(ArchivedRun run, DateTime now)
    {
        var bossList = run.Bosses.Where(b => b.Npc > 0 && b.IsSignificant(run.TotalDamage)).ToList();
        var kind = RunCategory.Of(run);
        // Ohne Boss nur tägliche Dungeons (Wellen statt Bosse, z. B. Daeva-Bioforschungsbasis)
        if (!run.InInstance || run.DungeonId <= 0 || run.Players.Count == 0 || (bossList.Count == 0 && kind != RunKind.Daily)) return null;

        // Plätze statt Namen: der Name dient nur lokal zum Zuordnen (Kampfkraft aus der Gruppe, Stagger)
        var players = run.Players.OrderByDescending(p => p.IsUser).ThenByDescending(p => p.Damage).Take(8).ToList();
        int Slot(string name) => players.FindIndex(p => p.Name == name);
        var power = roster.Members.ToDictionary(m => m.Name, m => m.CombatPower);
        var mine = players.FirstOrDefault(p => p.IsUser);
        var own = mine is not null && settings.CharacterName is { } cn ? profiles.Latest(cn, ServerId) : null;

        var party = new JsonArray();
        foreach (var p in players)
        {
            int cp = p.IsUser && own is not null ? own.CombatPower : power.GetValueOrDefault(p.Name);
            party.Add(new JsonObject
            {
                ["cls"] = p.ClassId, ["me"] = p.IsUser, ["cp"] = cp > 0 ? cp / PowerStep * PowerStep : 0,
                ["dps"] = Math.Round(p.Dps), ["share"] = Math.Round(p.Share, 1), ["deaths"] = p.Deaths,
                ["act"] = Math.Round(p.ActivityPercent), ["taken"] = p.DamageTaken,
            });
        }

        var bossArr = new JsonArray();
        foreach (var b in bossList)
            bossArr.Add(new JsonObject
            {
                ["npc"] = b.Npc, ["kill"] = b.Killed, ["dur"] = Math.Round(b.Duration.TotalSeconds),
                ["att"] = b.Attempts, ["hp"] = b.HpMax, ["cov"] = b.Coverage is double c ? Math.Round(c) : null,
            });

        var runStart = run.StartedAt;
        var runEnd = runStart + run.Duration;
        var staggerArr = new JsonArray();
        var deathArr = new JsonArray();
        lock (gate)
        {
            foreach (var s in staggers.Where(s => s.Start >= runStart && s.End <= runEnd.AddMinutes(1)))
            {
                var npc = bossList.FirstOrDefault(b => b.Name == s.BossName)?.Npc ?? 0;
                var shares = new JsonArray();
                foreach (var share in s.Shares)
                    if (Slot(share.Name) is var slot and >= 0) shares.Add(new JsonObject { ["slot"] = slot, ["pts"] = share.Points });
                staggerArr.Add(new JsonObject
                {
                    ["npc"] = npc, ["max"] = s.Max, ["ok"] = s.Success, ["dur"] = Math.Round(s.Duration.TotalSeconds, 1), ["shares"] = shares,
                });
            }
            // Eigene Todesursachen: der stärkste Treffer davor (Name in der Sprache der App, deshalb mit „lang“)
            foreach (var d in deaths.Where(d => d.At >= runStart && d.At <= runEnd.AddMinutes(1)))
                if (d.Hits.OrderByDescending(h => h.Damage).FirstOrDefault() is { } hit)
                    deathArr.Add(new JsonObject { ["skill"] = Cut(hit.Skill, 60), ["share"] = d.TotalDamage > 0 ? Math.Round(hit.Damage * 100.0 / d.TotalDamage) : 0 });
        }

        var item = new JsonObject
        {
            ["k"] = "run", ["srv"] = ServerId, ["start"] = Quarter(runStart), ["d"] = run.DungeonId, ["map"] = run.MapId,
            ["kind"] = kind.ToString().ToLowerInvariant(),
            ["dur"] = Math.Round(run.DurationSeconds), ["combat"] = Math.Round(run.CombatSeconds),
            ["fp"] = Fingerprint(run, bossList), ["bosses"] = bossArr, ["party"] = party, ["stagger"] = staggerArr,
        };
        if (mine is not null)
            item["me"] = new JsonObject
            {
                ["cls"] = mine.ClassId,
                ["cp"] = own?.CombatPower is int cp and > 0 ? cp / PowerStep * PowerStep : 0,
                ["il"] = own?.ItemLevel ?? 0,
                ["ench"] = own is null ? 0 : Math.Round(own.AverageEnchant, 1),
                ["skills"] = new JsonArray(mine.Skills.Where(s => s.Id > 0).Take(12)
                    .Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["share"] = Math.Round(s.Share, 1), ["hits"] = s.Hits, ["crit"] = Math.Round(s.CritRate, 1) }).ToArray()),
                ["buffs"] = new JsonArray(mine.Buffs.Where(b => b.Id > 0).Take(10)
                    .Select(b => (JsonNode)new JsonObject { ["id"] = b.Id, ["up"] = Math.Round(b.UptimePercent) }).ToArray()),
                ["deaths"] = deathArr,
            };
        return item;
    }

    /// <summary>
    /// Gleicher Lauf, von mehreren aus der Gruppe gesendet: gleicher Fingerabdruck (Dungeon, Start auf die Minute,
    /// Bosse, Klassen). So zählt er einmal, ohne dass wir wissen müssen, wer gesendet hat.
    /// </summary>
    public static string Fingerprint(ArchivedRun run, IEnumerable<RunBoss> bossList)
    {
        var minute = new DateTimeOffset(run.StartedAt).ToUnixTimeSeconds() / 60;
        var text = string.Join('|', run.DungeonId, minute,
            string.Join(',', bossList.Select(b => b.Npc).Order()),
            string.Join(',', run.Players.Select(p => p.ClassId).Order()));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    /// <summary>E · Gesundheit, höchstens einmal je UTC-Tag.</summary>
    private void HealthIfDue()
    {
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (settings.CommunityHealthDay == today) return;
        lock (gate)
        {
            outbox.Add(new JsonObject
            {
                ["k"] = "health", ["day"] = today, ["broken"] = patch.LikelyBroken, ["breaks"] = Interlocked.Exchange(ref healthBroken, 0),
                ["runs"] = healthRuns, ["cov"] = healthCovN > 0 ? Math.Round(healthCovSum / healthCovN, 1) : null,
            });
            healthRuns = 0; healthCovN = 0; healthCovSum = 0;
        }
        settings.CommunityHealthDay = today;
        settings.Save();
    }

    // ---------- Warteschlange und Senden ----------

    /// <summary>Paket in die Warteschlange (auch für aetherdps-cli community).</summary>
    public void Enqueue(JsonObject item)
    {
        lock (gate)
        {
            outbox.Add(item);
            if (outbox.Count > MaxOutbox) outbox.RemoveRange(0, outbox.Count - MaxOutbox);
            Save(outboxFile, outbox);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        if (item["k"]?.GetValue<string>() == "run") _ = FlushAsync();
    }

    private JsonObject Envelope(IEnumerable<JsonObject> items) => new()
    {
        ["schema"] = Schema, ["v"] = version, ["lang"] = Loc.Language,
        ["items"] = new JsonArray(items.Select(i => (JsonNode)i.DeepClone()).ToArray()),
    };

    /// <summary>Gebündelt senden; bei Fehlern bleibt alles liegen und geht beim nächsten Mal mit.</summary>
    public async Task<bool> FlushAsync(CancellationToken ct = default)
    {
        if (!Enabled) return false;
        await flushLock.WaitAsync(ct);   // läuft schon ein Senden, danach den Rest schicken
        try
        {
            HealthIfDue();
            List<JsonObject> batch;
            lock (gate) batch = outbox.Take(BatchSize).ToList();
            if (batch.Count == 0) return true;
            var body = Envelope(batch);
            bool ok;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{api().TrimEnd('/')}/v1/community")
                {
                    Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                // Mit Konto: die Läufe landen zusätzlich im persönlichen Verlauf (nur der Schlüssel, kein Name)
                if (settings.AccountToken is { Length: > 0 } token)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await http.SendAsync(request, ct);
                ok = response.IsSuccessStatusCode;
                // 400 = das Paket passt nicht (z. B. alte Version): verwerfen statt ewig zu wiederholen
                if (!ok && (int)response.StatusCode == 400) ok = true;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                ok = false;
            }
            lock (gate)
            {
                if (ok) outbox.RemoveRange(0, Math.Min(batch.Count, outbox.Count));
                sent.Add(new CommunitySent(DateTime.Now, batch.Count, ok, body.ToJsonString(Pretty)));
                if (sent.Count > KeepSent) sent.RemoveRange(0, sent.Count - KeepSent);
                Save(outboxFile, outbox);
                Save(sentFile, sent);
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return ok;
        }
        finally
        {
            flushLock.Release();
        }
    }

    // ---------- Hilfen ----------

    private static void Trim<T>(List<T> list, Func<T, DateTime> at)
    {
        var limit = DateTime.Now.AddHours(-3);
        list.RemoveAll(x => at(x) < limit);
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    private static void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { System.Diagnostics.Trace.TraceWarning($"Community-Daten: {ex.Message}"); }
    }

    private static T? Load<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }

    private static void Save<T>(string file, T value)
    {
        try { File.WriteAllText(file, JsonSerializer.Serialize(value)); }
        catch (IOException) { /* nächstes Mal */ }
    }
}
