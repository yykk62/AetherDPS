using System.Text.Encodings.Web;
using System.Text.Json;
using AetherDPS.App;
using AetherDPS.App.ViewModels;
using AetherDPS.App.Views;
using AetherDPS.Engine;
using AetherDPS.Engine.Capture;
using AetherDPS.Engine.Community;
using AetherDPS.Engine.Radar;
using AetherDPS.Engine.Testing;
using AetherDPS.Engine.Updates;
using AionDpsMeter.Services.PacketCapture;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;

namespace AetherDPS.UiTests;

/// <summary>
/// Neues Hauptfenster (docs/DESIGN.md), Ort für Ort. Rendert in doppelter Auflösung; mit
/// AETHERDPS_SHOTS=&lt;Ordner&gt; werden die Bilder als shell_*.png gespeichert.
/// </summary>
public sealed class ShellTests : IDisposable
{
    private readonly string dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-shell", Guid.NewGuid().ToString("N"));
    private ServiceProvider? provider;

    /// <summary>Gruppe mit Pseudonymen, Klasse über die ID (11 Gladiator … 18 Kantor).</summary>
    private static readonly (long Id, string Name, bool User, int Class, double Power)[] Crew =
    [
        (201, "Elyndra", true, 14, 1.0),
        (202, "Nachtfalke", false, 13, 1.08),
        (203, "Lunaria", false, 15, 1.03),
        (204, "Kaelthar", false, 11, 0.86),
    ];

    private const int DemoDungeon = 600062;

    private static readonly string[] Skills = ["Zielpfeil", "Scharfschuss", "Schnellfeuer", "Spiralpfeil", "Greifenpfeil", "Sprengpfeil"];
    private static readonly double[] Weights = [0.37, 0.21, 0.15, 0.11, 0.09, 0.07];

    private ServiceProvider Start(bool withRuns, string self = "Elyndra", bool preview = false)
    {
        Loc.Load("de");
        GameText.Apply("de");
        Directory.CreateDirectory(dataDir);
        Environment.CurrentDirectory = dataDir;
        var settings = MeterSettings.Load(dataDir);
        settings.CharacterName = self;
        settings.CharacterClassId = 14;
        settings.CharacterServer = "#1317";
        settings.Save();
        if (withRuns)
        {
            WriteRuns();
            WriteHistory(self);
        }
        var replay = Path.Combine(dataDir, "leer.txt");
        CaptureFile.Write(replay, []);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAetherDPS(new MeterOptions { DataDir = dataDir, ReplayFile = replay });
        services.AddSingleton<IPacketCaptureDevice>(new ReadmeMedia.ShowcaseCapture());   // „Verbunden“ statt „Wiedergabe“
        // Vorschau-Build (eigener Update-Kanal) zeigt zusätzlich das Bot-Radar
        services.AddSingleton(new UpdateService(dataDir, new Version(0, 9, 0), previewFeed: preview ? "file:///C:/Vorschau/latest.json" : null));
        services.AddAetherDPSUi();
        services.AddSingleton(new Armory(new FakeNcsoft()));
        provider = services.BuildServiceProvider();
        App.App.Services = provider;
        provider.GetRequiredService<MainViewModel>();
        return provider;
    }

    [AvaloniaFact]
    public void Jetzt_nach_dem_Lauf()
    {
        Start(withRuns: true);
        var now = provider!.GetRequiredService<NowViewModel>();
        var shell = provider!.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow(shell);
        Assert.True(now.HasResult);
        Assert.True(now.HasHistory);
        Assert.True(now.TimeBest);
        Assert.Equal(4, now.Players.Count);
        Assert.Equal(3, now.Bosses.Count);
        Assert.True(now.Progress.HasData);
        Assert.True(now.Progress.CombatPowerUp);
        Snap(window, "shell_jetzt");
        Snap(new ShellWindow(shell) { Height = 980 }, "shell_jetzt_ganz");
    }

