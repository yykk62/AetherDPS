using System.Globalization;
using AetherDPS.Engine;
using AetherDPS.Engine.Capture;
using AetherDPS.Engine.Testing;

// Werkzeug für Wartung ohne Spiel:
//   aetherdps-cli replay <mitschnitt.txt>   – Mitschnitt auswerten, Tabelle ausgeben
//   aetherdps-cli demo <ziel.txt>           – künstlichen Kampf erzeugen (für UI-Tests)
//   aetherdps-cli presence <mitschnitt.txt|demo> – Discord Rich Presence ohne Fenster prüfen (braucht laufendes Discord)
//   aetherdps-cli community <mitschnitt.txt> [api] – zeigen (und mit api senden), was die Community-Daten daraus schicken würden
//   aetherdps-cli konto-import <Laeufe-Ordner> <api> <app-schlüssel> – gespeicherte Läufe (ohne Namen) ins eigene Konto laden

Console.OutputEncoding = System.Text.Encoding.UTF8;
var de = CultureInfo.GetCultureInfo("de-DE");
if (args.Length < 2)
{
    Console.WriteLine("Aufruf: aetherdps-cli replay <mitschnitt.txt> | demo <ziel.txt>");
    return 1;
}

var file = Path.GetFullPath(args[1]);
switch (args[0])
{
    case "replay":
        return Replay(file);
    case "analyze":
        return Analyze(file);
    case "atlas":
        return Atlas.Run(file, args.Length > 2 ? args[2] : Path.Combine(Path.GetTempPath(), "aetherdps-atlas"));
    case "research":
        return Research.Run(file, args.Length > 2 ? args[2] : Path.Combine(Path.GetTempPath(), "aetherdps-research"));
    case "dump":
        return Dump(file, args.Length > 2 ? args[2] : null);
    case "ops":
        return Ops(file, args.Length > 2 ? Convert.ToUInt16(args[2], 16) : (ushort)0, args.Length > 3 ? int.Parse(args[3]) : 40);
    case "frames":
        return Frames(file, args[2], args.Length > 3 ? args[3] : "");
    case "fight":
        return FightRun(file, args.Length > 2 && !args[2].StartsWith("--") ? args[2] : null, args.Contains("--namen"));
    case "radar":
        return RadarRun(args[1], args.Length > 2 && int.TryParse(args[2], out var secs) ? secs : 600, args.Contains("--namen"));
    case "live":
        return Live(file, args.Length > 2 ? int.Parse(args[2]) : 120);
    case "presence":
        return Presence(args[1]);
    case "community":
        return await CommunityRun(file, args.Length > 2 ? args[2] : null);
    case "konto-import":
        return await AccountImport(file, args[2], args[3]);
    case "demo":
        WriteDemo(file);
        Console.WriteLine($"Demo-Mitschnitt geschrieben: {file}");
        return 0;
    default:
        Console.WriteLine($"Unbekannter Befehl: {args[0]}");
        return 1;
}

int Replay(string path)
{
    var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli");
    using var host = new MeterHost(new MeterOptions { DataDir = dataDir, ReplayFile = path, ReplaySpeed = 0 });
    var device = (ReplayCaptureDevice)host.Capture;
    device.PlayToEnd();

    var target = host.Sessions.GetActiveTargetInfo();
    Console.WriteLine($"Ziel: {(target is null ? "–" : GameText.MobName(target))}");
    var stats = host.Sessions.PlayerStats.OrderByDescending(p => p.TotalDamage).ToList();
    if (stats.Count == 0)
    {
        Console.WriteLine("Kein Schaden erkannt.");
        return 2;
    }

    Console.WriteLine($"{"Spieler",-22} {"Klasse",-14} {"Schaden",14} {"Anteil",7}");
    foreach (var p in stats)
    {
        Console.WriteLine($"{p.PlayerName,-22} {GameText.ClassName(p.ClassId, p.ClassName),-14} " +
                          $"{p.TotalDamage.ToString("N0", de),14} {p.DamagePercentage.ToString("F1", de),6}%");
        foreach (var s in host.Sessions.GetPlayerSkillStats(p.PlayerId).OrderByDescending(s => s.TotalDamage).Take(3))
            Console.WriteLine($"    {s.SkillName,-30} {s.TotalDamage.ToString("N0", de),12}  {s.HitCount}×");
    }
    return 0;
}

