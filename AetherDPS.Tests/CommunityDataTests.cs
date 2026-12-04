using System.Net;
using System.Text.Json.Nodes;
using AetherDPS.Engine;
using AetherDPS.Engine.Community;

namespace AetherDPS.Tests;

/// <summary>Community-Daten: keine Namen, Plätze statt Spieler, gleicher Lauf = gleicher Fingerabdruck, nur mit Zustimmung.</summary>
public sealed class CommunityDataTests : IDisposable
{
    private readonly string dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-tests", Guid.NewGuid().ToString("N"));
    private readonly string originalDir = Environment.CurrentDirectory;
    private readonly MeterHost host;
    private readonly FakeHandler handler = new();

    public CommunityDataTests()
    {
        Loc.Load("de");
        host = new MeterHost(new MeterOptions { DataDir = dataDir });
        var settings = host.Get<MeterSettings>();
        settings.CharacterServer = "#1317";
        settings.CharacterName = "Lysandra";
    }

    private CommunityData Create() => new(host.Get<MeterSettings>(), host.Get<MeterOptions>(), host.Get<FieldBosses>(),
        host.Get<RunTracker>(), host.Get<RunArchive>(), host.Get<PartyRoster>(), host.Get<StaggerTracker>(), host.Get<DeathRecap>(),
        host.Get<Engine.Radar.BotRadar>(), host.Get<ZoneTracker>(), host.Get<PatchDetector>(), host.Get<ProfileHistory>(),
        () => "https://api.test", new Version(0, 9, 3), handler);

    private static ArchivedRun Run(bool instance = true, bool swap = false)
    {
        var me = new ArchivedPlayer(101, "Lysandra", true, 10, 600_000, 2_000, 60, 0, 95,
            [new RunSkill("Bohrpfeil", 300_000, 50, 40, 30, 11000001), new RunSkill("Beschwörung: Geist", 1, 0, 1, 0, 0)],
            [new RunBuff("Fokus", 80, 3, 20000)], 12_345);
        var mate = new ArchivedPlayer(102, "Nachtfalke", false, 5, 400_000, 1_300, 40, 1, 90, [], [], 50_000);
        var bosses = new List<RunBoss>
        {
            new("Ruthilis", TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(180), true, 1_000_000, 2, 1_000_000, 2_400_001),
            new("Ohne Code", TimeSpan.Zero, TimeSpan.FromSeconds(5), true, 1_000, 1, 1_000, 0),
        };
        var players = swap ? new List<ArchivedPlayer> { mate, me } : [me, mate];
        return new ArchivedRun("x", new DateTime(2026, 10, 17, 20, 7, 31), 600, 400, "Draupnir", 1_000_000, 3_300,
            players, bosses, DungeonId: 600123, MapId: 600123, InInstance: instance);
    }

    [Fact]
    public void Lauf_ohne_Namen_mit_Plaetzen()
    {
        var item = Create().BuildRun(Run(), DateTime.Now)!;
        string json = item.ToJsonString();
        Assert.DoesNotContain("Lysandra", json);
        Assert.DoesNotContain("Nachtfalke", json);
        Assert.Equal("run", (string)item["k"]!);
        Assert.Equal(1317, (int)item["srv"]!);
        // Start auf die Viertelstunde abgerundet
        Assert.Equal(0, (long)item["start"]! % 900);
        var party = item["party"]!.AsArray();
        Assert.Equal(2, party.Count);
        Assert.True((bool)party[0]!["me"]!);   // du zuerst
        Assert.Equal(10, (int)party[0]!["cls"]!);
        // Boss ohne NPC-Code fällt weg
        Assert.Single(item["bosses"]!.AsArray());
        Assert.Equal(2_400_001, (int)item["bosses"]![0]!["npc"]!);
        // eigene Rotation nur mit Skill-Ids (Beschwörung ohne Id fällt weg)
        var skills = item["me"]!["skills"]!.AsArray();
        Assert.Single(skills);
        Assert.Equal(11000001, (int)skills[0]!["id"]!);
    }

    [Fact]
    public void Nur_Instanzen_mit_Boss()
    {
        Assert.Null(Create().BuildRun(Run(instance: false), DateTime.Now));
    }

    [Fact]
    public void Gleicher_Lauf_gleicher_Fingerabdruck()
    {
        var a = Run();
        var b = Run(swap: true);   // anderer Sender: andere Reihenfolge, gleicher Lauf
        var bosses = a.Bosses.Where(x => x.Npc > 0).ToList();
        Assert.Equal(CommunityData.Fingerprint(a, bosses), CommunityData.Fingerprint(b, bosses));
        Assert.Equal(16, CommunityData.Fingerprint(a, bosses).Length);
    }

    [Fact]
    public async Task Ohne_Zustimmung_wird_nichts_gesendet()
    {
        var data = Create();
        data.Start();
        host.Get<MeterSettings>().CommunityData = false;
        Assert.False(await data.FlushAsync());
        Assert.Empty(handler.Bodies);
        data.Dispose();
    }

    [Fact]
    public async Task Senden_gebuendelt_ohne_Kennung()
    {
        var settings = host.Get<MeterSettings>();
        settings.CommunityData = true;
        var data = Create();
        data.Start();
        Assert.True(await data.FlushAsync());   // Gesundheitsmeldung des Tages
        var body = JsonNode.Parse(Assert.Single(handler.Bodies))!;
        Assert.Equal(CommunityData.Schema, (int)body["schema"]!);
        Assert.Equal("0.9.3", (string)body["v"]!);
        Assert.Equal("health", (string)body["items"]![0]!["k"]!);
        // keine Kennung des Rechners, kein Name
        Assert.Equal(["schema", "v", "lang", "items"], body.AsObject().Select(kv => kv.Key));
        Assert.Equal(0, data.Pending);
        Assert.True(Assert.Single(data.Sent).Ok);

        // Server weg: bleibt liegen und geht beim nächsten Mal mit
        settings.CommunityHealthDay = null;
        handler.Status = HttpStatusCode.ServiceUnavailable;
        Assert.False(await data.FlushAsync());
        Assert.Equal(1, data.Pending);
        data.Dispose();
    }

    [Fact]
    public void Vorschau_Einstellungen_einmal_uebernehmen()
    {
        var settings = host.Get<MeterSettings>();
        File.WriteAllText(Path.Combine(dataDir, "vorschau-einstellungen.json"),
            "{\"TestCapture\": true, \"AutoTrack\": true, \"CommunityData\": true, \"Unbekannt\": 1}");
        Assert.Equal(["TestCapture", "AutoTrack", "CommunityData"], settings.ApplyOverrides(dataDir));
        Assert.True(settings.TestCapture && settings.AutoTrack && settings.CommunityData == true);
        Assert.False(File.Exists(Path.Combine(dataDir, "vorschau-einstellungen.json")));
        Assert.True(MeterSettings.Load(dataDir).TestCapture);   // gespeichert
        Assert.Empty(settings.ApplyOverrides(dataDir));          // nur einmal
    }

    public void Dispose()
    {
        host.Dispose();
        Environment.CurrentDirectory = originalDir;
        try { Directory.Delete(dataDir, true); } catch (IOException) { }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.NoContent;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://api.test/v1/community", request.RequestUri!.ToString());
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(Status);
        }
    }
}