    [AvaloniaFact]
    public void Kaempfe_mit_Laeufen()
    {
        Start(withRuns: true);
        var shell = provider!.GetRequiredService<ShellViewModel>();
        shell.Show(HubViewModel.TabRuns);
        var runs = shell.Hub.Runs;
        Assert.Equal(5, runs.Runs.Count);
        Assert.True(runs.Runs[0].IsSelected);
        Assert.Equal(4, runs.Players.Count);
        Assert.True(runs.HasPlayer);
        Snap(new ShellWindow(shell) { Height = 1060 }, "shell_kaempfe");

        // Löschen mit Rückgängig
        var id = runs.SelectedRun!.Id;
        runs.DeleteRunCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(runs.Runs, r => r.Id == id);
        Assert.True(runs.CanUndo);
        runs.UndoCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(runs.Runs, r => r.Id == id);
    }

    [AvaloniaFact]
    public void Daevas_eigenes_Profil_mit_Verlauf()
    {
        Start(withRuns: true, self: "Testheld");
        var shell = provider!.GetRequiredService<ShellViewModel>();
        shell.Show(HubViewModel.TabProfile);
        var profile = shell.Hub.Profile;
        profile.EnsureLoaded();
        for (int i = 0; i < 60 && !profile.HasProfile; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(50);
        }
        Assert.True(profile.HasProfile);
        Assert.True(profile.IsSelf);
        Assert.True(profile.Progress.HasTrend);
        Snap(new ShellWindow(shell) { Height = 1100 }, "shell_profil_verlauf");
    }

    [AvaloniaFact]
    public void Jetzt_Weltboss_ohne_Vergleich()
    {
        Start(withRuns: true);
        // neuester Lauf: Weltboss in der offenen Welt – darf keine Bestzeit und keinen Vergleich auslösen
        var start = DateTime.Now.AddMinutes(-3);
        var players = new List<ArchivedPlayer> { new(201, "Elyndra", true, 14, 900_000, 15_300, 100, 0, 90, [], [], 0) };
        var run = new ArchivedRun(start.ToString("yyyyMMdd_HHmmss"), start, 63, 41, "Henker Nemok", 900_000, 15_300, players,
            [new RunBoss("Henker Nemok", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(41), true, 900_000, 1, 900_000)], 0, 1010, false);
        File.WriteAllText(Path.Combine(dataDir, "Laeufe", run.Id + ".json"), JsonSerializer.Serialize(run));
        var now = provider!.GetRequiredService<NowViewModel>();
        var shell = provider!.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow(shell);
        Assert.Equal("Henker Nemok", now.RunName);
        Assert.False(now.TimeBest);
        Assert.False(now.HasHistory);
        Snap(window, "shell_jetzt_welt");
    }

    [AvaloniaFact]
    public void Jetzt_ohne_Lauf()
    {
        Start(withRuns: false);
        var now = provider!.GetRequiredService<NowViewModel>();
        var window = new ShellWindow(provider!.GetRequiredService<ShellViewModel>());
        Assert.False(now.HasResult);
        Snap(window, "shell_jetzt_leer");
    }

    [AvaloniaFact]
    public void Daevas_Bot_Radar()
    {
        Start(withRuns: false, preview: true);
        var radar = provider!.GetRequiredService<BotRadar>();
        var stream = provider!.GetRequiredService<TcpStreamBuffer>();
        long start = DateTimeOffset.Now.ToUnixTimeMilliseconds() - 80 * 60_000;
        foreach (var (ms, packet) in RadarDemo.Scene(start, TimeSpan.FromMinutes(80)))
            stream.AddData("demo:1->demo:2", packet, ms);

        var shell = provider!.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow(shell);
        shell.Place = ShellViewModel.PlaceDaevas;
        shell.GoDaevasCommand.Execute("2");
        Assert.True(shell.Radar.Available);
        // Unauffällige sind zusammengeklappt, solange jemand auffällt
        Assert.Equal(RadarDemo.BotNames.Length, shell.Radar.Rows.Count);
        Assert.True(shell.Radar.HasCalmToggle);
        Assert.Equal(BotLevel.Likely, shell.Radar.Rows[0].Level);
        Assert.Equal(shell.Radar.Rows[0], shell.Radar.Selected);
        // automatisch gewählt: kein Profil geladen, nur der Knopf (ohne Klick geht nichts zu NCSOFT)
        Assert.False(shell.Radar.ShowsProfile);
        Snap(window, "shell_radar");

        shell.Radar.ToggleCalmCommand.Execute(null);
        Assert.Equal(RadarDemo.BotNames.Length + RadarDemo.HumanNames.Length + RadarDemo.FriendNames.Length, shell.Radar.Rows.Count);
        // Freunde: Gruppe ja, Verdacht nein
        shell.Radar.SelectByNameCommand.Execute(RadarDemo.FriendNames[0]);
        Assert.True(shell.Radar.HasPartners);
        Assert.Equal(BotLevel.Normal, shell.Radar.Selected!.Level);
        Snap(window, "shell_radar_freunde");

        shell.Radar.SelectCommand.Execute(shell.Radar.Rows.First(r => r.Name == RadarDemo.HumanNames[0]));
        // Klick: Profil von NCSOFT (hier die Test-Antwort) mit Ausrüstung
        WaitForProfile(shell.Radar);
        Assert.True(shell.Radar.HasProfile);
        Assert.NotEmpty(shell.Radar.ProfileGear);
        Assert.Equal(BotLevel.Normal, shell.Radar.Rows[^1].Level);
        Snap(window, "shell_radar_mensch");
    }