// Diagnose: welche Opcodes kommen an, werden Buffs/Abklingzeiten/eigener Charakter erkannt?
int Analyze(string path)
{
    var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli");
    using var host = new MeterHost(new MeterOptions { DataDir = dataDir, ReplayFile = path, ReplaySpeed = 0 });
    var opcodes = new Dictionary<ushort, int>();
    host.Mode.Activate();   // vorher: TrackingMode setzt beim Erzeugen seinen eigenen Filter
    host.Get<AionDpsMeter.Services.PacketProcessing.Routing.PacketDispatchService>().Gate = op =>
    {
        opcodes[op] = opcodes.GetValueOrDefault(op) + 1;
        return true;
    };
    int frames = 0; long frameBytes = 0;
    host.StreamBuffer.PacketExtracted += (_, e) => { frames++; frameBytes += e.Payload.Length; };
    var sessions = host.Sessions;
    var entities = host.Get<AionDpsMeter.Services.Services.Entity.EntityTracker>();
    int buffs = 0, ownBuffs = 0, cds = 0;
    var buffTargets = new Dictionary<int, int>();
    var buffNames = new Dictionary<string, int>();
    sessions.BuffRecorded += b =>
    {
        buffs++;
        if (entities.IsCurrentPlayer(b.EntityId)) ownBuffs++;
        buffTargets[b.EntityId] = buffTargets.GetValueOrDefault(b.EntityId) + 1;
        buffNames[b.BuffName] = buffNames.GetValueOrDefault(b.BuffName) + 1;
    };
    var cdNames = new Dictionary<string, int>();
    sessions.SkillCooldownRecorded += c =>
    {
        cds++;
        cdNames[$"{c.Name} ({c.Duration.TotalSeconds:0.#} s)"] = cdNames.GetValueOrDefault($"{c.Name} ({c.Duration.TotalSeconds:0.#} s)") + 1;
    };
    ((ReplayCaptureDevice)host.Capture).PlayToEnd();

    long raw = CaptureFile.Read(path).Sum(c => (long)c.Payload.Length);
    Console.WriteLine($"Rohdaten: {raw:N0} Byte, davon als Pakete erkannt: {frameBytes:N0} Byte in {frames} Paketen");
    Console.WriteLine("Opcodes:");
    foreach (var (op, n) in opcodes.OrderByDescending(x => x.Value).Take(25))
        Console.WriteLine($"  0x{op:X4}  {n,6}");
    var user = sessions.PlayerStats.FirstOrDefault(p => p.IsUser);
    Console.WriteLine($"Eigener Charakter erkannt: {(user is null ? "nein (in Kampfstatistik)" : user.PlayerName)}");
    Console.WriteLine($"Buff-Ereignisse: {buffs}, davon auf dir: {ownBuffs}");
    foreach (var (id, n) in buffTargets.OrderByDescending(x => x.Value).Take(8))
    {
        var p = entities.GetPlayerEntity(id);
        Console.WriteLine($"  Ziel {id,-8} {n,4}×  {(p is null ? "?" : $"{p.Name} user={p.IsUser}")}");
    }
    foreach (var (name, n) in buffNames.OrderByDescending(x => x.Value).Take(10))
        Console.WriteLine($"  Buff {name,-35} {n,4}×");
    Console.WriteLine($"Abklingzeit-Ereignisse: {cds}");
    foreach (var (name, n) in cdNames.OrderByDescending(x => x.Value).Take(10))
        Console.WriteLine($"  {name,-45} {n,4}×");
    return 0;
}

