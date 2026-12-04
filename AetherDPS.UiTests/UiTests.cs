using System.Text.RegularExpressions;
using AetherDPS.App;
using AetherDPS.App.Services;
using AetherDPS.App.ViewModels;
using AetherDPS.App.Views;
using AetherDPS.Engine;
using AetherDPS.Engine.Capture;
using AetherDPS.Engine.Community;
using AetherDPS.Engine.Testing;
using AetherDPS.Engine.Updates;
using AionDpsMeter.Core.Models;
using AionDpsMeter.Services.PacketCapture;
using AionDpsMeter.Services.Services.Entity;
using AionDpsMeter.Services.Services.Settings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;

[assembly: AvaloniaTestApplication(typeof(AetherDPS.UiTests.TestApp))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AetherDPS.UiTests;

public sealed class TestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        // dieselben Farben und Karten wie die echte App (App.axaml bindet Theme.axaml genauso ein)
        Styles.Add(new StyleInclude(new Uri("avares://AetherDPS/")) { Source = new Uri("avares://AetherDPS/Theme.axaml") });
        RequestedThemeVariant = ThemeVariant.Dark;
        AetherDPS.App.Services.RemoteImages.Offline = true;   // Tests laden nichts aus dem Netz
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>()
        .UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Rendert alle Fenster unsichtbar (ohne Bildschirm) mit Testdaten. Schlägt fehl, wenn ein Fenster
/// beim Aufbau abstürzt. Mit AETHERDPS_SHOTS=&lt;Ordner&gt; werden Bilder zum Ansehen gespeichert.
/// </summary>
public sealed class UiTests : IDisposable
{
    private const int Boss = 34083, Ruthilis = 2300708;
    private readonly string dataDir = Path.Combine(Path.GetTempPath(), "aetherdps-uitests", Guid.NewGuid().ToString("N"));
    private ServiceProvider? provider;
    private long clock = 1_000;
    private readonly FakeNcsoft ncsoft = new();

    private ServiceProvider Start(string language = "de")
    {
        Loc.Load(language);
        GameText.Apply(language);
        Directory.CreateDirectory(dataDir);
        Environment.CurrentDirectory = dataDir;
        var settings = MeterSettings.Load(dataDir);
        settings.PartyOnly = false;
        settings.CharacterName = "Testheld";
        settings.CharacterClassId = 14;
        settings.CharacterServer = "#1317";
        settings.Save();
        var replay = Path.Combine(dataDir, "leer.txt");
        CaptureFile.Write(replay, []);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAetherDPS(new MeterOptions { DataDir = dataDir, ReplayFile = replay });
        services.AddSingleton(new UpdateService(dataDir, new Version(0, 4, 0)));
        services.AddAetherDPSUi();
        services.AddSingleton(new Armory(ncsoft));   // nie ins Internet
        provider = services.BuildServiceProvider();
        App.App.Services = provider;
        // Pipeline aufbauen (abonniert den Datenstrom), wie beim echten Start
        provider.GetRequiredService<MainViewModel>();
        return provider;
    }

    private void Feed(byte[] packet) =>
        provider!.GetRequiredService<TcpStreamBuffer>().AddData("test:1->test:2", packet, clock += 100);

    private void BossFight()
    {
        provider!.GetRequiredService<TrackingMode>().Activate();
        Feed(SyntheticPackets.Heartbeat());
        Feed(SyntheticPackets.MobInfo(Boss, Ruthilis, 10_681_200));
        var party = new[] { (101, 11000001, 52_000), (102, 14000001, 50_000), (103, 15000001, 41_000), (104, 17000001, 20_000) };
        for (int i = 0; i < 40; i++)
            foreach (var (id, skill, dmg) in party)
                Feed(SyntheticPackets.Damage(Boss, id, skill, dmg + i * 13));
        Feed(SyntheticPackets.RemainHp(Boss, 5_695_920));
    }

    private static void Shot(Window window, string name)
    {
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("AETHERDPS_SHOTS") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            frame.Save(Path.Combine(dir, name + ".png"));
        }
        window.Close();
    }

    /// <summary>Hauptfenster am Ort, der zur alten Reiter-Nummer gehört (Einstellungen/Verbindung als Blatt).</summary>
    private ShellWindow Main(int tab)
    {
        var shell = provider!.GetRequiredService<ShellViewModel>();
        shell.Show(tab);
        return new ShellWindow(shell);
    }

    private MainWindow Overlay() =>
        new(provider!.GetRequiredService<MainViewModel>(), provider!.GetRequiredService<IAppSettingsService>());

    [AvaloniaFact]
    public void Overlay_ohne_Kampf_ist_die_Mini_Leiste()
    {
        Start();
        var vm = provider!.GetRequiredService<MainViewModel>();
        vm.Refresh();
        Assert.True(vm.IsCompact);
        Shot(Overlay(), "overlay_mini");
    }

    [AvaloniaFact]
    public void Overlay_im_Bosskampf_mit_Stagger()
    {
        Start();
        BossFight();
        var vm = provider!.GetRequiredService<MainViewModel>();
        vm.Refresh();
        Assert.False(vm.IsCompact);
        Assert.Equal(4, vm.Players.Count);
        Assert.Equal("Ruthilis des Schmerzes", vm.TargetName);
        Shot(Overlay(), "overlay_kampf");

        Feed(SyntheticPackets.Stagger(Boss, 317, 317, 2));
        Feed(SyntheticPackets.Stagger(Boss, 317, 142, 2));
        vm.Refresh();
        Assert.True(vm.StaggerVisible);
        Shot(Overlay(), "overlay_stagger");
    }

    [AvaloniaFact]
    public void Hauptfenster_alle_Reiter()
    {
        Start();
        BossFight();
        var now = DateTimeOffset.UtcNow;
        Feed(SyntheticPackets.FieldBossList(1110, (111001, false, now.AddMinutes(42).ToUnixTimeMilliseconds()),
            (111002, true, now.AddMinutes(-5).ToUnixTimeMilliseconds()), (111003, false, now.AddMinutes(-3).ToUnixTimeMilliseconds())));
        var fieldBosses = provider!.GetRequiredService<FieldBosses>();
        fieldBosses.SetFavorite(fieldBosses.Maps.First(m => m.Id == 1110).Bosses[0].Npc, true);
        var hub = provider!.GetRequiredService<HubViewModel>();
        string[] names = ["dps", "laeufe", "gruppe", "profil", "pets", "timer", "checkliste", "verbindung", "einstellungen"];
        for (int tab = 0; tab < names.Length; tab++)
        {
            var window = Main(tab);
            hub.Refresh();
            Settle();
            Shot(window, "hub_" + names[tab]);
        }
    }

    [AvaloniaFact]
    public void Timer_Pills_gruppieren_loesen_entfernen()
    {
        Start();
        var service = provider!.GetRequiredService<TimerService>();
        foreach (var (name, min) in new[] { ("Gildenboss", 42), ("Pause", 15), ("Buff-Essen", 30), ("Kiste", 55) })
        {
            service.AddCustom(name, min);
            service.StartCustom(name);
        }
        var vm = provider!.GetRequiredService<TimerOverlayViewModel>();
        Dispatcher.UIThread.RunJobs();
        var pills = new TimerPills(vm, service);
        pills.ShowAll();
        Assert.Equal(vm.Rows.Count, pills.Windows.Count);   // jede Pill allein

        // grob als 2×2 hinlegen und gruppieren
        var spots = new[] { (100, 100), (258, 104), (96, 152), (262, 150) };
        string[] mine = ["Gildenboss", "Pause", "Buff-Essen", "Kiste"];
        var windows = mine.Select(n => pills.Windows.Single(w => w.Group.Cells[0].Name == n)).ToList();
        for (int i = 0; i < 4; i++) windows[i].Position = new PixelPoint(spots[i].Item1, spots[i].Item2);
        Dispatcher.UIThread.RunJobs();
        pills.GroupAround(windows[0]);
        var group = pills.Windows.Single(w => w.Group.Cells.Count > 1);
        Assert.Equal(4, group.Group.Cells.Count);
        Assert.Equal(2, group.Group.Cells.Max(c => c.Col) + 1);
        Assert.Equal(2, group.Group.Cells.Max(c => c.Row) + 1);
        Assert.Equal(vm.Rows.Count - 3, service.Settings.Groups.Count);

        // einzelne Pill komplett entfernen (eigener Timer → weg)
        vm.RemoveTimer(vm.Rows.First(r => r.Item.Name == "Kiste"));
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(service.Items(), i => i.Name == "Kiste");
        group = pills.Windows.Single(w => w.Group.Cells.Count > 1);
        Assert.Equal(3, group.Pills.Count);
        Shot(group, "timer_pills");
    }

    [AvaloniaFact]
    public void Pet_Radar_bei_offener_Karte()
    {
        Start();
        var entities = provider!.GetRequiredService<EntityTracker>();
        provider!.GetRequiredService<Pets>();
        var radar = provider!.GetRequiredService<PetRadarViewModel>();
        bool shown = false;
        radar.ShowRequested += (_, _) => shown = true;
        Feed(SyntheticPackets.Heartbeat());
        entities.SetSessionPlayerName(4613, "Testheld", 0, "#1317", isUser: true);
        Feed(SyntheticPackets.PetList(1077, (1003, 3, 0)));   // kein Kartenwechsel: Meter nach dem Einloggen gestartet
        Feed(SyntheticPackets.EffectOn(5001, 4613, 81_840, -20_010));   // Position kommt mit jedem eigenen Effekt
        Feed(SyntheticPackets.FieldBossList(1010));
        Settle();
        Assert.True(shown);
        Assert.NotNull(radar.Self);
        Assert.Equal(PetRadarViewModel.ListSize, radar.Rows.Count);          // scrollbar, sichtbar sind fünf
        var petData = provider!.GetRequiredService<Pets>();
        // ohne Gattungs-Filter: das nächste Pet je Gattung, in der Farbe der Gattung
        var colored = radar.Rows.Where(r => r.HasColor).ToList();
        Assert.InRange(colored.Count, 4, 5);
        Assert.Equal(colored.Count, colored.Select(r => petData.Get(r.PetId)!.Species).Distinct().Count());
        Assert.All(colored, r => Assert.Same(PetColors.ForSpecies(petData.Get(r.PetId)!.Species), r.Color));
        var shownPets = colored.Select(r => r.PetId).ToHashSet();
        Assert.All(radar.Spawns!, s => Assert.Contains(provider!.GetRequiredService<Pets>().PetOfNpc(s.Npc)!.Value, shownPets));
        Assert.DoesNotContain(radar.Spawns!, s => provider!.GetRequiredService<Pets>().PetOfNpc(s.Npc) == 1003);   // fertig → nicht im Radar
        Assert.All(radar.Rows, r => Assert.NotNull(r.Icon));   // Porträt zu jedem Pet
        Shot(new PetRadarWindow(radar, provider!.GetRequiredService<MeterSettings>()), "pet_radar");
        Assert.Contains(radar.Rows, r => r.HasMonster);   // Monster am nächsten Fundort steht dabei

        // eingeklappt: nur eine kleine Leiste, Zustand wird gemerkt
        var mini = new PetRadarWindow(radar, provider!.GetRequiredService<MeterSettings>());
        mini.SetCollapsed(true);
        mini.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(mini.Bounds.Width < 200 && mini.Bounds.Height < 60, mini.Bounds.ToString());
        Assert.True(provider!.GetRequiredService<MeterSettings>().PetRadarCollapsed);
        Shot(mini, "pet_radar_mini");
        new PetRadarWindow(radar, provider!.GetRequiredService<MeterSettings>()).SetCollapsed(false);

        // Gattung gewählt: nur diese, die fünf nächsten in unterschiedlichen Farben
        provider!.GetRequiredService<MeterSettings>().PetSpecies = "Feral";
        radar.Refresh();
        Assert.All(radar.Rows, r => Assert.Equal("Feral", petData.Get(r.PetId)!.Species));
        Assert.Equal(5, radar.Rows.Where(r => r.HasColor).Select(r => r.Color).Distinct().Count());
        provider!.GetRequiredService<MeterSettings>().PetSpecies = null;
        radar.Refresh();

        // Pet anklicken: nur seine Fundorte, alle im Blick
        var pick = radar.Rows[2];
        radar.SelectCommand.Execute(pick);
        Assert.Equal(pick.PetId, radar.SelectedPet);
        Assert.All(radar.Spawns!, s => Assert.Equal(pick.PetId, provider!.GetRequiredService<Pets>().PetOfNpc(s.Npc)));
        Shot(new PetRadarWindow(radar, provider!.GetRequiredService<MeterSettings>()), "pet_radar_auswahl");
        radar.ShowRadarCommand.Execute(null);
        Assert.Null(radar.SelectedPet);

        // Modus „immer“: auch ohne offene Karte
        radar.Close();
        radar.Mode = PetRadarViewModel.ModeAlways;
        Assert.True(radar.IsOpen);
        radar.Mode = PetRadarViewModel.ModeOff;
        Assert.False(radar.IsOpen);
    }

    /// <summary>Radar als Minimap: folgt dir, behält den Zoom; ein angeklicktes Pet zoomt nur so weit raus wie nötig.</summary>
    [AvaloniaFact]
    public void Radar_Minimap_folgt_und_behaelt_den_Zoom()
    {
        Start();
        var map = provider!.GetRequiredService<Pets>().Maps.First(m => m.Key == "verteron");
        var view = new PetMapView { Width = 274, Height = 230, Minimap = true, ViewMeters = 300, Map = map, Self = new Point(0, 0) };
        var window = new Window { Width = 274, Height = 230, Content = view };
        PetSpawn Spawn(double meters) => new(1, meters * 100, 0);
        view.Spawns = [Spawn(80)];
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Point Px(double x, double y) => new(map.ToPixel(x, y).X, map.ToPixel(x, y).Y);
        double zoom = view.View.Zoom;
        Assert.Equal(Px(0, 0), view.View.Center);

        // laufen/fliegen: Mitte wandert mit, Zoom bleibt
        view.Self = new Point(40_000, 25_000);
        Assert.Equal(Px(40_000, 25_000), view.View.Center);
        Assert.Equal(zoom, view.View.Zoom, 6);

        // Mausrad: näher ran, bleibt auf dir, wird gemerkt
        bool saved = false;
        view.ViewChanged += (_, _) => saved = true;
        window.MouseWheel(new Point(30, 30), new Vector(0, 1));
        Assert.True(saved);
        Assert.True(view.View.Zoom > zoom);
        Assert.True(view.ViewMeters < 300);
        Assert.Equal(Px(40_000, 25_000), view.View.Center);
        double mine = view.View.Zoom;

        // Pet mit Fundort in der Nähe angeklickt → Zoom bleibt
        view.Spawns = [new PetSpawn(2, 40_000 + 3_000, 25_000)];
        Assert.Equal(mine, view.View.Zoom, 6);
        // nur weit weg → so weit raus, dass der nächste zu sehen ist, nicht auf die ganze Karte
        view.Spawns = [new PetSpawn(3, 40_000 + 150_000, 25_000), new PetSpawn(3, -200_000, -200_000)];
        Assert.True(view.View.Zoom < mine);
        double half = Math.Min(view.Bounds.Width, view.Bounds.Height) / 2 / view.View.Zoom;
        Assert.InRange(map.Scale * 150_000, half * 0.6, half);
        Assert.True(view.View.Zoom > Math.Min(view.Bounds.Width, view.Bounds.Height) / map.Size * 2);
        // zurück zum Radar (Fundorte in der Nähe) → wieder der eigene Zoom
        view.Spawns = [new PetSpawn(1, 40_000 + 8_000, 25_000)];
        Assert.Equal(mine, view.View.Zoom, 6);
        window.Close();
    }

    [AvaloniaFact]
    public void Stagger_Warnung()
    {
        Start();
        BossFight();
        var vm = provider!.GetRequiredService<StaggerWarningViewModel>();
        // Dauer-Leiste (Schild-Gegner, nur Zustand 2): keine Warnung
        Feed(SyntheticPackets.Stagger(Boss, 317, 200, 2));
        vm.Refresh();
        Assert.False(vm.IsActive);
        Feed(SyntheticPackets.StaggerBroken(Boss));
        // Phase mit Zeitlimit (angekündigt): Warnung mit Restzeit
        Feed(SyntheticPackets.Stagger(Boss, 317, 317, 3));
        Feed(SyntheticPackets.Stagger(Boss, 317, 317, 2));
        Feed(SyntheticPackets.Stagger(Boss, 317, 120, 2));
        vm.Refresh();
        Assert.True(vm.IsActive);
        Assert.NotEmpty(vm.TimeLeft);
        Shot(new StaggerWarningWindow(vm), "stagger_warnung");
    }

    [AvaloniaFact]
    public void Hinweiskarten_und_Meldefenster()
    {
        Start();
        var hub = provider!.GetRequiredService<HubViewModel>();
        var community = provider!.GetRequiredService<CommunityController>();
        community.Attach(hub, (_, _) => { });
        community.ShowConsent();
        hub.ShowNotice(new HubNotice { Id = "patch", Title = Loc.T("patch.title"), Text = Loc.T("patch.text"), IsWarning = true });
        Assert.Equal(2, hub.Notices.Count);
        hub.DiscordUrl = "https://discord.gg/beispiel";
        Shot(Main(HubViewModel.TabDps), "hub_hinweise");

        // Einmaliger Vorschlag fürs Discord-Profil: „Ja“ schaltet ein und fragt nie wieder
        hub.RemoveNotice("consent");
        hub.RemoveNotice("patch");
        community.ShowPresenceOffer();
        var offer = Assert.Single(hub.Notices);
        Shot(Main(HubViewModel.TabDps), "hub_discord_vorschlag");
        var settings = provider!.GetRequiredService<MeterSettings>();
        offer.Primary!.Execute(null);
        Assert.True(settings.DiscordPresence);
        Assert.True(settings.DiscordPresenceOffered);
        Assert.Empty(hub.Notices);

        Assert.NotNull(CommunityController.ChangelogSection("0.6.0"));
        Shot(new ReportWindow(provider!.GetRequiredService<ReportViewModel>()), "melden");
    }

    /// <summary>Jede Sprache einmal rendern – lange Texte dürfen nichts sprengen (Bilder mit AETHERDPS_SHOTS ansehen).</summary>
    [AvaloniaFact]
    public void Alle_Sprachen_rendern()
    {
        try
        {
            foreach (var lang in Loc.Available.Where(l => l != "de" && File.Exists(Path.Combine(AppContext.BaseDirectory, "Lang", l + ".json"))))
            {
                Start(lang);
                BossFight();
                var vm = provider!.GetRequiredService<MainViewModel>();
                vm.Refresh();
                Shot(Overlay(), $"{lang}_overlay");
                var hub = provider!.GetRequiredService<HubViewModel>();
                foreach (var (tab, name) in new[] { (HubViewModel.TabDps, "dps"), (HubViewModel.TabSettings, "einstellungen") })
                {
                    var window = Main(tab);
                    hub.Refresh();
                    Shot(window, $"{lang}_hub_{name}");
                }
                provider.Dispose();
                provider = null;
            }
        }
        finally
        {
            Loc.Load("de");
            GameText.Apply("de");
        }
    }

    /// <summary>Wartet, bis die (gefälschten) NCSOFT-Antworten verarbeitet sind.</summary>
    private static void Settle()
    {
        for (int i = 0; i < 40; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(30);
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Profil_mit_Itemdetails()
    {
        Start();
        var hub = provider!.GetRequiredService<HubViewModel>();
        var profile = hub.Profile;
        hub.SelectedTab = HubViewModel.TabProfile;
        hub.Refresh();
        Settle();
        Assert.True(profile.HasProfile, profile.Status);
        Assert.Equal("Testheld", profile.Name);
        Assert.Equal(3, profile.Armor.Count);
        Assert.Equal(2, profile.Jewelry.Count);
        Assert.Equal(2, profile.GodStats.Count);
        Assert.Equal(3, profile.SkillGroups.Count);
        Assert.Equal("+8.0", profile.AverageEnchant.Replace(',', '.'));

        profile.SelectItemCommand.Execute(profile.Armor[0]);
        Settle();
        Assert.True(profile.HasDetail);
        Assert.Contains(profile.DetailStats, s => s.Value == "223 (+50)");
        Assert.Contains(profile.DetailStats, s => s.Name == Loc.T("profile.empty_slots", 2));
        Shot(Main(HubViewModel.TabProfile), "hub_profil_item");
    }

    [AvaloniaFact]
    public void Discord_Profil_Einstellung()
    {
        Start();
        var meter = provider!.GetRequiredService<MeterSettings>();
        var hub = provider!.GetRequiredService<HubViewModel>();
        var settings = hub.Settings;
        Assert.False(meter.DiscordPresence);   // opt-in
        Assert.False(settings.DiscordPresence);
        Assert.True(settings.DiscordPresenceNames);
        Assert.Equal("", settings.PresenceStatus);

        settings.DiscordPresence = true;
        settings.DiscordPresenceNames = false;
        Assert.True(MeterSettings.Load(dataDir).DiscordPresence);
        Assert.False(MeterSettings.Load(dataDir).DiscordPresenceNames);
        Assert.Equal(Loc.T("settings.discord_presence_waiting"), settings.PresenceStatus);   // hier läuft kein Discord-Dienst

        // Die Karte Datenschutz steht ganz unten – ein hohes Fenster zeigt alles
        Shot(new Window { Width = 720, Height = 3200, Content = new SettingsView { DataContext = settings } }, "einstellungen_discord");
        settings.DiscordPresence = false;
        Assert.Equal("", settings.PresenceStatus);
    }

    [AvaloniaFact]
    public void Pet_Finder_mit_Karte()
    {
        Start();
        var entities = provider!.GetRequiredService<EntityTracker>();
        provider!.GetRequiredService<Pets>();   // wie in App.StartMeter: vor dem ersten Paket
        Feed(SyntheticPackets.Heartbeat());
        entities.SetSessionPlayerName(4613, "Testheld", 0, "#1317", isUser: true);
        Feed(SyntheticPackets.PetList(1077, (1077, 1, 12), (1003, 3, 0), (1007, 2, 40)));
        Feed(SyntheticPackets.MapLoad(1010));
        Feed(SyntheticPackets.Position(4613, -14_591, 20_691));
        var hub = provider!.GetRequiredService<HubViewModel>();
        hub.SelectedTab = HubViewModel.TabPets;
        hub.Refresh();
        Settle();
        var pets = hub.Pets;
        pets.SelectedFilter = pets.FilterOptions[0];   // alle
        Assert.Equal("verteron", pets.Map!.Key);
        Assert.NotEmpty(pets.Rows);
        Assert.NotNull(pets.Self);
        Assert.Contains(pets.Rows, r => r.Pet.Id == 1003 && r.Done);
        pets.Selected = pets.Rows.First(r => r.Pet.Id == 1007);
        Assert.NotEmpty(pets.Spawns!);
        Assert.NotEmpty(pets.Monsters);
        Shot(Main(HubViewModel.TabPets), "pets_karte");
    }

    [AvaloniaFact]
    public void Gruppenbeitritt_zeigt_neue_Mitglieder()
    {
        Start();
        var vm = provider!.GetRequiredService<PartyJoinViewModel>();
        vm.Start();
        int shown = 0;
        vm.CardsAdded += (_, _) => shown++;
        var entities = provider!.GetRequiredService<EntityTracker>();
        Player Member(string name, int power) => new() { Name = name, ServerName = "#1317", CharacterLevel = 45, CombatPower = power };

        entities.RaisePartyUpdated([Member("Testheld", 70_000), Member("Spieler A", 72_435)]);
        Settle();
        Assert.Single(vm.Cards);   // nur der andere, nie man selbst
        Assert.Equal("Spieler A", vm.Cards[0].Name);
        Assert.False(vm.Cards[0].IsNew);   // war schon da, als wir die Gruppe zum ersten Mal sahen
        Assert.Equal("1.303", vm.Cards[0].ItemLevel.Replace(",", "."));
        Assert.Equal(1, shown);

        entities.RaisePartyUpdated([Member("Testheld", 70_000), Member("Spieler A", 72_435), Member("Spieler B", 61_000)]);
        Settle();
        Assert.Equal(["Spieler A", "Spieler B"], vm.Cards.Select(c => c.Name));   // Reihenfolge wie in der Gruppe
        Assert.True(vm.Cards[1].IsNew);
        Assert.Equal(Loc.T("party.popup_title", 2), vm.Title);
        Assert.NotEmpty(vm.Cards[1].Gear);
        vm.ToggleCommand.Execute(vm.Cards[1]);   // Klick klappt Ausrüstung auf
        Assert.True(vm.Cards[1].IsExpanded);
        var window = new PartyJoinWindow();
        window.Attach(vm);
        Shot(window, "gruppenbeitritt");

        // Wer geht, verschwindet; ohne Einblenden bleibt die Liste trotzdem aktuell
        provider!.GetRequiredService<MeterSettings>().PartyJoinPopup = false;
        vm.Close();
        entities.RaisePartyUpdated([Member("Testheld", 70_000), Member("Spieler B", 61_000), Member("Spieler C", 50_000)]);
        Settle();
        Assert.Equal(["Spieler B", "Spieler C"], vm.Cards.Select(c => c.Name));
        Assert.Equal(2, shown);   // nicht eingeblendet

        // Gruppe verlassen: leer
        entities.RaisePartyUpdated([Member("Testheld", 70_000)]);
        Settle();
        Assert.Empty(vm.Cards);
    }

    [AvaloniaFact]
    public void Einblendung()
    {
        Start();
        var toast = new ToastWindow();
        toast.ShowMessage(Loc.T("hint.stagger_fail"),
            Loc.T("hint.stagger_missing", "Transzendierter Bakarma", 27, 317) + "\nSpieler A 114 · Spieler B 68 · Du 59 · Spieler C 18");
        Shot(toast, "einblendung");
    }

    [Fact]
    public void Aufraeumen_loescht_nie_den_eigenen_Entpack_Ordner()
    {
        // Nach dem Update aus 0.5.0 heißt die exe weiter Aion2Meter.exe → entpackt nach .net\Aion2Meter\<hash>
        var net = Path.Combine(dataDir, ".net");
        var current = Directory.CreateDirectory(Path.Combine(net, "Aion2Meter", "neu")).FullName;
        File.WriteAllText(Path.Combine(current, "skills.json"), "{}");
        var oldLegacy = Directory.CreateDirectory(Path.Combine(net, "Aion2Meter", "alt")).FullName;
        var oldNew = Directory.CreateDirectory(Path.Combine(net, "AetherDPS", "alt")).FullName;

        LegacyMigration.CleanupExtractions(current + Path.DirectorySeparatorChar);

        Assert.True(File.Exists(Path.Combine(current, "skills.json")));
        Assert.False(Directory.Exists(oldLegacy));
        Assert.False(Directory.Exists(oldNew));
    }

    [Fact]
    public void Alle_Texte_der_Oberflaeche_existieren()
    {
        Loc.Load();
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "AetherDPS.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        var missing = new List<string>();
        var files = new[] { "AetherDPS.App", "AetherDPS.Engine" }
            .SelectMany(dir => Directory.GetFiles(Path.Combine(root, dir), "*.*", SearchOption.AllDirectories))
            .Where(f => (f.EndsWith(".axaml") || f.EndsWith(".cs")) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var keys = Regex.Matches(text, @"(?:l:T |Loc\.T\("")([a-z0-9_]+\.[a-z0-9_.]*[a-z0-9_])\b(?!\.)").Select(m => m.Groups[1].Value)
                // auch Schlüssel in Bedingungen: Loc.T(x ? "a.b" : "c.d")
                .Concat(Regex.Matches(text, @"Loc\.T\([^""()]*\? ""([a-z0-9_.]+)"" : ""([a-z0-9_.]+)""")
                    .SelectMany(m => new[] { m.Groups[1].Value, m.Groups[2].Value }));
            foreach (var key in keys)
                if (Loc.T(key) == key) missing.Add($"{Path.GetFileName(file)}: {key}");
        }
        foreach (var category in new[] { "Riss", "Weltboss", "Event", "Sonstiges" })
            if (Loc.T("timer.cat." + category) == "timer.cat." + category) missing.Add("timer.cat." + category);
        Assert.Empty(missing);
    }

    /// <summary>Vorschau: Pill „offen“ (grün, Restzeit bis zum Schließen), Schalter im Reiter Timer, Einblendung beim Start.</summary>
    [AvaloniaFact]
    public void Timer_offen_und_Einblendung_beim_Start()
    {
        Start();
        var service = provider!.GetRequiredService<TimerService>();
        service.OpenPhases = true;
        var timersVm = new TimersViewModel(service, provider!.GetRequiredService<FieldBosses>(), provider!.GetRequiredService<MeterSettings>());
        var now = DateTime.Now;
        var rows = new[]
        {
            new TimerItem(TimerKind.Schedule, "Raumzeit-Riss", "Riss", now.AddMinutes(-3), TimeSpan.Zero, null, true, false,
                Open: true, OpenUntil: now.AddMinutes(7).AddSeconds(12)),
            new TimerItem(TimerKind.Schedule, "Artefakt-Belagerung", "Event", now.AddMinutes(8), TimeSpan.FromMinutes(8), null, true, false),
            new TimerItem(TimerKind.Custom, "Gildenboss", "Custom", now.AddMinutes(42), TimeSpan.FromMinutes(42), null, true, false),
        }.Select(i => new TimerRow(timersVm, i)).ToList();
        foreach (var r in rows) r.Update(now);
        Assert.True(rows[0].IsOpen);
        Assert.StartsWith("7:1", rows[0].Remaining);
        Assert.Equal("offen", rows[0].Status);
        Assert.StartsWith("offen bis ", rows[0].When);
        Assert.True(rows[1].IsSoon && !rows[1].IsOpen);
        Assert.Equal(("beginnt in", $"beginnt um {now.AddMinutes(8):HH:mm}"), (rows[1].Phase, rows[1].When));
        Assert.Equal("fertig in", rows[2].Phase);
        Assert.Equal("42 Min.", rows[2].Remaining);
        Assert.Equal("1 Std. 30 Min.", TimerFormat.Left(TimeSpan.FromMinutes(90.5)));

        var strip = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = TimerPill.Gap, Margin = new Thickness(10) };
        foreach (var r in rows) strip.Children.Add(new TimerPill { DataContext = r });
        Shot(new Window { Width = 500, Height = 84, Content = strip }, "timer_pills_offen");

        Assert.True(timersVm.OpenPhasesAvailable);
        Assert.True(timersVm.Schedules.Single(s => s.Entry.Id == "rift").CanShowOpen);
        Shot(new Window { Width = 1100, Height = 820, Content = new TimersView { DataContext = timersVm } }, "timer_reiter_vorschau");

        var banner = new StartBannerWindow();
        banner.ShowStart("Raumzeit-Riss", Loc.T("timer.started_open", 10));
        banner.ShowStart("Kaisinel-Wächter", Loc.T("timer.boss_up"));
        Frame(banner, "timer_einblendung");
        banner.Close();
    }

    /// <summary>
    /// Platzierungsmodus: alle Overlays zugleich mit Beispieldaten in echter Größe, Ziehen rastet ein, Festlegen speichert
    /// die Stellen und stellt die Sichtbarkeit wieder her. Bilder: jedes Overlay mit Rahmen und eine Gesamtansicht.
    /// </summary>
    [AvaloniaFact]
    public void Platzierungsmodus_zeigt_alle_Overlays_und_speichert()
    {
        Start();
        var service = provider!.GetRequiredService<TimerService>();
        foreach (var (name, min) in new[] { ("Gildenboss", 42), ("Pause", 15) })
        {
            service.AddCustom(name, min);
            service.StartCustom(name);
        }
        Dispatcher.UIThread.RunJobs();
        var settings = provider!.GetRequiredService<MeterSettings>();
        var upstream = provider!.GetRequiredService<IAppSettingsService>();
        var meter = provider!.GetRequiredService<MainViewModel>();
        meter.Refresh();
        var pills = new TimerPills(provider!.GetRequiredService<TimerOverlayViewModel>(), service);
        pills.Sync();   // Gruppen anlegen, Overlay selbst aus
        var overlay = Overlay();
        var radar = new PetRadarWindow(provider!.GetRequiredService<PetRadarViewModel>(), settings);
        var staggerVm = provider!.GetRequiredService<StaggerWarningViewModel>();
        var stagger = new StaggerWarningWindow(staggerVm, settings);
        var placement = new OverlayPlacement(() => [overlay, pills, radar, stagger]);
        pills.WindowsChanged += placement.Refresh;
        Assert.False(overlay.IsVisible || radar.IsVisible || stagger.IsVisible);

        placement.Begin();
        Dispatcher.UIThread.RunJobs();
        Assert.True(placement.IsActive);
        Assert.True(overlay.IsVisible && radar.IsVisible && stagger.IsVisible);
        int pillWindows = pills.Windows.Count(w => w.IsVisible);
        Assert.True(pillWindows >= 2, pillWindows.ToString());   // die beiden eigenen Timer (dazu feste Termine)
        Assert.Equal(3 + pillWindows, placement.Windows.Count);   // Kampfanzeige, Pills, Radar, Stagger
        // Beispieldaten in echter Größe
        Assert.False(meter.IsCompact);
        Assert.Equal(4, meter.Players.Count);
        Assert.Single(meter.Players, p => p.IsUser);
        Assert.True(staggerVm.IsActive);
        var radarVm = provider!.GetRequiredService<PetRadarViewModel>();
        Assert.NotNull(radarVm.Map);
        Assert.NotNull(radarVm.Self);
        Assert.NotEmpty(radarVm.Rows);
        meter.Refresh();   // der 200-ms-Takt überschreibt die Beispieldaten nicht
        Assert.Equal(4, meter.Players.Count);
        staggerVm.Refresh();
        Assert.True(staggerVm.IsActive);

        // Kampfanzeige links oben, Stagger knapp rechts daneben → rastet bündig ein
        overlay.Position = new PixelPoint(200, 200);
        Dispatcher.UIThread.RunJobs();
        var size = PixelSize.FromSize(overlay.ClientSize, overlay.RenderScaling);
        placement.MoveTo(stagger, new PixelPoint(200 + size.Width + 11, 205));
        Assert.Equal(new PixelPoint(200 + size.Width + (int)TimerPill.Gap, 200), stagger.Position);
        // eine Pill knapp unter die Kampfanzeige: linke Kanten in einer Linie
        var pill = pills.Windows.First(w => w.IsVisible);
        placement.MoveTo(pill, new PixelPoint(195, 200 + size.Height + 9));
        Assert.Equal(new PixelPoint(200, 200 + size.Height + (int)TimerPill.Gap), pill.Position);
        radar.Position = new PixelPoint(900, 150);

        // Ziehen mit der Maus verschiebt nur – die Knöpfe darunter bekommen nichts
        var before = radar.Position;
        radar.MouseDown(new Point(60, 60), Avalonia.Input.MouseButton.Left);
        radar.MouseMove(new Point(100, 90));
        radar.MouseUp(new Point(100, 90), Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var moved = radar.Position - before;   // um den Weg der Maus, höchstens ums Einrasten daneben
        Assert.InRange(moved.X, 40 - 12, 40 + 12);
        Assert.InRange(moved.Y, 30 - 12, 30 + 12);

        var frames = new List<(PixelPoint At, Bitmap Frame)>();
        foreach (var (window, name) in new (Window, string)[] { (overlay, "kampfanzeige"), (pill, "timer"), (radar, "radar"), (stagger, "stagger"), (placement.Bar!, "leiste") })
            frames.Add((window.Position, Frame(window, "platzieren_" + name)));
        foreach (var other in pills.Windows.Where(w => w.IsVisible && w != pill))
            frames.Add((other.Position, Frame(other, "platzieren_timer2")));
        Overview(frames, "platzieren_gesamt");

        placement.End();
        Dispatcher.UIThread.RunJobs();
        Assert.False(placement.IsActive);
        // Stellen gespeichert
        Assert.Equal(stagger.Position.X, settings.StaggerLeft);
        Assert.Equal(stagger.Position.Y, settings.StaggerTop);
        Assert.Equal(overlay.Position.X, upstream.WindowLeft);
        Assert.Equal(overlay.Position.Y, upstream.WindowTop);
        Assert.Equal(radar.Position.X, settings.PetRadarLeft);
        Assert.Equal(radar.Position.Y, settings.PetRadarTop);
        var group = service.Settings.Groups.Single(g => g.Cells.Any(c => c.Name == pill.Group.Cells[0].Name));
        Assert.Equal(pill.Position.X, group.X);
        Assert.Equal(pill.Position.Y, group.Y);
        // vorher unsichtbar → wieder unsichtbar, echte Daten zurück
        Assert.False(overlay.IsVisible || radar.IsVisible || stagger.IsVisible);
        Assert.DoesNotContain(pills.Windows, w => w.IsVisible);
        Assert.True(meter.IsCompact);
        Assert.False(staggerVm.IsActive);
        Assert.Null(radarVm.Self);   // ohne Spieldaten wieder ohne Position
        Assert.Empty(placement.Windows);

        // gespeicherte Stelle gilt beim nächsten Öffnen der Stagger-Warnung
        var again = new StaggerWarningWindow(staggerVm, settings);
        again.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(stagger.Position, again.Position);
        again.Close();

        // Ohne Platzierungsmodus: Ziehen mit der Maus verschiebt und speichert, außer bei „Overlays an fester Position“
        OverlayDrag.IsFixed = () => settings.OverlaysFixed;
        overlay.Show();
        overlay.Position = new PixelPoint(300, 300);
        Dispatcher.UIThread.RunJobs();
        var grab = new Point(overlay.ClientSize.Width / 2, overlay.ClientSize.Height / 2);
        overlay.MouseDown(grab, Avalonia.Input.MouseButton.Left);
        overlay.MouseMove(grab + new Point(60, 40), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        overlay.MouseUp(grab + new Point(60, 40), Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(overlay.Position.X - 300, 60 - 12, 60 + 12);
        Assert.InRange(overlay.Position.Y - 300, 40 - 12, 40 + 12);
        Assert.Equal(overlay.Position.X, upstream.WindowLeft);
        settings.OverlaysFixed = true;
        var fixedAt = overlay.Position;
        overlay.MouseDown(grab, Avalonia.Input.MouseButton.Left);
        overlay.MouseMove(grab + new Point(80, 0), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        overlay.MouseUp(grab + new Point(80, 0), Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(fixedAt, overlay.Position);
        settings.OverlaysFixed = false;
        OverlayDrag.IsFixed = () => false;
        foreach (var w in new Window[] { overlay, radar, stagger }) w.Close();
    }

    /// <summary>Bild eines offenen Fensters (bleibt offen), mit AETHERDPS_SHOTS gespeichert.</summary>
    private static Bitmap Frame(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("AETHERDPS_SHOTS") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            frame.Save(Path.Combine(dir, name + ".png"));
        }
        return frame;
    }

    /// <summary>Alle Overlays an ihren Stellen auf einer dunklen Fläche – so sieht der Platzierungsmodus über dem Spiel aus.</summary>
    private static void Overview(List<(PixelPoint At, Bitmap Frame)> frames, string name)
    {
        int left = frames.Min(f => f.At.X) - 40, top = frames.Min(f => f.At.Y) - 40;
        var canvas = new Canvas { Background = TokenBrush.Get("Surface.Frame") };
        foreach (var (at, frame) in frames)
        {
            var image = new Image { Source = frame, Width = frame.Size.Width, Height = frame.Size.Height };
            Canvas.SetLeft(image, at.X - left);
            Canvas.SetTop(image, at.Y - top);
            canvas.Children.Add(image);
        }
        double width = frames.Max(f => f.At.X - left + f.Frame.Size.Width) + 40;
        double height = frames.Max(f => f.At.Y - top + f.Frame.Size.Height) + 40;
        Shot(new Window { Width = width, Height = height, Content = canvas }, name);
    }

    public void Dispose()
    {
        provider?.Dispose();
        try { Directory.Delete(dataDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