    [AvaloniaFact]
    public void Bot_Radar_Umgebung()
    {
        Start(withRuns: false, preview: true);
        provider!.GetRequiredService<BotRadar>();
        var stream = provider!.GetRequiredService<TcpStreamBuffer>();
        long start = DateTimeOffset.Now.ToUnixTimeMilliseconds() - 80 * 60_000;
        foreach (var (ms, packet) in RadarDemo.Scene(start, TimeSpan.FromMinutes(80))) stream.AddData("demo:1->demo:2", packet, ms);
        // eigener Charakter (0x3633: Entity) und eigene Position (0x373C), wie das Spiel sie bei einem Skill schickt
        long now = start + 80 * 60_000;
        stream.AddData("demo:1->demo:2", [0x0D, 0x33, 0x36, 0x8F, 0x4E, 0, 0, 0, 0, 0], now - 2_000);   // Länge = Body + 4
        stream.AddData("demo:1->demo:2", SyntheticPackets.Position(9999, 112_600, -47_400), now - 1_000);

        var shell = provider!.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow(shell);
        shell.Place = ShellViewModel.PlaceDaevas;
        shell.GoDaevasCommand.Execute("2");
        shell.Radar.ShowSurroundCommand.Execute(null);
        Assert.True(shell.Radar.IsSurround);
        Assert.True(shell.Radar.SurroundCenterIsSelf);
        Assert.Equal(RadarDemo.BotNames.Length, shell.Radar.SurroundPlayers!.Count);
        Snap(window, "shell_radar_umgebung");

        // Klick auf einen Punkt: bleibt auf der Karte, er wird hervorgehoben, die anderen verblassen, unten die Begründung
        shell.Radar.PickFromMapCommand.Execute(RadarDemo.BotNames[1]);
        Assert.True(shell.Radar.IsSurround);
        Assert.True(shell.Radar.HasFocus);
        Assert.Equal(RadarDemo.BotNames[1], shell.Radar.Selected!.Name);
        Assert.Single(shell.Radar.SurroundPlayers!, p => !p.Dimmed);
        Assert.True(shell.Radar.FocusHasSignals);
        WaitForProfile(shell.Radar);
        Assert.True(shell.Radar.HasProfile);   // Klick auf den Punkt lädt das NCSOFT-Profil
        Snap(window, "shell_radar_fokus");

        // „Ganze Begründung“: in die Liste
        shell.Radar.OpenFocusInListCommand.Execute(null);
        Assert.True(shell.Radar.IsList);
        Assert.Equal(RadarDemo.BotNames[1], shell.Radar.Selected!.Name);
    }