// Rich Presence an das lokale Discord schicken: Mitschnitt in Echtzeit abspielen oder („demo“)
// Bereitschaft → Dungeon → Bosskampf → offene Welt durchspielen. Öffnet kein Fenster.
static int Presence(string source)
{
    var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli-presence");
    bool demo = source == "demo";
    using var host = new MeterHost(new MeterOptions { DataDir = dataDir, ReplayFile = demo ? null : Path.GetFullPath(source) });
    var settings = host.Get<MeterSettings>();
    settings.PartyOnly = false;
    settings.DiscordPresence = true;
    var presence = host.Get<AetherDPS.Engine.Community.DiscordPresence>();
    presence.Sent += a => Console.WriteLine($"{DateTime.Now:HH:mm:ss} → Discord: {(a is null ? "(entfernt)" : $"{a.Details} | {a.State} | seit {a.Since:HH:mm:ss}")}");
    presence.Response += r => Console.WriteLine($"{DateTime.Now:HH:mm:ss} ← {r["evt"] ?? r["cmd"]}: {r["data"]?.ToJsonString()}");
    var mode = host.Mode;
    presence.Start();

    if (!demo)
    {
        mode.Activate();
        host.Pipeline.Start();
        var device = (ReplayCaptureDevice)host.Capture;
        while (!device.IsFinished) Thread.Sleep(1000);
        Thread.Sleep(TimeSpan.FromSeconds(20));
    }
    else
    {
        const int boss = 7001, ruthilis = 2300708;
        long t = 1_000;
        void Feed(byte[] p) => host.Feed(p, t += 100);
        void Wait(int s) { for (int i = 0; i < s; i++) { Feed(SyntheticPackets.Heartbeat()); Thread.Sleep(1000); } }
        Feed(SyntheticPackets.Heartbeat());
        Console.WriteLine("Bereitschaft …");
        Wait(18);
        Console.WriteLine("Dungeon betreten …");
        Feed(SyntheticPackets.MapLoad(600032, 2));
        Wait(18);
        Console.WriteLine("Bosskampf …");
        mode.Activate();
        Feed(SyntheticPackets.MobInfo(boss, ruthilis, 10_000_000));
        for (int i = 0; i < 18; i++)
        {
            Feed(SyntheticPackets.Damage(boss, 101, 11000001, 40_000));
            Thread.Sleep(1000);
        }
        Console.WriteLine("Kampfpause (nach 30 s wieder Dungeon) …");
        Wait(35);
        Console.WriteLine("Offene Welt …");
        Feed(SyntheticPackets.MapLoad(1010, 3));
        Wait(18);
        Console.WriteLine("Namen ausblenden …");
        Feed(SyntheticPackets.MapLoad(600032, 4));
        settings.DiscordPresenceNames = false;
        Wait(18);
    }
    presence.Dispose();
    return 0;
}

static void WriteDemo(string path)
{
    // Neun Spieler (alle Klassen) gegen den Sandsack (2000000), 90 s, ein Treffer pro Spieler alle ~1,2 s.
    var party = new (int Id, int Skill, int Base)[]
    {
        (101, 11000001, 9_000),   // Gladiator
        (102, 14000001, 8_200),   // Waldläufer
        (103, 15000001, 10_500),  // Magier
        (104, 17000001, 3_000),   // Kleriker
        (105, 12000001, 5_500),   // Templer
        (106, 13000001, 9_800),   // Assassine
        (107, 16000001, 8_700),   // Beschwörer
        (108, 18000001, 4_200),   // Kantor
        (109, 19000001, 9_300),   // Faustkämpfer
    };
    // Ziel ist ein Boss (Ruthilis des Schmerzes) mit Lebensbalken, damit Kampfkarte und Auto-Modus etwas zeigen.
    const int boss = 7001, ruthilis = 2300708;
    const long maxHp = 4_000_000;
    long hp = maxHp;
    var rng = new Random(42);
    var chunks = new List<RawChunk>();
    long start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    chunks.Add(new RawChunk(start, "demo", SyntheticPackets.Heartbeat()));
    chunks.Add(new RawChunk(start + 100, "demo", SyntheticPackets.MobInfo(boss, ruthilis, maxHp)));

    for (long t = 0; t < 90_000; t += 300)
    {
        var (id, skill, baseDmg) = party[(int)(t / 300 % party.Length)];
        bool crit = rng.NextDouble() < 0.25;
        long dmg = (long)(baseDmg * (0.8 + rng.NextDouble() * 0.4) * (crit ? 1.8 : 1));
        chunks.Add(new RawChunk(start + 200 + t, "demo", SyntheticPackets.Damage(boss, id, skill, dmg, crit)));
        hp = Math.Max(1, hp - dmg);
        chunks.Add(new RawChunk(start + 210 + t, "demo", SyntheticPackets.RemainHp(boss, hp)));
        if (t % 5_000 == 0)
            chunks.Add(new RawChunk(start + 250 + t, "demo", SyntheticPackets.Heartbeat()));
    }
    CaptureFile.Write(path, chunks, ["Demo – künstlich erzeugt, kein echter Spielverkehr"]);
}

