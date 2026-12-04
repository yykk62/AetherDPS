using AetherDPS.App.ViewModels;
using AetherDPS.App.Views;
using AetherDPS.Engine;
using AetherDPS.Engine.Updates;
using AionDpsMeter.Services.Services.Session;
using AionDpsMeter.Services.Services.Session.Persistence;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using AetherDPS.App.Services;
using Microsoft.Extensions.DependencyInjection;

namespace AetherDPS.App;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? desktop;
    private MainWindow? window;
    private MainViewModel? viewModel;
    private SetupWindow? setupWindow;
    private bool meterStarted;

    public static IServiceProvider Services { get; set; } = null!;

    /// <summary>Gestartet von der alten Version nach einem Update.</summary>
    public static bool JustUpdated { get; set; }

    /// <summary>Sperre „nur ein Meter“ – ein zweiter Start holt das Hauptfenster nach vorn.</summary>
    public static SingleInstance? Instance { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
        {
            desktop = lifetime;
            // Fehler in der Oberfläche loggen statt abzustürzen
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Serilog.Log.Error(e.Exception, "Fehler in der Oberfläche");
                e.Handled = true;
            };
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.ShutdownRequested += (_, _) =>
            {
                if (hub is not null) hub.AllowClose = true;
                Persist();
                presence?.Dispose();   // Anzeige in Discord sofort entfernen
                Services.GetService<AetherDPS.Engine.Capture.ResearchRecorder>()?.Stop();   // Testaufnahme sauber abschließen
            };
            // Beenden über das Tray-Symbol ruft Shutdown() auf, ohne ShutdownRequested: dort ebenfalls abschließen
            desktop.Exit += (_, _) => Services.GetService<AetherDPS.Engine.Capture.ResearchRecorder>()?.Stop();

            Instance?.ListenForShow(() => Dispatcher.UIThread.Post(() =>
            {
                if (hub is not null) ShowHub(HubTabDps);
                else setupWindow?.Activate();
            }));
            AppUpdate.RestartRequested += (_, _) => Dispatcher.UIThread.Post(RestartForUpdate);

            // Ohne Npcap geht nichts – dann zuerst die Einrichtung zeigen.
            bool replay = Services.GetRequiredService<MeterOptions>().ReplayFile is not null;
            if (!replay && !Npcap.IsInstalled())
                ShowSetup();
            else
                StartMeter();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void StartMeter()
    {
        if (desktop is null) return;
        if (!meterStarted)
        {
            meterStarted = true;
            _ = Services.GetRequiredService<ICombatHistoryStore>();
            // Vorschau: offene Termine weiter zeigen und Einblendung beim Start (vor dem Reiter Timer setzen)
            Services.GetRequiredService<TimerService>().OpenPhases = true;
            viewModel = Services.GetRequiredService<MainViewModel>();
            viewModel.SetupRequested += (_, _) => ShowSetup();
            viewModel.SettingsRequested += (_, _) => ShowHub(HubTabSettings);
            window = Services.GetRequiredService<MainWindow>();
            hub = Services.GetRequiredService<ShellWindow>();

            // Charakter aus der letzten Sitzung (gilt, solange das Spiel nicht neu gestartet wurde)
            var restored = Services.GetRequiredService<SelfIdentity>().Restore(GameLauncher.StartedAt());
            Serilog.Log.Information("Charakter wiederhergestellt: {Restored}", restored);
            var startSettings = Services.GetRequiredService<MeterSettings>();
            AetherDPS.App.Views.OverlayDrag.IsFixed = () => startSettings.OverlaysFixed;
            // Vorschau: vorbereitete Test-Einstellungen einmal übernehmen (vorschau-einstellungen.json)
            if (Services.GetRequiredService<AetherDPS.Engine.Updates.UpdateService>().PreviewFeed is not null)   // nur Entwickler-Builds
                Serilog.Log.Information("Vorschau-Einstellungen: {Applied}",
                    startSettings.ApplyOverrides(Services.GetRequiredService<MeterOptions>().DataDir));
            if (startSettings.LaunchGameWithMeter && !GameLauncher.IsRunning
                && Services.GetRequiredService<MeterOptions>().ReplayFile is null)
                GameLauncher.Launch();

            mode = Services.GetRequiredService<TrackingMode>();
            mode.Changed += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                Serilog.Log.Information("Modus: {Modus}", mode.AutoMode ? "automatisch" : mode.IsActive ? "aktiv" : "Bereitschaft");
                overlayHiddenByUser = false;
                overlayShownByUser = false;
                UpdateOverlay();
            });
            hotkey = new GameHotkey(Services.GetRequiredService<MeterSettings>());
            hotkey.Pressed += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                // Auto-Modus: Hotkey blendet nur ein/aus, erfasst wird sowieso – auch in der Stadt bei „Overlays nach Lage“
                if (mode.AutoMode)
                {
                    bool visible = window.IsVisible;
                    overlayHiddenByUser = visible;
                    overlayShownByUser = !visible;
                    UpdateOverlay();
                }
                else mode.Toggle();
            });
            window.CloseRequested += (_, _) =>
            {
                if (mode.AutoMode || (Situation() is not null && !mode.IsActive))
                {
                    overlayHiddenByUser = true;
                    overlayShownByUser = false;
                    UpdateOverlay();
                }
                else if (mode.IsActive) mode.Standby();   // blendet über mode.Changed aus
                else window.Hide();
            };
            new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => mode.Tick(DateTime.Now)).Start();
            hotkey.ScreenshotPressed += (_, foreground) => TakeScreenshot(foreground);
            // F8 in der Testaufnahme: hakt die Paket-ABC-Aufgabe ab, sonst eine freie Marke
            hotkey.MarkPressed += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (Services.GetRequiredService<AetherDPS.Engine.Capture.PacketAbc>().Active) { CompleteAbc(true); return; }
                var recorder = Services.GetRequiredService<AetherDPS.Engine.Capture.ResearchRecorder>();
                if (recorder.AddMark() is var n and > 0) ShowToast(Loc.T("testcapture.mark_title", n), Loc.T("testcapture.mark_text"));
            });

            // Platzierungsmodus: alle Overlays zugleich mit Beispieldaten, Esc/Enter legt fest
            placement = new OverlayPlacement(PlaceableOverlays);
            placement.Ended += (_, _) => ApplyOverlayRules();
            hotkey.PlacementPressed += (_, _) => Dispatcher.UIThread.Post(() => placement.Toggle());
            hotkey.PlacementDonePressed += (_, _) => Dispatcher.UIThread.Post(() => placement.End());
            window.PlacementRequested += (_, _) => placement.Begin();
            Services.GetRequiredService<SettingsViewModel>().PlacementRequested += (_, _) => placement.Begin();

            // Erinnerungen (Timer, Checkliste)
            var timerService = Services.GetRequiredService<TimerService>();
            Services.GetRequiredService<Pets>();   // Pet-Liste kommt beim Login – vorher schon mithören
            if (Services.GetRequiredService<MeterOptions>().ReplayFile is null)
                petRadar = CreatePetRadar();
            var checklist = Services.GetRequiredService<ChecklistService>();
            timerService.Reminder += (title, text) => Dispatcher.UIThread.Post(() => ShowToast(title, text));
            timerService.Started += (title, text) => Dispatcher.UIThread.Post(() => (startBanner ??= new StartBannerWindow()).ShowStart(title, text));
            checklist.Reminder += (title, text) => Dispatcher.UIThread.Post(() => ShowToast(title, text));
            var meterSettings = Services.GetRequiredService<MeterSettings>();
            new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
            {
                timerService.Tick();
                checklist.Tick();
                // Restzeiten der Pills jede Sekunde weiterzählen, in jedem Modus („Immer anzeigen“ stand sonst still, 19.10.)
                if (timersVm?.OverlayMode is "soon" or "always")
                {
                    Services.GetRequiredService<TimerOverlayViewModel>().Tick();
                    if (timersVm.OverlayMode == "soon") UpdateTimerOverlay();
                }
                CheckSituation();
                Services.GetRequiredService<BuffWatcher>().Tick(DateTime.Now);
            }).Start();
            new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) =>
            {
                Services.GetRequiredService<StaggerTracker>().Tick();
                CheckGameFocus(meterSettings);
                UpdateStaggerWarning(meterSettings);
            }).Start();

            // Timer-Overlay – eigenes Fenster, unabhängig von STRG+W
            timersVm = Services.GetRequiredService<TimersViewModel>();
            var timerOverlayVm = Services.GetRequiredService<TimerOverlayViewModel>();
            timerOverlay = new TimerPills(timerOverlayVm, timerService);
            timerOverlay.PlacementRequested += (_, _) => placement.Begin();
            timerOverlay.WindowsChanged += placement.Refresh;
            timerOverlayVm.EditRequested += (_, _) => ShowHub(HubViewModel.TabTimers);
            timerOverlayVm.HideRequested += (_, _) => timersVm.HideOverlay();
            timersVm.OverlayVisibilityChanged += (_, _) => UpdateTimerOverlay();

            StartCombatHints(meterSettings);
            // hören ab dem ersten Paket mit (der Startstand der Währungen kommt nur beim Laden der Karte)
            Services.GetRequiredService<PvpLog>();
            Services.GetRequiredService<Currencies>();
            Services.GetRequiredService<Commissions>();
            StartUpdates(meterSettings);
            var hubVm = Services.GetRequiredService<HubViewModel>();
            hubVm.ReportRequested += (_, _) => ShowReport();
            bool replay = Services.GetRequiredService<MeterOptions>().ReplayFile is not null;
            StartDiscordPresence(replay);
            if (!replay)
            {
                Services.GetRequiredService<CommunityController>().Start(hubVm, ShowToast, askConsent: AppUpdate.CanSelfUpdate);
                // Community-Daten (Server) sind mit dem Projektende abgeschaltet und werden nicht mehr gestartet
                {
                    StartTestCapture(hubVm);
                    // Router und Internet mitmessen, damit Lag-Spitzen eine Ursache bekommen (Vorschau, Wunsch 18.10.2026)
                    Services.GetRequiredService<ConnectionMonitor>().StartBackgroundChecks();
                }
                StartPartyJoinPopup(hubVm);
                Services.GetRequiredService<AetherDPS.Engine.Community.ProfileWatcher>().Start();   // eigenes Profil alle 4 Std. (abschaltbar)
            }
        }
        // Wiedergabe: nur das Overlay, das Hauptfenster öffnet sich nicht von selbst
        bool isReplay = Services.GetRequiredService<MeterOptions>().ReplayFile is not null;
        desktop.MainWindow = isReplay ? window : hub;
        viewModel!.Start();
        UpdateTimerOverlay();

        if (Services.GetRequiredService<MeterOptions>().ReplayFile is not null)
        {
            if (Environment.GetCommandLineArgs().Contains("--auto")) mode!.SetAutoMode(true);   // Test des Auto-Modus
            else mode!.Activate();   // Wiedergabe: sofort aktiv
            if (Environment.GetCommandLineArgs().Contains("--offscreen"))
            {
                // Für Screenshots per PrintWindow, ohne dass das Fenster über einem laufenden Spiel auftaucht:
                // unsichtbar öffnen und erst danach aus dem Bildschirm schieben (vorher setzt Windows es auf 0,0)
                window!.ShowInTaskbar = false;
                window.Opacity = 0;
                window.Opened += (_, _) =>
                {
                    window.Position = new PixelPoint(-6000, -6000);
                    window.Opacity = 1;
                };
            }
            window!.Show();
            return;
        }

        // Start in Bereitschaft: Overlay bleibt aus (im Auto-Modus: Mini-Leiste), das Hauptfenster erklärt den Hotkey.
        UpdateOverlay();
        ShowHub(HubTabDps);
    }

    private Engine.Community.DiscordPresence? presence;

    /// <summary>Rich Presence (nur mit Zustimmung, nur an den lokalen Discord-Client). Wiedergaben gelten als „Spiel läuft“.</summary>
    private void StartDiscordPresence(bool replay)
    {
        if (!replay)
        {
            bool running = false;
            DateTime checkedAt = DateTime.MinValue;
            Services.GetRequiredService<Engine.Community.PresenceTracker>().GameRunning = () =>
            {
                if (DateTime.Now - checkedAt > TimeSpan.FromSeconds(10))
                {
                    running = GameLauncher.IsRunning;
                    checkedAt = DateTime.Now;
                }
                return running;
            };
        }
        presence = Services.GetRequiredService<Engine.Community.DiscordPresence>();
        presence.Start();
    }

    /// <summary>Im Auto-Modus per Hotkey oder ✕ ausgeblendet.</summary>
    private bool overlayHiddenByUser;

    /// <summary>Im Auto-Modus per Hotkey eingeblendet, auch wo „Overlays nach Lage“ es sonst verstecken würde (Stadt).</summary>
    private bool overlayShownByUser;

    private void UpdateOverlay()
    {
        if (window is null || mode is null || placement?.IsActive == true) return;
        bool show = mode.AutoMode ? !overlayHiddenByUser : mode.IsActive;
        // Nach Lage: im Dungeon und im Bosskampf von selbst; ein laufender Meter bleibt auch in der Stadt sichtbar
        if (Situation() is { } situation)
            show = !overlayHiddenByUser && (overlayShownByUser || mode.IsActive || OverlayRules.ShowCombat(situation));
        if (overlaysAway) show = false;
        if (show && !window.IsVisible) window.Show();
        else if (!show && window.IsVisible) window.Hide();
    }

    private const int HubTabDps = HubViewModel.TabDps, HubTabSettings = HubViewModel.TabSettings;
    private TrackingMode? mode;
    private GameHotkey? hotkey;
    private ShellWindow? hub;

    private void ShowHub(int tab)
    {
        // Wiedergaben (Tests) öffnen nie das Hauptfenster – sie laufen oft neben dem echten Meter
        if (Services.GetRequiredService<MeterOptions>().ReplayFile is not null) return;
        hub?.ShowTab(tab);
    }

    private PartyJoinWindow? partyJoin;
    private PetRadarWindow? petRadar;

    /// <summary>Neue Gruppenmitglieder einblenden; Klick öffnet ihr Profil im Hub.</summary>
    private void StartPartyJoinPopup(HubViewModel hubVm)
    {
        var vm = Services.GetRequiredService<PartyJoinViewModel>();
        partyJoin = new PartyJoinWindow();
        partyJoin.Attach(vm);
        vm.ProfileRequested += (name, server) =>
        {
            hubVm.Profile.Show(name, server);
            ShowHub(HubViewModel.TabProfile);
        };
        vm.Start();
    }

    private TimersViewModel? timersVm;
    private TimerPills? timerOverlay;

    private void UpdateTimerOverlay()
    {
        if (timerOverlay is null || timersVm is null || placement?.IsActive == true) return;
        // „Nur kurz vorher“: zeigen, sobald ein Termin in den nächsten Minuten ansteht
        bool show = timersVm.OverlayMode switch
        {
            "always" => true,
            "soon" => timerOverlay.HasContent,
            _ => false,
        };
        if (Situation() is { } situation && !OverlayRules.ShowTimers(situation)) show = false;
        if (overlaysAway) show = false;
        if (show) timerOverlay.ShowAll();
        else timerOverlay.HideAll();
    }

    private OverlayPlacement? placement;

    /// <summary>Alles, was der Platzierungsmodus zeigt – Radar und Stagger-Warnung werden dafür notfalls erst gebaut.</summary>
    private IEnumerable<IPlaceableOverlay> PlaceableOverlays()
    {
        if (window is not null) yield return window;
        if (timerOverlay is not null) yield return timerOverlay;
        yield return petRadar ??= CreatePetRadar();
        yield return StaggerWindow();
    }

    private PetRadarWindow CreatePetRadar()
    {
        var radar = new PetRadarWindow(Services.GetRequiredService<PetRadarViewModel>(), Services.GetRequiredService<MeterSettings>());
        radar.PlacementRequested += (_, _) => placement?.Begin();
        return radar;
    }

    private StaggerWarningWindow StaggerWindow() =>
        staggerWarning ??= new StaggerWarningWindow(Services.GetRequiredService<StaggerWarningViewModel>(), Services.GetRequiredService<MeterSettings>());

    /// <summary>Normale Sichtbarkeit aller Overlays (nach dem Platzieren und wenn sich die Lage ändert).</summary>
    private void ApplyOverlayRules()
    {
        UpdateOverlay();
        UpdateTimerOverlay();
        UpdateStaggerWarning(Services.GetRequiredService<MeterSettings>());
    }

    /// <summary>„Overlays nach Lage“: Stadt, Dungeon oder Bosskampf – null, wenn die Einstellung aus ist.</summary>
    private OverlaySituation? Situation()
    {
        if (!Services.GetRequiredService<MeterSettings>().OverlaysBySituation) return null;
        return OverlayRules.Of(Services.GetRequiredService<ZoneTracker>().InInstance, viewModel?.IsBoss == true);
    }

    /// <summary>AION nicht im Vordergrund (Einstellung „Overlays nur im Spiel“): alle Overlays weg.</summary>
    private bool overlaysAway;
    private DateTime gameFocusSeen = DateTime.Now;

    /// <summary>
    /// Alle 200 ms: Ist AION (oder AetherDPS) im Vordergrund? Weg erst nach 1 s woanders (kurze Fokuswechsel,
    /// z. B. beim Einblenden eines Overlays), zurück sofort. Wiedergaben und der Platzierungsmodus zeigen immer.
    /// </summary>
    private void CheckGameFocus(MeterSettings settings)
    {
        bool focused = !settings.OverlaysOnlyInGame || placement?.IsActive == true
            || Services.GetRequiredService<MeterOptions>().ReplayFile is not null || GameFocus.GameOrOwnInForeground();
        if (focused) gameFocusSeen = DateTime.Now;
        bool away = !focused && DateTime.Now - gameFocusSeen > TimeSpan.FromSeconds(1);
        if (away == overlaysAway) return;
        overlaysAway = away;
        ApplyOverlayRules();
        petRadar?.SetAway(away);
    }

    private OverlaySituation? lastSituation;
    private bool situationChecked;

    /// <summary>Jede Sekunde: Hat sich die Lage geändert (oder die Einstellung), Overlays neu verteilen.</summary>
    private void CheckSituation()
    {
        var now = Situation();
        if (situationChecked && now == lastSituation) return;
        situationChecked = true;
        lastSituation = now;
        if (now is not null) Serilog.Log.Information("Lage: {Lage}", now);
        ApplyOverlayRules();
    }

    private void OnToggleTimerOverlay(object? sender, EventArgs e)
    {
        // Tray: aus ↔ an (an = der zuletzt gewählte Modus, sonst „immer“)
        if (timersVm is null) return;
        if (timersVm.OverlayMode == "off") timersVm.SelectedOverlayMode = timersVm.OverlayModes[0];
        else timersVm.HideOverlay();
    }

    private ScreenshotWindow? screenshotWindow;
    private ToastWindow? toast;
    private StartBannerWindow? startBanner;

    private void ShowToast(string title, string text)
    {
        toast ??= new ToastWindow();
        toast.ShowMessage(title, text);
    }

    /// <summary>Spiel-Bildschirm aufnehmen (Hintergrund-Thread) und auf dem anderen Monitor zeigen.</summary>
    private void TakeScreenshot(IntPtr foreground) => Task.Run(() =>
    {
        ScreenCapture.Shot? shot = null;
        try
        {
            shot = ScreenCapture.CaptureGameMonitor(foreground);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Screenshot fehlgeschlagen");
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (shot is null)
            {
                viewModel?.ShowNotice(Loc.T("shot.failed"));
                return;
            }
            screenshotWindow ??= new ScreenshotWindow();
            if (!screenshotWindow.ShowOnOtherScreen(shot.Image, shot.Monitor))
            {
                shot.Image.Dispose();
                viewModel?.ShowNotice(Loc.T("shot.no_second"));
            }
        });
    });

    private void ShowSetup()
    {
        if (setupWindow is not null)
        {
            setupWindow.Activate();
            return;
        }

        var setupViewModel = Services.GetRequiredService<SetupViewModel>();
        setupWindow = new SetupWindow(setupViewModel);
        EventHandler onCompleted = (_, _) => setupWindow?.Close();
        setupViewModel.Completed += onCompleted;
        setupWindow.Closed += (_, _) =>
        {
            setupViewModel.Completed -= onCompleted;
            setupWindow = null;
            if (Npcap.IsInstalled()) StartMeter();
            else if (!meterStarted) Quit();   // Einrichtung abgebrochen, bevor der Meter je lief
        };
        if (!meterStarted && desktop is not null) desktop.MainWindow = setupWindow;
        setupWindow.Show();
    }

    public void Quit()
    {
        if (hub is not null) hub.AllowClose = true;
        Persist();
        InstallPendingUpdate();   // fertig geladenes Update gleich einspielen, gilt ab dem nächsten Start
        desktop?.Shutdown();
    }

    private StaggerPhase? lastStagger;
    private StaggerWarningWindow? staggerWarning;

    /// <summary>Stagger-Warnung (Einstellung, Standard aus) – nur solange eine Phase mit Zeitlimit läuft.</summary>
    private void UpdateStaggerWarning(MeterSettings settings)
    {
        if (placement?.IsActive == true) return;
        var vm = Services.GetRequiredService<StaggerWarningViewModel>();
        vm.Refresh();
        bool wanted = settings.StaggerWarning || Situation() is { } situation && OverlayRules.ShowStagger(situation);
        bool show = wanted && vm.IsActive && !overlaysAway;
        if (show)
        {
            var warning = StaggerWindow();
            if (!warning.IsVisible) warning.Show();
        }
        else if (staggerWarning?.IsVisible == true) staggerWarning.Hide();
    }

    /// <summary>Stagger-Ankündigung und -Ergebnis, Todes-Rückblick, auslaufende Buffs – als kleine Einblendung.</summary>
    private void StartCombatHints(MeterSettings settings)
    {
        var stagger = Services.GetRequiredService<StaggerTracker>();
        // Keine Vorab-Ankündigung mit Skill-Tipps – die wären nur für eine Klasse richtig (Rückmeldung 14.10.).
        stagger.Finished += phase => Dispatcher.UIThread.Post(() =>
        {
            lastStagger = phase;
            Serilog.Log.Information("Stagger {Result} {Boss}: Rest {Rest}/{Max}", phase.Success ? "geschafft" : "verfehlt", phase.BossName, phase.Remaining, phase.Max);
            // Dauer-Leisten von Schild-Gegnern brechen alle paar Sekunden – nur Phasen mit Zeitlimit melden
            if (settings.CombatHints && phase.Timed) ShowToast(Loc.T(phase.Success ? "hint.stagger_ok" : "hint.stagger_fail"), StaggerSummary(phase));
        });
        Services.GetRequiredService<DeathRecap>().Died += report => Dispatcher.UIThread.Post(() =>
        {
            if (!settings.CombatHints) return;
            string text;
            // Täter aus dem Todes-Paket zuerst (sicher), dann der Schaden davor (Schätzung aus den Treffern)
            string killedBy = report.KilledBy is not { } by ? ""
                : (report.KilledBySkill is { } skill
                    ? Loc.T("death.killed_by_skill", report.KilledByPlayer ? Loc.T("death.player", by) : by, skill)
                    : Loc.T("death.killed_by", report.KilledByPlayer ? Loc.T("death.player", by) : by)) + "\n";
            if (report.TotalDamage == 0 && killedBy.Length > 0)
                text = killedBy.TrimEnd();
            else if (report.TotalDamage == 0)
                text = lastStagger is { Success: false } s && DateTime.Now - s.End < TimeSpan.FromSeconds(20)
                    ? Loc.T("hint.death_mechanic_stagger", s.Remaining, s.Max)
                    : Loc.T("hint.death_mechanic");
            else
                text = killedBy + Loc.T("hint.death_damage", Format.Compact(report.TotalDamage), (int)report.Window.TotalSeconds) + "\n"
                    + string.Join("\n", report.Hits.Take(3).Select(h => $"{(h.IsPlayer ? Loc.T("death.player", h.Source) : h.Source)} · {h.Skill}: {Format.Compact(h.Damage)} ({h.Count}×)"));
            if (Services.GetRequiredService<ConnectionMonitor>().LagBefore(report.At, TimeSpan.FromSeconds(6)) is { } lag)
                text += "\n" + Loc.T("hint.death_lag", lag.PeakMs, Loc.T($"conn.cause.{lag.Cause}"));
            ShowToast(Loc.T("hint.death_title"), text);
        });
        Services.GetRequiredService<BuffWatcher>().Expired += name => Dispatcher.UIThread.Post(() =>
        {
            if (settings.CombatHints) ShowToast(Loc.T("hint.buff_title"), Loc.T("hint.buff", name));
        });
    }

    private static string StaggerSummary(StaggerPhase phase)
    {
        var lines = new List<string>
        {
            phase.Success ? phase.BossName : Loc.T("hint.stagger_missing", phase.BossName, phase.Remaining, phase.Max),
            string.Join(" · ", phase.Shares.Take(5).Select(s => $"{(s.IsUser ? Loc.T("player.you") : s.Name)} {s.Points}")),
        };
        if (phase.Shares.FirstOrDefault(s => s.IsUser) is { } me && me.Skills.Count > 0)
            lines.Add(Loc.T("hint.stagger_yours", string.Join(", ", me.Skills.Take(4).Select(k => $"{k.Skill} {k.Points}"))));
        return string.Join("\n", lines);
    }

    private bool updateNotified;

    /// <summary>Beim Start und alle 6 Stunden nach einer neuen Version sehen (nur die veröffentlichte exe).</summary>
    private void StartUpdates(MeterSettings settings)
    {
        var updates = Services.GetRequiredService<UpdateService>();
        if (JustUpdated)
            ShowToast(Loc.T("update.done_title"), Loc.T("update.done", updates.Current));
        if (!AppUpdate.CanSelfUpdate || Services.GetRequiredService<MeterOptions>().ReplayFile is not null) return;

        updates.Changed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (updates.State == UpdateState.Ready && updates.Pending is { } p && !updateNotified)
            {
                updateNotified = true;
                ShowToast(Loc.T("update.ready_title"), Loc.T("update.ready_toast", p.Version));
            }
        });
        var startedAt = DateTime.Now;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            while (true)
            {
                if (settings.AutoUpdate)
                {
                    var state = await updates.CheckAndDownloadAsync();
                    Serilog.Log.Information("Update-Prüfung: {State} (neueste: {Latest}) {Error}",
                        state, updates.Latest?.Version, updates.Error ?? "");
                    // Direkt nach dem Start gefunden: gleich installieren und neu starten –
                    // da läuft noch kein Kampf, und niemand muss in die Einstellungen.
                    if (state == UpdateState.Ready && DateTime.Now - startedAt < TimeSpan.FromMinutes(3))
                        Dispatcher.UIThread.Post(() =>
                        {
                            var run = Services.GetRequiredService<RunTracker>();
                            if (mode is { IsActive: false } && !run.IsRunning)
                            {
                                Serilog.Log.Information("Update beim Start gefunden – installiere und starte neu");
                                RestartForUpdate(onlyIfInstalled: true);
                            }
                        });
                }
                await Task.Delay(TimeSpan.FromHours(1));
            }
        });
    }

    private bool InstallPendingUpdate()
    {
        if (!AppUpdate.CanSelfUpdate) return false;
        var updates = Services.GetRequiredService<UpdateService>();
        if (updates.Pending is null) return false;
        try
        {
            updates.Install(AppUpdate.ExePath);
            Serilog.Log.Information("Update installiert, gilt ab dem nächsten Start");
            return true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Update konnte nicht installiert werden");
            return false;
        }
    }

    /// <summary>
    /// Knopf „Jetzt neu starten“ (Update oder neue Sprache): speichern, ggf. Update einspielen, neu starten.
    /// <paramref name="onlyIfInstalled"/>: automatischer Neustart beim Start – klappt die Installation nicht, weiterlaufen.
    /// </summary>
    /// <summary>
    /// Testaufnahme: Vorschau-Builds schneiden immer alles mit, solange die App läuft (Wunsch 18.10.2026: über die Zeit
    /// herausfinden, was die unbekannten Pakete bedeuten, Auswertung mit <c>aetherdps-cli atlas</c>). Ältere Mitschnitte
    /// packt und kürzt <see cref="AetherDPS.Engine.Capture.CaptureHousekeeping"/>.
    /// </summary>
    private void StartTestCapture(HubViewModel hub)
    {
        var options = Services.GetRequiredService<MeterOptions>();
        var recorder = Services.GetRequiredService<AetherDPS.Engine.Capture.ResearchRecorder>();
        var version = typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0);
        var file = recorder.Start(Path.Combine(options.DataDir, "Mitschnitte"), version.ToString(3));
        Serilog.Log.Information("Testaufnahme: {File}", file);
        GameHotkey.MarkActive = true;   // F8 setzt Marken
        var folder = Path.GetDirectoryName(file)!;
        _ = Task.Run(() => AetherDPS.Engine.Capture.CaptureHousekeeping.Tidy(folder, file));
        var abc = Services.GetRequiredService<AetherDPS.Engine.Capture.PacketAbc>();
        abc.Changed += (_, _) => Dispatcher.UIThread.Post(() => ShowCaptureNotices(hub, file));
        ShowCaptureNotices(hub, file);
    }

    /// <summary>Karte „Aufnahme läuft“ (mit Paket-ABC starten/pausieren) und, solange es läuft, die aktuelle Aufgabe.</summary>
    private void ShowCaptureNotices(HubViewModel hub, string file)
    {
        var abc = Services.GetRequiredService<AetherDPS.Engine.Capture.PacketAbc>();
        bool open = abc.Current is not null;
        hub.ShowNotice(new HubNotice
        {
            Id = "testcapture",
            Icon = "eye",
            Title = Loc.T("testcapture.title"),
            Text = Loc.T("testcapture.text", Path.GetFileName(file)) + (open ? "\n\n" + Loc.T("abc.intro") : ""),
            IsExpanded = open && !abc.Active,   // Knopf „Paket-ABC starten“ sichtbar
            PrimaryText = open ? Loc.T(abc.Active ? "abc.pause" : "abc.start") : null,
            Primary = open ? new CommunityToolkit.Mvvm.Input.RelayCommand(() =>
            {
                if (abc.Active) abc.Pause();
                else if (abc.Start() && abc.Current is { } first) ShowToast(AbcTitle(abc), Loc.T("abc.task." + first) + "\n" + Loc.T("abc.hint"));
            }) : null,
        });
        if (abc.Active && abc.Current is { } task)
            hub.ShowNotice(new HubNotice
            {
                Id = "abc",
                Icon = "scroll",
                Title = AbcTitle(abc),
                Text = Loc.T("abc.task." + task) + "\n" + Loc.T("abc.hint"),
                PrimaryText = Loc.T("abc.done"),
                Primary = new CommunityToolkit.Mvvm.Input.RelayCommand(() => CompleteAbc(true)),
                SecondaryText = Loc.T("abc.skip"),
                Secondary = new CommunityToolkit.Mvvm.Input.RelayCommand(() => CompleteAbc(false)),
            });
        else hub.RemoveNotice("abc");
    }

    private static string AbcTitle(AetherDPS.Engine.Capture.PacketAbc abc) =>
        Loc.T("abc.title", abc.DoneInRound + 1, AetherDPS.Engine.Capture.PacketAbc.Tasks.Count, abc.Round);

    /// <summary>Paket-ABC: aktuelle Aufgabe abhaken (F8 oder Knopf) und die nächste als Einblendung zeigen.</summary>
    private void CompleteAbc(bool ok)
    {
        var abc = Services.GetRequiredService<AetherDPS.Engine.Capture.PacketAbc>();
        if (abc.Complete(ok) is not { } task) return;
        var name = Loc.T("abc.task." + task);
        if (abc.Current is { } next)
            ShowToast(Loc.T(ok ? "abc.toast_done" : "abc.toast_skipped", name), Loc.T("abc.next", Loc.T("abc.task." + next)));
        else ShowToast(Loc.T("abc.finished_title"), Loc.T("abc.finished"));
    }

    private void RestartForUpdate() => RestartForUpdate(onlyIfInstalled: false);

    private void RestartForUpdate(bool onlyIfInstalled)
    {
        bool installed = InstallPendingUpdate();
        if (!installed && onlyIfInstalled) return;
        if (hub is not null) hub.AllowClose = true;
        Persist();
        if (installed) AppUpdate.StartNewVersion();
        else AppUpdate.StartAgain();
        desktop?.Shutdown();
    }

    private bool persisted;

    private void Persist()
    {
        if (persisted) return;
        persisted = true;
        placement?.End();   // mitten im Platzieren beendet: Stellen trotzdem speichern
        hotkey?.Dispose();
        window?.SaveBounds();
        timerOverlay?.SaveBounds();
        viewModel?.Stop();
        if (!meterStarted) return;
        // laufendes Boss-Replay (Meter im Dungeon beendet) speichern
        try { Services.GetRequiredService<AetherDPS.Engine.Replay.ReplayRecorder>().Finish(save: true); }
        catch (Exception) { }
        try
        {
            Services.GetRequiredService<CombatSessionManager>().CompleteAndPersistActiveSessions();
            Services.GetRequiredService<ICombatHistoryStore>().FlushPendingSaves();
        }
        catch (Exception)
        {
            // Beim Beenden nie hängen bleiben – Historie ist nur ein Extra.
        }
    }

    private void OnTrayClicked(object? sender, EventArgs e) => ShowHub(HubTabDps);

    private void OnToggleOverlay(object? sender, EventArgs e)
    {
        if (mode is { AutoMode: true })
        {
            overlayHiddenByUser = !overlayHiddenByUser;
            UpdateOverlay();
        }
        else mode?.Toggle();
    }

    private void OnPlaceOverlays(object? sender, EventArgs e) => placement?.Begin();

    private void OnToggleClickThrough(object? sender, EventArgs e) =>
        window?.SetClickThrough(!window.IsClickThrough);

    private void OnReport(object? sender, EventArgs e) => ShowReport();

    private ReportWindow? reportWindow;

    /// <summary>„Problem melden“ (Tray und Hauptfenster).</summary>
    private void ShowReport()
    {
        if (Services.GetRequiredService<MeterOptions>().ReplayFile is not null) return;
        if (reportWindow is { IsVisible: true })
        {
            reportWindow.Activate();
            return;
        }
        reportWindow = new ReportWindow(Services.GetRequiredService<ReportViewModel>());
        reportWindow.Show();
    }

    private void OnSetup(object? sender, EventArgs e) => ShowSetup();

    private void OnSettings(object? sender, EventArgs e) => ShowHub(HubTabSettings);

    private void OnHub(object? sender, EventArgs e) => ShowHub(HubTabDps);

    private void OnOpenFolder(object? sender, EventArgs e) => viewModel?.OpenDataFolder();

    private void OnQuit(object? sender, EventArgs e) => Quit();
}