    [AvaloniaFact]
    public void Kaempfe_Replay()
    {
        Start(withRuns: true, preview: true);
        // erfundenes Replay; mit AETHERDPS_REPLAY=<datei.json> ein eigenes (lokal, nie ins Repo)
        var folder = Path.Combine(dataDir, "Replays");
        if (Environment.GetEnvironmentVariable("AETHERDPS_REPLAY") is { Length: > 0 } own && File.Exists(own))
            File.Copy(own, Path.Combine(Directory.CreateDirectory(folder).FullName, "20261014_024600_600032.json"));
        else ReplayDemo.Build().Save(Path.Combine(folder, "20261014_024600_600032.json"));

        var shell = provider!.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow(shell);
        shell.Place = ShellViewModel.PlaceFights;
        shell.GoFightsCommand.Execute("1");
        var replays = shell.Replays;
        replays.LoadFiles();
        Assert.True(replays.HasReplay);
        Assert.NotNull(replays.Analysis);
        Assert.False(replays.Attempt!.Kill);   // zuerst der Wipe
        // kurz vor dem Ende des gescheiterten Staggers
        var failed = replays.Analysis!.Staggers.First(s => !s.Broken);
        replays.SeekCommand.Execute(failed.EndMs - 3_000);
        Snap(window, "shell_replay");
        // spielt nicht von selbst (der Timer darf erst mit „Abspielen“ laufen)
        Assert.False(replays.IsPlaying);
        Assert.InRange(replays.TimeMs, failed.StartMs, failed.EndMs);

        // Kampfbeginn: Boss und Lebensleiste sind da, auch wenn er noch steht
        var attempt = replays.Attempt!;
        Assert.NotNull(AetherDPS.Engine.Replay.ReplayAnalysis.BossAt(replays.Replay!, attempt, attempt.StartMs));
        replays.SeekCommand.Execute(attempt.StartMs + 2_000);
        Snap(window, "shell_replay_start");
        // Wipe-Mechanik: lädt (Kreis mit Countdown), dann der Einschlag mit den Getroffenen
        var wipe = replays.Analysis!.Wipe;
        Assert.NotNull(wipe);
        Assert.True(replays.HasCause);
        Assert.Contains(replays.Events, e => e.Kind == "wipe");
        replays.SeekCommand.Execute((wipe!.CastMs + wipe.Ms) / 2);
        Snap(window, "shell_replay_wipe");
        replays.SeekCommand.Execute(wipe.Ms + 600);
        Snap(window, "shell_replay_impact");

        // Tastatur: ← springt 5 s zurück, Leertaste spielt ab und hält an
        var view = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<ReplayView>().First();
        double before = replays.TimeMs;
        view.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Left });
        Assert.Equal(before - 5_000, replays.TimeMs, 1);
        view.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Space });
        Assert.True(replays.IsPlaying);
        view.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Space });
        Assert.False(replays.IsPlaying);
    }

    [AvaloniaFact]
    public void Jetzt_Waehrungen_dieser_Sitzung()
    {
        Start(withRuns: true, preview: true);
        var currencies = provider!.GetRequiredService<Currencies>();
        provider!.GetRequiredService<Commissions>();   // hört wie in der App ab dem Start mit
        var dispatch = provider!.GetRequiredService<AionDpsMeter.Services.PacketProcessing.Routing.PacketDispatchService>();
        static byte[] Item(ushort op, int id, long amount) =>
            [24, (byte)(op & 0xFF), (byte)(op >> 8), .. BitConverter.GetBytes(id), .. BitConverter.GetBytes(amount), 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var t = DateTime.Now.AddMinutes(-35);
        currencies.Clock = () => t;
        dispatch.Observer!(Currencies.OpInventory, Item(Currencies.OpInventory, 930_100_001, 36_000));
        dispatch.Observer!(Currencies.OpInventory, Item(Currencies.OpInventory, 930_100_031, 412_908));
        // ein Riss-Besuch: 15 000 Kinah (gebunden) und 2 000 Abysspunkte
        dispatch.Observer!(Currencies.OpInventory, Item(Currencies.OpInventory, 930_100_003, 4_161));
        t = t.AddMinutes(5);
        dispatch.Observer!(ZoneTracker.OpMapLoad, AetherDPS.Engine.Testing.SyntheticPackets.MapLoad(320_016, 3));
        t = t.AddMinutes(1);
        dispatch.Observer!(Currencies.OpUpdate, Item(Currencies.OpUpdate, 930_100_001, 51_000));
        dispatch.Observer!(Currencies.OpUpdate, Item(Currencies.OpUpdate, 930_100_003, 6_161));
        dispatch.Observer!(ZoneTracker.OpMapLoad, AetherDPS.Engine.Testing.SyntheticPackets.MapLoad(1110, 4));
        currencies.Clock = () => DateTime.Now;
        dispatch.Observer!(Currencies.OpUpdate, Item(Currencies.OpUpdate, 930_100_001, 318_000));
        dispatch.Observer!(Currencies.OpUpdate, Item(Currencies.OpUpdate, 930_100_031, 442_040));
        var earnings = provider!.GetRequiredService<SessionEarnings>();
        earnings.Refresh();
        Assert.True(earnings.HasData);
        Assert.Equal(["Kinah (Gesamt)", "Kinah", "Kinah (Gebunden)", "Abysspunkte"], earnings.Rows.Select(r => r.Name));
        Assert.True(earnings.HasActivities);
        var rift = Assert.Single(earnings.Activities, a => a.Name == "Raumzeit-Riss");
        Assert.Equal(("1× besucht, 1 Min.", "+15.000 Kinah", "+2.000 Abysspunkte"), (rift.Detail, rift.Main, rift.Other));
        Assert.Contains(earnings.Activities, a => a.Name == "Freie Welt" && a.Main == "+296.132 Kinah");
        Assert.Equal("+311.132", earnings.Rows[0].Gained);
        Assert.Equal("Stand 760.040", earnings.Rows[0].Amount);   // wie im Ressourcen-Fenster des Spiels
        Assert.Equal("+282.000", earnings.Rows[2].Gained);

        // Aufträge: 1 von 5 erledigt, 4 angenommen
        dispatch.Observer!(Commissions.OpList, AetherDPS.Engine.Testing.SyntheticPackets.CommissionList(1,
            (1_302_172, 11, 2), (1_302_121, 12, 4), (1_302_140, 14, 2), (1_302_155, 15, 2), (1_302_137, 13, 2), (1_302_127, 0, 1)));
        var now = provider!.GetRequiredService<NowViewModel>();
        now.Refresh();
        var row = Assert.Single(now.Next, n => n.Title == "Aufträge");
        Assert.Equal(("1/5", "4 angenommen"), (row.Right, row.Detail));

        var shell = provider!.GetRequiredService<ShellViewModel>();
        Snap(new ShellWindow(shell) { Height = 1100 }, "shell_jetzt_sitzung");
    }

    [AvaloniaFact]
    public void Kaempfe_PvP()
    {
        Start(withRuns: true, preview: true);
        // erfundene Gegner (Pseudonyme), wie sie PvpLog in pvp.json ablegt
        var t = new DateTime(2026, 10, 18, 5, 10, 0);
        File.WriteAllText(Path.Combine(dataDir, "pvp.json"), $$$"""
            {"Opponents":{
              "2317|schattenklinge":{"Name":"Schattenklinge","ServerId":2317,"ClassId":13,"Guild":"Nachtwache","KilledYou":3,"KilledByYou":1,
                "First":"{{{t:O}}}","Last":"{{{t.AddMinutes(40):O}}}","Events":[
                {"At":"{{{t:O}}}","YouDied":true,"SkillCode":13350000,"MapId":1110},
                {"At":"{{{t.AddMinutes(12):O}}}","YouDied":false,"SkillCode":14080340,"MapId":1110},
                {"At":"{{{t.AddMinutes(25):O}}}","YouDied":true,"SkillCode":13350000,"MapId":1110},
                {"At":"{{{t.AddMinutes(40):O}}}","YouDied":true,"SkillCode":0,"MapId":1110}]},
              "2317|funkenregen":{"Name":"Funkenregen","ServerId":2317,"ClassId":15,"KilledYou":0,"KilledByYou":2,
                "First":"{{{t:O}}}","Last":"{{{t.AddMinutes(5):O}}}","Events":[]}},
             "UnnamedKills":1}
            """);
        var shell = provider!.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow(shell);
        shell.Place = ShellViewModel.PlaceFights;
        shell.GoFightsCommand.Execute("2");
        Assert.True(shell.IsPvp && shell.Pvp.Available);
        Assert.Equal(2, shell.Pvp.Rows.Count);
        Assert.Equal("Schattenklinge", shell.Pvp.SelectedName);
        Assert.Equal(4, shell.Pvp.Events.Count);
        Assert.Equal(0.25, shell.Pvp.YourShare, 3);
        Snap(window, "shell_pvp");
    }

    [AvaloniaFact]
    public void Bot_Radar_aktualisiert_sich_ohne_Klick()
    {
        Start(withRuns: false, preview: true);
        provider!.GetRequiredService<BotRadar>();
        var stream = provider!.GetRequiredService<TcpStreamBuffer>();
        long start = DateTimeOffset.Now.ToUnixTimeMilliseconds() - 80 * 60_000;
        var scene = RadarDemo.Scene(start, TimeSpan.FromMinutes(80)).ToList();
        foreach (var (ms, packet) in scene.Take(scene.Count / 2)) stream.AddData("demo:1->demo:2", packet, ms);

        var shell = provider!.GetRequiredService<ShellViewModel>();
        shell.Place = ShellViewModel.PlaceDaevas;
        shell.GoDaevasCommand.Execute("2");
        var selected = shell.Radar.Selected!;
        int pointsBefore = shell.Radar.DetailPath!.Count;

        foreach (var (ms, packet) in scene.Skip(scene.Count / 2)) stream.AddData("demo:1->demo:2", packet, ms);
        Thread.Sleep(2_100);
        shell.Hub.Refresh();   // der normale Sekundentakt
        Assert.Same(selected, shell.Radar.Selected);
        Assert.True(shell.Radar.DetailPath!.Count > pointsBefore, $"{pointsBefore} → {shell.Radar.DetailPath!.Count}");
    }

    [AvaloniaFact]
    public void Bot_Radar_nur_in_der_Vorschau()
    {
        Start(withRuns: false);
        var shell = provider!.GetRequiredService<ShellViewModel>();
        Assert.False(shell.Radar.Available);
        Assert.False(provider!.GetRequiredService<BotRadar>().Enabled);
    }

    /// <summary>Profil kommt über die (Test-)NCSOFT-Antwort im Hintergrund; NCSOFT wird höchstens 2×/s gefragt.</summary>
    private static void WaitForProfile(RadarViewModel radar)
    {
        for (int i = 0; i < 200 && !radar.HasProfile; i++)
        {
            Thread.Sleep(50);
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>Fünf Läufe Arkanis, der letzte vor 20 Minuten und mit neuer Bestzeit.</summary>
    private void WriteRuns()
    {
        var folder = Directory.CreateDirectory(Path.Combine(dataDir, "Laeufe")).FullName;
        var json = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        string[] bosses = ["Siliator der Täuschung", "Ruthilis des Schmerzes", "Talisra der Leere"];
        var runs = new (double Minutes, double UserDps, double DaysAgo)[]
        {
            (19.7, 86_400, 9), (20.4, 90_100, 7), (18.9, 93_800, 5), (19.2, 92_500, 2), (18.3, 98_200, 0),
        };
        var rng = new Random(11);
        foreach (var (minutes, userDps, daysAgo) in runs)
        {
            double duration = minutes * 60, combat = duration * 0.62;
            var start = DateTime.Now.AddDays(-daysAgo).AddMinutes(-20 - minutes);
            var dps = Crew.Select(c => userDps * c.Power * (c.User ? 1 : 0.92 + rng.NextDouble() * 0.16)).ToList();
            double total = dps.Sum();
            // Bosse mit Schaden je Spieler (Boss-DPS etwas höher als die Lauf-DPS, Trash zieht sie runter)
            var bossList = new List<RunBoss>();
            var bossDamage = new long[Crew.Length];
            var bossSeconds = new double[Crew.Length];
            double t = 75;
            foreach (var b in bosses)
            {
                double len = combat / bosses.Length * (0.8 + rng.NextDouble() * 0.4);
                var share = Crew.Select((c, i) => (Id: (long)c.Id, Damage: (long)(dps[i] * len * (1.18 + rng.NextDouble() * 0.12)), Seconds: len)).ToList();
                for (int i = 0; i < Crew.Length; i++) { bossDamage[i] += share[i].Damage; bossSeconds[i] += len; }
                long damage = share.Sum(x => x.Damage);
                bossList.Add(new RunBoss(b, TimeSpan.FromSeconds(t), TimeSpan.FromSeconds(len), true, damage, 1, damage, 0, len,
                    share.Select(x => new RunBossPlayer(x.Id, x.Damage, x.Seconds)).OrderByDescending(x => x.Damage).ToList()));
                t += len + duration * 0.38 / bosses.Length;
            }
            var players = Crew.Select((c, i) =>
            {
                long damage = (long)(dps[i] * combat);
                var skills = Skills.Select((n, j) => new RunSkill(n, (long)(damage * Weights[j]), Weights[j] * 100, 60 + rng.Next(140), 24 + rng.NextDouble() * 16)).ToList();
                List<RunBuff> buffs = c.User ? [new("Segen der Kraft", 91.3, 12), new("Heiliger Schild", 64.0, 18), new("Wut", 38.5, 9)] : [];
                return new ArchivedPlayer(c.Id, c.Name, c.User, c.Class, damage, dps[i], dps[i] / total * 100, 0, 92, skills, buffs, (long)(damage * 0.07),
                    bossDamage[i], bossSeconds[i]);
            }).ToList();
            // echter Dungeon (Transzendenz), sonst zählt der Lauf nicht für Vergleiche
            var run = new ArchivedRun(start.ToString("yyyyMMdd_HHmmss"), start, duration, combat, GameText.DungeonName(DemoDungeon) ?? "Arkanis",
                players.Sum(p => p.Damage), total, players, bossList, DemoDungeon, DemoDungeon, true);
            File.WriteAllText(Path.Combine(folder, run.Id + ".json"), JsonSerializer.Serialize(run, json));
        }
    }

    [AvaloniaFact]
    public async Task Einstellungen_Community_Daten_in_der_Vorschau()
    {
        // Nie an den echten Server: eine Adresse, die sicher nicht antwortet
        Environment.SetEnvironmentVariable("AETHERDPS_API", "http://127.0.0.1:9");
        Start(withRuns: false, preview: true);
        var settings = provider!.GetRequiredService<MeterSettings>();
        settings.UsageStats = true;
        var data = provider!.GetRequiredService<AetherDPS.Engine.Community.CommunityData>();
        data.Start();
        var vm = provider!.GetRequiredService<SettingsViewModel>();
        Assert.True(vm.CommunityAvailable);
        Assert.False(vm.CommunityData);
        Assert.Equal(Loc.T("settings.community_off"), vm.CommunityStatus);
        // Einschalten: Gesundheitsmeldung des Tages liegt an (der Server ist im Test nicht erreichbar, sie wartet)
        vm.CommunityData = true;
        await data.FlushAsync();
        Assert.True(settings.CommunityData);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("\"k\": \"health\"", vm.CommunityLast);
        var view = new SettingsView { DataContext = vm };
        view.FindControl<ListBox>("SettingsNav")!.SelectedIndex = 3;   // Reiter Datenschutz
        Snap(new Window { Width = 720, Height = 1000, Content = view }, "shell_einstellungen_community");
        Assert.True(vm.OverlaysOnlyInGame);   // Standard: Overlays nur, solange AION im Vordergrund ist
        var meterView = new SettingsView { DataContext = vm };
        meterView.FindControl<ListBox>("SettingsNav")!.SelectedIndex = 2;   // Reiter Meter (Overlays)
        Snap(new Window { Width = 720, Height = 1000, Content = meterView }, "shell_einstellungen_meter");
        data.Dispose();
        Environment.SetEnvironmentVariable("AETHERDPS_API", null);
    }

    /// <summary>Verlauf des eigenen Charakters über drei Wochen (erfundene Werte).</summary>
    private void WriteHistory(string name = "Elyndra")
    {
        var history = new ProfileHistory(Path.Combine(dataDir, "profil_verlauf.json"));
        var gear = new List<ArmoryItem>
        {
            new("MainHand", "Übungsbogen", "Unique", 10, null), new("Torso", "Übungsharnisch", "Epic", 8, null),
            new("Helmet", "Übungshelm", "Legend", 6, null), new("Ring1", "Übungsring", "Rare", 0, null),
        };
        var start = DateTime.Now.AddDays(-21);
        int[] cp = [68_200, 68_200, 68_900, 69_400, 69_400, 70_300, 70_800, 71_100, 71_900, 72_435];
        for (int i = 0; i < cp.Length; i++)
        {
            var at = start.AddDays(i * 21.0 / (cp.Length - 1));
            history.Add(new ArmoryProfile(name, "Hogalum", 1317, "Waldläufer", 45, 1_260 + i * 5, cp[i], "Elyos", gear, [], at) { ClassId = 14 }, at);
        }
    }

    private static void Snap(Window window, string name)
    {
        const double scale = 2;
        window.Show();
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        var size = window.Bounds.Size;
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale)),
            new Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        if (Environment.GetEnvironmentVariable("AETHERDPS_SHOTS") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            bitmap.Save(Path.Combine(dir, name + ".png"));
        }
        window.Close();
    }

    public void Dispose()
    {
        provider?.Dispose();
        try { Directory.Delete(dataDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