// Diagnose: alle (entpackten) Pakete durchsuchen – z. B. nach dem eigenen Charakternamen.
static int Dump(string path, string? needle)
{
    var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli");
    using var host = new MeterHost(new MeterOptions { DataDir = dataDir, ReplayFile = path, ReplaySpeed = 0 });
    var processor = host.Get<AionDpsMeter.Services.PacketProcessing.PacketProcessor>();
    var process = typeof(AionDpsMeter.Services.PacketProcessing.PacketProcessor).GetMethod("ProcessPacket",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
    var needleBytes = needle is null ? null : System.Text.Encoding.UTF8.GetBytes(needle);
    var counts = new Dictionary<ushort, int>();
    int hits = 0;
    host.StreamBuffer.PacketExtracted += (_, e) =>
    {
        var frames = (System.Collections.IEnumerable)process.Invoke(processor, [e.Payload])!;
        foreach (AionDpsMeter.Services.PacketProcessing.Routing.Packet frame in frames)
        {
            var data = frame.Data;
            int pos = 0;
            while (pos < data.Length && (data[pos] & 0x80) != 0) pos++;
            pos++;
            if (pos + 2 > data.Length) continue;
            ushort op = (ushort)(data[pos] | (data[pos + 1] << 8));
            counts[op] = counts.GetValueOrDefault(op) + 1;
            if (needleBytes is not null && data.AsSpan().IndexOf(needleBytes) >= 0 && hits++ < 20)
                Console.WriteLine($"TREFFER 0x{op:X4} len={data.Length}: {Convert.ToHexString(data.AsSpan(0, Math.Min(data.Length, 120)))}");
        }
    };
    ((ReplayCaptureDevice)host.Capture).PlayToEnd();
    Console.WriteLine($"Treffer: {hits}");
    foreach (var (op, n) in counts.OrderByDescending(x => x.Value).Take(30)) Console.WriteLine($"  0x{op:X4} {n,6}");
    return 0;
}

// Pakete eines Opcodes als Hex ausgeben (Forschung, z. B. Bewegungspakete): ops <mitschnitt> <opcode-hex> [anzahl]
static int Ops(string path, ushort opcode, int max)
{
    var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli");
    using var host = new MeterHost(new MeterOptions { DataDir = dataDir, ReplayFile = path, ReplaySpeed = 0 });
    var dispatch = host.Get<AionDpsMeter.Services.PacketProcessing.Routing.PacketDispatchService>();
    int shown = 0;
    dispatch.Observer = (op, data) =>
    {
        if (op != opcode || shown++ >= max) return;
        Console.WriteLine($"{data.Length,4} {Convert.ToHexString(data.AsSpan(0, Math.Min(data.Length, 160)))}");
    };
    ((ReplayCaptureDevice)host.Capture).PlayToEnd();
    return 0;
}

// Alle Pakete (oder nur bestimmte Opcodes, kommagetrennt) mit Zeit als TSV: frames <mitschnitt> <ziel.tsv> [371A,3645]
static int Frames(string path, string target, string filter)
{
    var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli");
    using var host = new MeterHost(new MeterOptions { DataDir = dataDir, ReplayFile = path, ReplaySpeed = 0 });
    var only = filter.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(o => Convert.ToUInt16(o, 16)).ToHashSet();
    var dispatch = host.Get<AionDpsMeter.Services.PacketProcessing.Routing.PacketDispatchService>();
    long now = 0;
    host.StreamBuffer.RawDataAdded += (_, _, at) => now = at;
    using var output = new StreamWriter(target);
    dispatch.Observer = (op, data) =>
    {
        if (only.Count == 0 || only.Contains(op)) output.WriteLine($"{now}	{op:X4}	{Convert.ToHexString(data)}");
    };
    ((ReplayCaptureDevice)host.Capture).PlayToEnd();
    return 0;
}

// Boss-Replay aus einem Mitschnitt: fight <mitschnitt.txt> [replay.json] – Versuche, Tode, Stagger, Boss-Fähigkeiten.
// Mitspieler als Pseudonyme (Spieler A …), echte Namen nur mit --namen; die JSON-Datei enthält echte Namen (nie teilen).
// Community-Daten aus einem Mitschnitt: ein Lauf über die ganze Aufnahme, dazu der Feldboss-Stand (falls die Karte offen war).
// Ohne api nur anzeigen; mit api (z. B. http://localhost:8787 für `npm run dev` in server/) auch senden.
static async Task<int> CommunityRun(string path, string? api)
{
    Loc.Load("de");
    var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli-" + Guid.NewGuid().ToString("N"));
    using var host = new MeterHost(new MeterOptions { DataDir = dataDir, ReplayFile = path, ReplaySpeed = 0 });
    var settings = host.Get<MeterSettings>();
    settings.CommunityData = true;
    host.Mode.Activate();
    using var data = new AetherDPS.Engine.Community.CommunityData(settings, host.Get<MeterOptions>(), host.Get<FieldBosses>(),
        host.Run, host.Get<RunArchive>(), host.Get<PartyRoster>(), host.Get<StaggerTracker>(), host.Get<DeathRecap>(),
        host.Get<AetherDPS.Engine.Radar.BotRadar>(), host.Get<ZoneTracker>(), host.Get<AetherDPS.Engine.Community.PatchDetector>(),
        host.Get<AetherDPS.Engine.Community.ProfileHistory>(), () => api ?? "http://127.0.0.1:9", new Version(0, 0, 0));
    data.Start();
    settings.CharacterServer ??= "#1317";   // ältere Mitschnitte ohne Server: Beispielwert
    // Wie der automatische Modus der App: ein Lauf je Instanz (Zeit aus dem Mitschnitt)
    var clock = host.Get<AetherDPS.Engine.Radar.BotRadar>();
    host.Get<ZoneTracker>().Changed += inside => { if (inside) host.Run.Start(clock.Now); else host.Run.Stop(clock.Now); };
    host.Run.Completed += r => Console.Error.WriteLine(
        $"Lauf: Dungeon {r.DungeonId}, Karte {r.MapId}, Instanz {r.InInstance}, Bosse {string.Join(", ", r.Bosses.Select(b => $"{b.Name} ({b.Npc}, {(b.Killed ? "Kill" : "kein Kill")})"))}");
    // Treffer je Gegner in Instanzen, die keine Bosse kennen (z. B. neue tägliche Dungeons)
    var zoneNow = host.Get<ZoneTracker>();
    var entityTracker = host.Get<AionDpsMeter.Services.Services.Entity.EntityTracker>();
    var targets = new Dictionary<(int Map, int Code), (string Name, bool Boss, long Hp, long Damage, int Hits)>();
    host.Sessions.DamageRecorded += hit =>
    {
        if (!zoneNow.InInstance || entityTracker.GetTargetMob(hit.TargetEntity.Id) is not { MobCode: > 0 } mob) return;
        var key = (zoneNow.MapId, mob.MobCode);
        var (_, _, _, dmg, hits) = targets.GetValueOrDefault(key);
        targets[key] = (GameText.MobName(mob), mob.IsBoss, mob.HpTotal, dmg + hit.Damage, hits + 1);
    };
    var replays = host.Get<AetherDPS.Engine.Replay.ReplayRecorder>();
    replays.Always = true;
    ((ReplayCaptureDevice)host.Capture).PlayToEnd();
    host.Run.Stop(clock.Now);
    replays.Finish(save: true);
    foreach (var g in targets.Where(t => !GameText.DungeonIds.Contains(t.Key.Map) || t.Key.Map >= 900_000).GroupBy(t => t.Key.Map))
    {
        Console.Error.WriteLine($"Gegner in Karte {g.Key} ({GameText.DungeonName(g.Key)}):");
        foreach (var t in g.OrderByDescending(t => t.Value.Hp).Take(12))
            Console.Error.WriteLine($"   {t.Value.Name} ({t.Key.Code}) Boss={t.Value.Boss} Leben {t.Value.Hp:N0} Schaden {t.Value.Damage:N0} Treffer {t.Value.Hits}");
    }
    // Gegner je Instanz (Mob-Code, Boss laut Spieldaten, Leben, Schaden der Gruppe) – zum Prüfen unbekannter Dungeons
    foreach (var f in Directory.EnumerateFiles(AetherDPS.Engine.Replay.ReplayRecorder.Folder(host.Get<MeterOptions>()), "*.json"))
        if (AetherDPS.Engine.Replay.FightReplay.Load(f) is { } r)
        {
            Console.Error.WriteLine($"Instanz {r.MapId}: {r.Dungeon}");
            foreach (var g in r.Hits.Where(h => r.Actor(h.Actor)?.IsPlayer == true).GroupBy(h => h.Target)
                         .Select(g => (Actor: r.Actor(g.Key), Damage: g.Sum(h => h.Damage))).Where(x => x.Actor is { IsPlayer: false })
                         .OrderByDescending(x => x.Actor!.MaxHp).Take(8))
                Console.Error.WriteLine($"   {g.Actor!.Name} ({g.Actor.MobCode}) Boss={g.Actor.IsBoss} Leben {g.Actor.MaxHp:N0} Schaden {g.Damage:N0}");
        }
    if (data.BossItem(DateTime.Now) is { } fb) data.Enqueue(fb);
    if (api is not null) Console.WriteLine(await data.FlushAsync() ? $"Gesendet an {api}" : "Senden fehlgeschlagen");
    Console.WriteLine(data.Pending > 0 ? data.PendingJson() : data.Sent.FirstOrDefault()?.Json ?? "Nichts zu senden.");
    return 0;
}

// Gespeicherte Läufe (Laeufe\*.json) als Community-Läufe ins eigene Konto. Ältere Läufe kennen weder Dungeon noch Boss-Code:
// beides aus den Spieldaten (Bossname → NPC mit Dungeon). Gesendet wird wie von der App, also ohne Namen.
static async Task<int> AccountImport(string folder, string api, string token)
{
    Loc.Load("de");
    GameText.Apply("de");
    var npcs = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "GameData", "de", "npcs.json")))!.AsObject();
    var bossByName = new Dictionary<string, (int Npc, int Dungeon)>();
    foreach (var (id, n) in npcs)
        if (n?["isBoss"]?.GetValue<bool>() == true && n["name"]?.GetValue<string>() is { } name)
            bossByName.TryAdd(name, (int.Parse(id), n["dungeonId"]?.GetValue<int>() ?? 0));

    var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli-" + Guid.NewGuid().ToString("N"));
    var replay = Path.Combine(dataDir, "leer.txt");
    Directory.CreateDirectory(dataDir);
    CaptureFile.Write(replay, []);
    using var host = new MeterHost(new MeterOptions { DataDir = dataDir, ReplayFile = replay });
    var settings = host.Get<MeterSettings>();
    settings.CommunityData = true;
    settings.CharacterServer ??= "#1317";
    settings.AccountToken = token;
    settings.CommunityHealthDay = DateTime.UtcNow.ToString("yyyy-MM-dd");   // keine Gesundheitsmeldung aus dem Import
    using var data = new AetherDPS.Engine.Community.CommunityData(settings, host.Get<MeterOptions>(), host.Get<FieldBosses>(),
        host.Run, host.Get<RunArchive>(), host.Get<PartyRoster>(), host.Get<StaggerTracker>(), host.Get<DeathRecap>(),
        host.Get<AetherDPS.Engine.Radar.BotRadar>(), host.Get<ZoneTracker>(), host.Get<AetherDPS.Engine.Community.PatchDetector>(),
        host.Get<AetherDPS.Engine.Community.ProfileHistory>(), () => api, new Version(0, 0, 0));
    data.Start();

    var json = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
    int count = 0;
    foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order())
    {
        if (System.Text.Json.JsonSerializer.Deserialize<ArchivedRun>(File.ReadAllText(file), json) is not { } run) continue;
        var bosses = run.Bosses.Select(b => b.Npc > 0 || !bossByName.TryGetValue(b.Name, out var x) ? b : b with { Npc = x.Npc }).ToList();
        int dungeon = run.DungeonId > 0 ? run.DungeonId
            : run.Bosses.Select(b => bossByName.TryGetValue(b.Name, out var x) ? x.Dungeon : 0).FirstOrDefault(d => d > 0);
        var fixedRun = run with { Bosses = bosses, DungeonId = dungeon, MapId = run.MapId > 0 ? run.MapId : dungeon, InInstance = run.InInstance || dungeon > 0 };
        if (data.BuildRun(fixedRun, DateTime.Now) is not { } item) continue;
        data.Enqueue(item);
        count++;
        Console.WriteLine($"{Path.GetFileName(file)}: Dungeon {dungeon}, {bosses.Count(b => b.Npc > 0)} Bosse");
    }
    bool ok = count == 0 || await data.FlushAsync();
    Console.WriteLine(ok ? $"{count} Läufe ins Konto geladen." : "Senden fehlgeschlagen.");
    return ok ? 0 : 1;
}

static int FightRun(string path, string? target, bool names)
{
    Loc.Load("de");
    // fertiges Replay (JSON) direkt auswerten
    if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        return FightReport(AetherDPS.Engine.Replay.FightReplay.Load(path), names);
    var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli-" + Guid.NewGuid().ToString("N"));
    using var host = new MeterHost(new MeterOptions { DataDir = dataDir, ReplayFile = path, ReplaySpeed = 0 });
    host.Mode.Activate();   // Schaden auswerten wie im Meter
    var recorder = host.Get<AetherDPS.Engine.Replay.ReplayRecorder>();
    recorder.Always = true;
    recorder.Autosave = false;
    ((ReplayCaptureDevice)host.Capture).PlayToEnd();
    recorder.Finish(save: true);
    // beim Verlassen jeder Instanz speichert der Recorder selbst; das Replay mit den meisten Treffern ist der Dungeon
    var replay = Directory.EnumerateFiles(AetherDPS.Engine.Replay.ReplayRecorder.Folder(new MeterOptions { DataDir = dataDir }), "*.json")
        .Select(AetherDPS.Engine.Replay.FightReplay.Load).Where(r => r is not null).OrderByDescending(r => r!.Hits.Count).FirstOrDefault();
    if (replay is null)
    {
        Console.WriteLine("Kein Bosskampf im Mitschnitt gefunden.");
        return 2;
    }
    if (target is not null) replay.Save(Path.GetFullPath(target));
    return FightReport(replay, names);
}

static int FightReport(AetherDPS.Engine.Replay.FightReplay? replay, bool names)
{
    if (replay is null)
    {
        Console.WriteLine("Replay nicht lesbar.");
        return 2;
    }

    var alias = new Dictionary<int, string>();
    string Who(int id)
    {
        var a = replay.Actor(id);
        if (a is null) return $"#{id}";
        if (!a.IsPlayer || names) return a.IsUser ? $"{a.Name} (du)" : a.Name;
        if (a.IsUser) return "Du";
        return alias.TryGetValue(id, out var n) ? n : alias[id] = $"Spieler {(char)('A' + alias.Count)}";
    }
    string T(int ms) => TimeSpan.FromMilliseconds(ms).ToString(@"m\:ss");

    Console.WriteLine($"{replay.Start:dd.MM. HH:mm}  Karte {replay.MapId} {replay.Dungeon}  Länge {T(replay.LengthMs)}");
    Console.WriteLine($"Einheiten {replay.Actors.Count} (Spieler {replay.Players.Count()}), Positionen {replay.Positions.Count}, Treffer {replay.Hits.Count}, Skills {replay.Casts.Count}, Tode {replay.Deaths.Count}, HP {replay.Hp.Count}, Stagger {replay.Stagger.Count}");
    foreach (var a in replay.Attempts)
    {
        var an = AetherDPS.Engine.Replay.ReplayAnalysis.Analyze(replay, a);
        Console.WriteLine();
        string rest = !a.Kill && !double.IsNaN(an.BossHpEndPercent) ? $", Boss bei {an.BossHpEndPercent:0} %" : "";
        Console.WriteLine($"Versuch {a.Index}: {a.BossName}  {T(a.StartMs)}–{T(a.EndMs)} ({T(a.EndMs - a.StartMs)})  {(a.Kill ? "KILL" : "WIPE")}{rest}  Gruppen-DPS {an.PartyDps:N0}");
        foreach (var d in an.Deaths)
            Console.WriteLine($"   † {T(d.Ms)} {Who(d.Player)}  durch {d.Label} ({d.KillingBlow:N0}), {d.Hits5s} Treffer/{d.Last5s:N0} in 5 s davor");
        foreach (var s in an.Away)
            Console.WriteLine($"   unterwegs {T(s.StartMs)}–{T(s.EndMs)} (Treffer des Bosses auf andere fehlen)");
        foreach (var w in an.Staggers)
            Console.WriteLine($"   Stagger {T(w.StartMs)}–{T(w.EndMs)} {(w.Broken ? "gebrochen" : w.EndedByKill ? "lief beim Kill noch" : $"nicht gebrochen, {w.Left * 100 / Math.Max(1, w.Max)} % übrig")}  "
                + string.Join(", ", w.ByPlayer.OrderByDescending(x => x.Value).Select(x => $"{Who(x.Key)} {x.Value * 100 / Math.Max(1, w.Max)} %")));
        foreach (var k in an.BossSkills.Take(6))
            Console.WriteLine($"   {k.Label,-14} {k.Casts,3}× benutzt, {k.Hits,3} Treffer auf {k.Targets} Spieler (bis {k.MaxTargets} gleichzeitig), {k.Damage:N0}");
        Console.WriteLine($"   Flächenschaden: {an.Aoes.Count}× – " + string.Join(", ", an.Aoes.Take(8).Select(e => $"{T(e.Ms)} {e.Label}→{e.Targets.Count}")));
        foreach (var p in an.Players)
            Console.WriteLine($"   {Who(p.Player),-14} DPS {p.Dps,8:N0}  erlitten {p.Taken,10:N0}  in Flächen {p.AoeHits}  Tode {p.Deaths}{(p.Late ? $"  kam bei {T(p.JoinedMs)} dazu" : "")}");
    }
    return 0;
}

// Bot-Radar ohne Fenster: radar <mitschnitt.txt> oder radar live [sekunden]. Namen nur mit --namen, sonst Pseudonyme.
static int RadarRun(string source, int seconds, bool names)
{
    Loc.Load("de");
    var live = source == "live";
    var demo = source == "demo";
    var dataDir = Path.Combine(Path.GetTempPath(), live ? "aetherdps-cli-radar" : "aetherdps-cli-" + Guid.NewGuid().ToString("N"));
    using var host = new MeterHost(live || demo
        ? new MeterOptions { DataDir = dataDir }
        : new MeterOptions { DataDir = dataDir, ReplayFile = Path.GetFullPath(source), ReplaySpeed = 0 });
    var radar = host.Get<AetherDPS.Engine.Radar.BotRadar>();
    var alias = new Dictionary<string, string>();
    void Print()
    {
        var list = radar.Snapshot();
        var sight = radar.SightRadius;
        Console.WriteLine($"── {radar.Now:HH:mm:ss}  {list.Count} Spieler  Sichtweite {(sight is { } s ? $"≈ {s.Meters:0} m aus {s.Samples} Sichtungen" : "noch unbekannt")}  eigene Position {(radar.SelfPosition is { } me ? $"{me.X:0}/{me.Y:0}" : "–")}");
        foreach (var e in list.Take(25))
        {
            var who = names ? e.Name : alias.TryGetValue(e.Name, out var a) ? a : alias[e.Name] = $"Spieler {alias.Count + 1}";
            var top = string.Join(" | ", e.Verdict.Signals.Where(s => s.HasData).Select(s => $"{s.Key} {s.Points}/{s.Weight}"));
            Console.WriteLine($"{e.Verdict.Score,3} {e.Verdict.Level,-10} {who,-14} {(e.Present ? "da " : "weg")} {e.Streak.TotalMinutes,5:0} min  Wege {e.Path.Count,5}  Skills {e.Skills,4}  {top}");
        }
    }
    if (live)
    {
        host.Pipeline.Start();
        for (int s = 0; s < seconds; s += 30)
        {
            Thread.Sleep(TimeSpan.FromSeconds(30));
            Print();
        }
        host.Pipeline.Stop();
        radar.Flush();
    }
    else
    {
        if (demo)
            foreach (var (ms, packet) in RadarDemo.Scene(DateTimeOffset.Now.ToUnixTimeMilliseconds() - 80 * 60_000, TimeSpan.FromMinutes(80)))
                host.Feed(packet, ms);
        else ((ReplayCaptureDevice)host.Capture).PlayToEnd();
        Print();
    }
    // Messwerte je Spieler mit genug Daten (ohne Namen)
    foreach (var e in radar.Snapshot().Where(e => e.Path.Count > 100 || e.Skills > 50))
    {
        Console.WriteLine($"  {(names ? e.Name : alias.GetValueOrDefault(e.Name, "?"))}: {e.Verdict.Score} {e.Verdict.Level}");
        foreach (var sig in e.Verdict.Signals) Console.WriteLine($"    {sig.Key,-10} {sig.Strength:0.00}  {sig.Detail}");
    }
    return 0;
}

// Live mitlesen (ohne Fenster, parallel zum Meter): Feldboss-Liste, Karte, Zeitlimit melden, danach Mitschnitt speichern.
// Der Mitschnitt enthält Spielernamen – nur lokal auswerten, nie committen.
static int Live(string path, int seconds)
{
    var dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cli-live");
    using var host = new MeterHost(new MeterOptions { DataDir = dataDir });
    var dispatch = host.Get<AionDpsMeter.Services.PacketProcessing.Routing.PacketDispatchService>();
    var counts = new Dictionary<ushort, int>();
    var previous = dispatch.Observer;
    dispatch.Observer = (op, data) =>
    {
        previous?.Invoke(op, data);
        lock (counts) counts[op] = counts.GetValueOrDefault(op) + 1;
        if (op == FieldBosses.OpList)
        {
            var list = FieldBosses.Parse(data);
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} 0x9101 len={data.Length} → {(list is null ? "NICHT LESBAR " + Convert.ToHexString(data.AsSpan(0, Math.Min(64, data.Length))) : $"Karte {list.Map}, {list.Entries.Count} Bosse")}");
        }
        if (op == ZoneTracker.OpMapLoad) Console.WriteLine($"{DateTime.Now:HH:mm:ss} Karte {ZoneTracker.ParseMapId(data)}");
    };
    host.Pipeline.Start();
    Console.WriteLine($"Lese {seconds} s mit …");
    for (int s = 0; s < seconds; s += 5)
    {
        Thread.Sleep(TimeSpan.FromSeconds(5));
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} Server: {(host.Capture as AionDpsMeter.Services.PacketCapture.CaptureDevice)?.ServerAddress?.ToString() ?? "–"}");
    }
    host.Pipeline.Stop();
    var saved = host.Recorder.SaveSnapshot(Path.GetDirectoryName(path)!, "live", "cli");
    Console.WriteLine($"Pakete: {counts.Values.Sum()}, Opcodes: {counts.Count}, 0x9101: {counts.GetValueOrDefault(FieldBosses.OpList)}");
    Console.WriteLine("Häufigste: " + string.Join(", ", counts.OrderByDescending(c => c.Value).Take(12).Select(c => $"{c.Key:X4}×{c.Value}")));
    Console.WriteLine($"Mitschnitt: {saved ?? "–"}");
    return 0;
}
