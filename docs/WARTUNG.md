# Wartung

## Aufbau

| Ordner | Herkunft | Inhalt |
|---|---|---|
| `AionDpsMeter.Core`, `AionDpsMeter.Services` | **Upstream** (RATmeter) | Modelle, Spieldaten, Capture, Paketverarbeitung, Sessions |
| `AionDpsMeter.UI`, `AionDpsMeter.Updater` | Upstream | WPF-Oberfläche von RATmeter. Bleibt **unangetastet** im Repo, damit Merges sauber bleiben, und wird von uns nicht gebaut |
| `AetherDPS.Engine` | unser Code | Verdrahtung, Ringpuffer, Wiedergabe, deutsche Namen, synthetische Pakete |
| `AetherDPS.App` | unser Code | Avalonia-Overlay, Texte in `Lang/*.json` |
| `AetherDPS.Cli` | unser Code | `replay` (Mitschnitt auswerten), `demo` (künstlicher Kampf), `radar` (Bot-Radar ohne Fenster), `fight` (Boss-Replay aus Mitschnitt oder Replay-Datei auswerten), `ops`/`frames` (Pakete eines Opcodes bzw. alle mit Zeit als TSV, für die Forschung) |
| `AetherDPS.Tests` | unser Code | Tests der gesamten Pipeline |

## Upstream-Fixes übernehmen (nach jedem AION-2-Patch)

```
git fetch upstream
git log --oneline main..upstream/master        # was ist neu?
git merge upstream/master
dotnet build AetherDPS.slnx && dotnet test AetherDPS.Tests
```

Für `README.md` gilt `merge=ours` (siehe `.gitattributes`). Einmal pro Klon muss dafür dieser Befehl laufen:
`git config merge.ours.driver true`

Upstreams `global.json` (Testausführer Microsoft.Testing.Platform für `AionDpsMeter.Tests`) übernehmen wir nicht: Unsere Testprojekte laufen mit VSTest, und mit der Datei bricht `dotnet test` im Repo ab. Bei einem Merge also wieder löschen (`git rm global.json`). Upstreams `ci.yml` ersetzen wir durch unsere.

### Unsere Änderungen an Upstream-Dateien (bei Konflikten beachten)

| Datei | Änderung | Grund |
|---|---|---|
| `AionDpsMeter.Services/PacketCapture/TcpStreamBuffer.cs` | Event `RawDataAdded` | Ringpuffer für „Problem melden“ |
| `AionDpsMeter.Services/PacketCapture/PacketAccumulator.cs` | Sync-Suche über `buffer.AsSpan(0, length)` | **Bug in Upstream:** `IndexOfArray(pattern, length)` nimmt `length` als Start-Offset und sucht daher nur hinter den gültigen Daten. Die Synchronisierung klappte nur zufällig über alte Pufferreste. → Bug bei RATmeter melden |
| `AionDpsMeter.Services/PacketProcessing/Routing/PacketDispatchService.cs` | Property `Gate` (Filter pro Opcode) | Bereitschaftsmodus: ohne STRG+W wird kein Kampf erfasst, nur Namen und Gruppe |
| `AionDpsMeter.Services/Services/Session/CombatSessionManager.cs` | Event `DamageRecorded` vor `RouteToTargetEntry` | Lauf-Modus (`RunTracker`): Upstream zählt pro Ziel, wir zählen den ganzen Lauf seit STRG+W |
| `AionDpsMeter.Services/Services/Entity/EntityTracker.cs` + `PacketProcessing/Processors/PartyProcessor.cs` | Event `PartyUpdated` und `RaisePartyUpdated(list)` nach dem Gruppen-Paket | Filter „nur meine Gruppe“ (`PartyRoster`) |
| `AionDpsMeter.Services/PacketCapture/CaptureDevice.cs` | `ServerAddress`, Zähler `TcpSegments`/`TcpGaps`/`TcpRetransmits` | Verbindungs-Monitor |
| `AionDpsMeter.Services/PacketCapture/CaptureDevice.cs` | Erkennung zählt Heartbeat-Treffer pro 3 s (≥ 15) statt insgesamt (≥ 5); Watchdog zählt nur echte Heartbeats (≥ 30/min) | **Bug in Upstream:** Startet der Meter vor dem Spiel (oder lädt Steam ein Update), sammelt HTTPS-/Download-Verkehr zufällig 5 Treffer, der Meter rastet auf Port 443/80 ein und hört dem Spiel (EU: Port 13328, ~20 Heartbeats/s) nie zu. Der Watchdog hielt das für gesund, weil er jedes Segment zählte. → bei RATmeter melden |
| `AionDpsMeter.Services/Services/Session/CombatSessionManager.cs` | Events `BuffRecorded`, `SkillCooldownRecorded`, `PlayerDied` | Buff-Leiste, Kampfanalyse |
| `AionDpsMeter.Services/PacketProcessing/Processors/EntityDeathProcessor.cs` + `EntityTracker.cs` | `RaiseEntityDied` / Event `EntityDied` für jede Einheit | Boss-Timer, Boss-Kill-Zeiten im Lauf |
| `AionDpsMeter.Services/Services/Entity/EntityTracker.cs` | Event `UserIdentified` in `SetSessionPlayerName` | Charakter dauerhaft merken (`SelfIdentity`) |

| `AionDpsMeter.Services/AionDpsMeter.Services.csproj` | `SQLitePCLRaw.lib.e_sqlite3` 2.1.13 fest eingetragen | Sicherheitslücke GHSA-2m69-gcr7-jv3q in ≤ 2.1.11 (kam über EF Core Sqlite). Die App nutzte über die Engine schon 2.1.13, so warnt auch das Upstream-Projekt nicht mehr |
| `AionDpsMeter.Core/Data/ServerMap.cs` | `GetName` liefert `#<id>` statt `""` für unbekannte IDs | EU-Server fehlen in der Liste |

| `AionDpsMeter.Services/PacketProcessing/Routing/PacketDispatchService.cs` | Property `Observer` (sieht jedes Paket vor dem Gate) | Dungeon-Erkennung (0x3616), Stagger-Leiste (0xE005) |
| `AionDpsMeter.Services/Services/Session/CombatSessionManager.cs` | Event `RawDamage` + `RaiseRawDamage` | Todes-Rückblick, Stagger-Zuordnung (auch Treffer von Mobs) |
| `AionDpsMeter.Services/PacketProcessing/Processors/DamagePacketProcessor.cs` | `RaiseRawDamage` nach dem Parsen; Skill-Code 0 und NPC-/Boss-Skills (1.000.000–9.999.999, ohne Theostones) nicht mehr verworfen, aber nicht als Spielerschaden gezählt (`IsNpcSkill`) | Mob-Angriffe auf dich, Boss-Fähigkeiten im Replay |

So wenig wie möglich in Upstream-Dateien ändern. Lieber in der Engine erweitern.

## Spieldaten

- Englische Skills und Mobs kommen mit jedem Upstream-Merge (`AionDpsMeter.Core/GameData/Assets`).
- Die Spieltexte in allen 10 Sprachen (Skills, NPCs, Buffs, Dungeons, Klassen, Server, Liste der offenen Welt) aktualisiert `powershell -File tools\update-game-data.ps1` nach `AetherDPS.Engine/GameData` (Quelle: A2Tools, GPL-3.0).
- Pets, Spawnpunkte und Weltkarten aktualisiert `python tools/update-pet-data.py [<commit>]` nach `AetherDPS.Engine/GameData/pets` und `AetherDPS.App/Assets/maps` (Quelle: SkeeveAN/Aion-DPS-Meter, MIT; braucht Pillow). Nach einem großen Patch die neueste Commit-ID dort mitgeben.
- Fehlt ein Name in der gewählten Sprache, gilt Englisch, zuletzt der Upstream-Name (`GameText`).


## Privat arbeiten, öffentlich freigeben

Seit 17.10.2026 zwei Ablagen:

| Remote | Repo | Sichtbar | Was dorthin geht |
|---|---|---|---|
| `privat` | `yykk62/AetherDPS-dev` | nur der Nutzer | alles, laufend (`git push privat main`, Feature-Branches) |
| `origin` | `yykk62/AetherDPS` | öffentlich | nur Freigegebenes, Releases, `status.json` |

- Gearbeitet wird auf `main`, gesichert nach `privat`. Keine Tags nach `privat` pushen (die Release-Pipeline startet bei Tags).
- Der lokale Branch `oeffentlich` folgt `origin/main`. Freigeben: `git switch oeffentlich`, fertige Arbeit per `git merge main` (alles) oder `git cherry-pick <commit>` (einzeln) übernehmen, dann `git push origin oeffentlich:main`.
- Öffentlich bleiben müssen `status.json` auf main (die App liest Nachrichten daraus) und die Releases (Update-Prüfung). Eine Nachricht an alle geht deshalb weiter über `origin`.
- Lizenz: Die App ist GPL-3.0 (Fork von RATmeter). Privat entwickeln ist erlaubt; wer eine veröffentlichte exe bekommt, hat Anspruch auf genau deren Quellcode. Was in einem Release steckt, muss also spätestens mit dem Release in `origin` stehen. Eigener Server-Code ist kein Teil der App und kann künftig privat bleiben (schon Veröffentlichtes bleibt unter der Lizenz, unter der es veröffentlicht wurde).

## Vorschau für den eigenen PC

`powershell -File tools\release.ps1 -Version 0.8.94 -Preview -OutDir artifacts\vorschau-neu -SkipTests` baut eine vollwertige exe, die zusätzlich den lokalen Update-Ordner `%LOCALAPPDATA%\AetherDPS\Vorschau` kennt (`latest.json` + versionierte exe, Pfad steht als AssemblyMetadata `PreviewFeed` in der exe). Eine laufende Vorschau findet neue Vorschauen dort über „Nach Updates suchen“ bzw. die automatische Prüfung und installiert sie wie ein normales Update; öffentliche Releases auf GitHub findet sie weiterhin, die höhere Version gewinnt. Vorschau-Nummern bleiben unter der nächsten öffentlichen Version (0.8.9x vor 0.9.0), damit danach wieder das normale Update greift. Öffentliche Builds (ohne `-Preview`) haben keinen Vorschau-Ordner.

## Release

Releases kommen nur aus `origin` (dort sucht die Update-Prüfung). Vorher den Stand über `oeffentlich` freigeben (siehe oben).

1. Version in `AetherDPS.App/AetherDPS.App.csproj` (`<Version>`) erhöhen und einen Abschnitt `## x.y.z` oben in `CHANGELOG.md` schreiben.
2. Committen, dann `git tag vx.y.z` und `git push origin main vx.y.z`.
3. `.github/workflows/aetherdps-release.yml` baut mit `tools/release.ps1` (Tests, `dotnet publish`, eine einzige exe), schreibt `AetherDPS.exe.sha256` und legt das GitHub-Release mit dem Text aus dem CHANGELOG an.

**Auto-Update** (`AetherDPS.Engine/Updates/UpdateService.cs`, `AetherDPS.App/Services/AppUpdate.cs`):
- Fragt `api.github.com/repos/yykk62/AetherDPS/releases/latest` ab (3 s nach dem Start, dann stündlich). Wird beim Start (erste 3 Min.) eine neue Version fertig geladen und läuft kein Lauf, installiert der Meter sie sofort und startet neu. Drafts und Pre-Releases werden ignoriert.
- Lädt `AetherDPS.exe` nach `%LOCALAPPDATA%\AetherDPS\Update` und übernimmt sie nur, wenn der SHA-256 zu `AetherDPS.exe.sha256` **und** zum `digest`, den GitHub für das Asset meldet, passt.
- Installiert wird beim Beenden über das Tray, beim nächsten Start oder per Knopf „Neu starten“: Die laufende exe wird in `.old` umbenannt, die neue an ihre Stelle kopiert. Bei einem Fehler wird zurückgerollt.
- Nur Builds aus `dotnet publish` aktualisieren sich selbst (Konstante `SELF_UPDATE`). Debug-Builds aus dem Repo tun es nie.
- Testen ohne GitHub: Umgebungsvariable `AETHERDPS_UPDATE_API` auf eine lokale `latest.json` zeigen lassen. Am 13.10.2026 so geprüft: 0.1.0 → 0.1.1 per Knopf und 0.1.1 → 0.1.2 beim nächsten Start.

Die exe entpackt Sprachdateien und Spieldaten beim ersten Start nach `%TEMP%\.net\AetherDPS\<hash>`. Ordner älterer Versionen räumt der Meter beim Start weg.

**Nur ein Meter gleichzeitig:** Ein zweiter Start holt das Hauptfenster der laufenden Instanz nach vorn (Mutex `Local\Aion2Meter` – bewusst der alte Name, damit die neue Version nach dem Update von 0.5.0 auf die alte wartet). Wiedergaben mit `--replay` sind davon ausgenommen.

**Umbenennung (0.6.0):** Bis 0.5.0 hieß alles „Aion2Meter“. Alte Versionen suchten im Release nach `Aion2Meter.exe`; die Pipeline hat dieselbe Datei deshalb bis 0.7.10 zusätzlich unter diesem Namen hochgeladen. Seit 15.10.2026 nicht mehr: Nutzungszahlen und Downloads zeigten keine Installation ≤ 0.5.0 mehr (`Aion2Meter.exe` seit 0.6.0 nie geladen). Der alte Datenordner zieht beim ersten Start um (`LegacyMigration`). GitHub leitet `yykk62/Aion2Meter` auf `yykk62/AetherDPS` um.

## Grafik- und Icon-Set

Alles Eigene liegt in `assets/brand/` (Übersicht und Anleitung: `assets/brand/README.md`): UI-Icons (Relief-Stil, App), Embleme (Webseite, README),
Banner und Hintergründe. Quelle sind Higgsfield-Sheets (4k, lokal; im Repo nur die 2k-WebP-Kopie und die Manifeste).
Nachziehen: `python tools/icons/slice.py` (zerlegen, freistellen, Übersichten) → `python tools/icons/sync.py` (nach `docs/media/brand`; die App bindet `assets/brand/icons/ui` direkt ein) → `python tools/icons/art.py` (Banner mit Text, Hintergründe, Zierleiste). In XAML: `{l:Icon name, Size=12}` (`Services/Icons.cs`),
auf der Webseite `<Icon name="…" />`. Keine NCSOFT-Grafiken darin.
Logo: `python tools/icons/logo.py` (aus `assets/brand/art/raw-logo.png` → `assets/brand/logo/`, `AetherDPS.App/Assets/icon.png|ico`, `docs/media/brand/logo.png`).
Gestaltung „Instrument“ (ab 0.9): Richtung und Regeln in `docs/DESIGN.md`. Farben, Abstände, Radien und Schrift sind Tokens in `AetherDPS.App/Tokens.axaml`
(Grundpalette → Semantik), die Bausteine (`well`, `place`, `cta`, `quiet`, `trace`, Textrollen …) in `Instrument.axaml` unter der Klasse `ins`; `Theme.axaml` biegt Fluent
auf die Tokens um und bindet beides ein (die UI-Tests ebenso). Keine Hex-Werte in Views; C# holt Farben über `Services/TokenBrush.cs` (Ausnahme: Datenfarben wie Klassen, Seltenheit, Pet-Gattungen).
Hauptfenster `Views/ShellWindow.axaml` (`ShellViewModel`): vier Orte Jetzt (`NowView`), Kämpfe (`FightsView`), Welt (Timer, Checkliste, Pets), Daevas (Profil, Gruppe);
Verbindung (`ConnectionPanel`) und Einstellungen als Blätter; Daten und Aktualisierung weiter über `HubViewModel` (alte Reiter-Nummern `HubViewModel.Tab*` bildet `ShellViewModel.Show` auf Orte ab).
Vergleich eines Laufs mit früheren (Urteil, Messlatten, Boss-Zeilen) in `ViewModels/RunComparison.cs`.

## Feldbosse

- Daten: `AetherDPS.Engine/GameData/field_bosses.json`, neu bauen mit `python tools/build-field-bosses.py` (Bosse und Koordinaten von SkeeveAN, MIT; Slots nach eigener Regel, Respawn-Minuten selbst gemessen – der Meter lernt sie zusätzlich bei jedem beobachteten Kill). Namen kommen per NPC-Code aus `GameData/<sprache>/npcs.json`.
- `FieldBosses` liest das Paket 0x9101 (siehe PROTOKOLL.md), Zustand pro Server in `%LOCALAPPDATA%\AetherDPS\feldbosse.json` (inkl. Sternen und selbst gemessener Respawn-Dauer).
- Eltnen/Morheim sind in der EU noch nicht live; ihre Karten erscheinen erst, wenn der Server sie schickt.

## Bot-Radar (nur Vorschau-Builds)

- Engine: `AetherDPS.Engine/Radar/`. `RadarPackets` liest Bewegung (`0x371A/B/C`), Erscheinen mit Position und Aussehen (`0x3645`) und Skill-Nutzung (`0x3802`, kommt auch ohne laufenden Meter), siehe PROTOKOLL.md. `BotRadar` hängt am `PacketDispatchService.Observer`, ordnet Entities über den `EntityTracker` Namen zu (der Name steht erst nach dem Prozessor dort, deshalb ein Paket später) und vergisst die Zuordnung bei jedem Kartenwechsel (`0x3621`).
- Bewertung `BotScore`: Verhalten (Route 25, Wegpunkte 20, Anwesenheit 20, Skill-Folge 15) und Hinweise (Name 10, Aussehen 10). „Auffällig“ ab 45 Punkten und zwei harten Merkmalen, „Sehr auffällig“ ab 70 und drei. Schwellen an echten Spielern gemessen (EU-Aufnahme 14.10., live 17.10.): Menschen wiederholen 0 % ihrer Wegstücke, halten 1–8 % am selben Punkt, wiederholen ihre Skill-Folge zu 10–26 %; die Abstände zwischen Skills sind auch bei Menschen gleichmäßig (±0,05–0,15 s, Animationen), deshalb zählt die Folge mehr als der Takt.
- Identität: nur der Name (`BotRadar.KeyOf`). Den Server rät RATmeter aus zwei passenden Bytes im Paket (`FindServerId`), live oft falsch („anderer Server“ mitten in Verteron); er wird nicht angezeigt. Vorher zählte derselbe Charakter doppelt und „sah aus wie“ sich selbst.
- Skill-Folge aus Treffern (`0x3804`, `RadarPackets.ParseHit`), nicht aus `0x3802`: Sprint (Shift), Ausweichen und Flügel (V) machen keinen Schaden. Mit `0x3802` kamen Spieler in der Stadt auf 15/15.
- Gruppen nur in der offenen Welt (nicht in Instanzen) und nur mit festen Punkten, die mindestens 5 m auseinander liegen – eine Gruppe im Dungeon stand sonst an Tür und Boss „gemeinsam“ (gemessen an der Aufnahme vom 14.10.).
- Umgebung (`Views/RadarSurroundView.cs`, Schalter „Liste | Umgebung“): du in der Mitte auf der Karte, Ringe bis zur Sichtweite, Abtaststrahl (15 fps nur solange sichtbar), Punkte nach Einstufung, Wege der letzten N Minuten für die auffälligsten N (`MeterSettings.RadarTrailMinutes`/`RadarTrailCount`/`RadarAllNames`/`RadarSurround`). Klick auf einen Punkt setzt den Fokus (`RadarViewModel.FocusName`): er mit ganzem Weg, Gruppen-Partner halb, alle anderen fast durchsichtig, darunter eine kurze Begründung; Klick ins Leere, Esc (`ShellViewModel.CloseSheets`) oder × beendet ihn, „Ganze Begründung“ wechselt in die Liste.
- NCSOFT-Profil (Porträt, Klasse, Kampfkraft, Ausrüstung als Kacheln) im Detail und in der Fokus-Leiste: `RadarViewModel.LoadProfile`, nur bei Klick (Zeile, Punkt, Partner, „Profil laden“), nie bei der automatischen Auswahl; gefragt wird mit dem eigenen Server (`MeterSettings.CharacterServer`), weil RATmeters Server-Nummern nicht die von NCSOFT sind.
- Eigene Position: der Server schickt die eigene Bewegung nie zurück, nur ab und zu `0x373C` (Skills, Korrekturen); die eigene Entity kommt aus `0x3633`. Ohne Position ist die Mitte geschätzt (Mitte der Spieler).
- Sichtweite (`BotRadar.SightRadius`): weitester Abstand, in dem ein anderer Spieler bei frischer eigener Position (≤ 3 s) gesehen wurde, zweitgrößter Wert. EU-Aufnahme 14.10.: 116 m; Spieler tauchen meist zwischen 25 und 110 m auf. Weiter schickt das Spiel nichts.
- Laufweg auf der echten Karte, wenn sie bekannt ist (`PetMap` aus `Pets.Maps`: Verteron, Altgard, Abyss; Kacheln über `PetMapView.Tiles`), dazu die eigene Position (`Pets.Position`). Die Ansicht aktualisiert sich mit eigenem Takt (`RadarView`), unabhängig vom Sekundentakt des Hauptfensters.
- Gruppen (`BotGroups`, Merkmal „Gruppe“, 15 Punkte): gemeinsame feste Haltepunkte (beide stehen dort mindestens zweimal auf 1 m genau) zählen ab 3, voll bei 6 – auch zu verschiedenen Zeiten (gleiches Skript). „Zusammen unterwegs“ (über 5 Min. näher als 10 m, während einer läuft) zählt allein nicht, Freunde tun das auch; in der Oberfläche gedämpft „mit … unterwegs“, Bot-Gruppen violett. Neu berechnet höchstens alle 10 s.
- Gespeichert wird nur `radar.json` im Datenordner (Name, Server, Minuten je Tag für 14 Tage, höchste Punktzahl; 30 Tage). Laufwege und Skills bleiben 3 Std. im Speicher. Es geht nichts nach außen.
- App: `RadarViewModel`/`RadarView` (Daevas → Bot-Radar), Laufweg `Views/RadarPathView.cs`. Sichtbar nur, wenn `UpdateService.PreviewFeed` gesetzt ist (Vorschau-Kanal), sonst ist das Radar aus. Schalter `MeterSettings.BotRadar`.
- Prüfen ohne Fenster: `aetherdps-cli radar demo` (drei Bots, vier Menschen aus `Testing/RadarDemo.cs`), `radar <mitschnitt.txt>`, `radar live [sekunden]`. Ausgabe mit Pseudonymen, echte Namen nur mit `--namen` (nie weitergeben).
- Vor einer öffentlichen Freigabe: README und Datenschutzerklärung um `radar.json` ergänzen.

## Boss-Replay (nur Vorschau-Builds)

- Aufnahme `Engine/Replay/ReplayRecorder.cs` (beim Start erzeugt, damit kein Paket fehlt): in Instanzen Bewegung (`0x371A/B/C`, `0x373C`, Wirker-Position aus `0x382A/B`), Skill-Nutzung (`0x3802`), Boss-Leben (`0x8D00`), Stagger (`0xE005`), Treffer über `RawDamage` (Beschwörungen dem Besitzer zugeordnet) und Tode (`EntityTracker.EntityDied`). Beim Verlassen der Instanz (`zone.Changed`) speichert er `Replays/<zeit>_<karte>.json`, wenn es mindestens einen Versuch gab; zusätzlich jede Minute als Zwischenstand (Kopie unter der Sperre, Schreiben im Hintergrund, `Autosave`, CLI aus) und beim Beenden der App (`App.Persist`). Ein Zwischenstand überschreibt nie den Abschluss (`fileGate`). Schalter `Enabled` (App: nur Vorschau), `Always` (CLI).
- Boss-Fähigkeiten brauchten die Upstream-Änderung in `DamagePacketProcessor` (NPC-Skills nicht mehr verworfen), siehe Tabelle oben.
- Versuche (`FindAttempts`): je Boss die Treffer zwischen Spielern und Boss; neuer Versuch nach über 20 s Pause oder wenn das Boss-Leben zurückspringt (über 30 % des Maximums und auf mindestens 90 %). Maximum = größerer Wert aus gemeldetem und gesehenem Leben (`MaxHp`), das gemeldete war bei Lakshmi falsch.
- Auswertung `ReplayAnalysis`: Boss-Seite = alles, was kein Spieler ist und Spieler trifft (in Draupnir kam der tödliche Flächenschaden von einer eigenen Einheit). Flächenschaden = dieselbe Fähigkeit trifft mindestens 2 Spieler in 700 ms. Stagger-Anteil = Abnahme der Leiste, dem Spielertreffer im selben Moment (80 ms) zugeordnet. Fähigkeiten heißen nach ihrem Verhalten (`Abilities`, je Boss nummeriert nach erstem Treffer), weil die Spieldaten-Namen generisch sind („Angriff“): „Wipe-Mechanik“ = trifft bis 8 s nach dem Ende eines verfehlten Staggers und wurde beim Ende gewirkt (±1,5 s) oder trifft mindestens 4× so hart wie der Median (Bakarma: 1800655, gewirkt genau beim Stagger-Ende, Einschlag 3,2 s später mit ~80.000), „Flächenangriff n“ = traf einmal mindestens 2 Spieler in 700 ms, „Einzelangriff n“ sonst. Flächen haben Ort und Radius aus den Getroffenen; die Wipe-Mechanik liegt um den Boss und umfasst alle. Spieler (`PlayerAt`) bleiben ebenso an ihrer letzten Stelle, wenn sie still stehen (vorher verschwanden sie nach 15 s, bis zu 19 % der Kampfzeit). Boss-Position (`BossAt`): das Spiel meldet ihn erst, wenn er sich bewegt – bis dahin gilt die erste Stelle im Versuch, ganz ohne Position die Mitte der Gruppe (gestrichelt).
- Ansicht Kämpfe → Replays (`ReplayViewModel`, `Views/ReplayCanvas.cs`, `Views/ReplayTimeline.cs`): oben auf der Karte immer die Lebensleiste, Flächen leuchten 2,5 s mit Namen der Getroffenen und bleiben dann gestrichelt stehen, die Wipe-Mechanik wächst vom Wirken bis zum Einschlag mit Countdown; Farben je Fähigkeit (`ReplayPalette`) gleich auf Karte, Zeitleiste und in der Leiste „Fähigkeiten des Bosses“; rechts Ereignisse und Gruppe. Tasten (Fokus in der Ansicht): Leertaste, ←/→ 5 s (Umschalt 1 s), Pos1/Ende. Für Dungeons gibt es keine Kartenkacheln; der Grundriss entsteht aus allen Spielerwegen im Mitschnitt (1-m-Zellen, um 1 m verbreitert, Sprünge über 25 m oder 3 s nicht verbunden).
- Prüfen: `aetherdps-cli fight <mitschnitt.txt|replay.json> [--namen]`, `ReplayDemo` (ausgedachte Namen) für Tests und Bilder, UI-Test `Kaempfe_Replay` nimmt mit `AETHERDPS_REPLAY=<datei>` eine echte Datei.
- Replay-Dateien enthalten Namen der Mitspieler: nie committen. Vor einer öffentlichen Freigabe README und Datenschutzerklärung um den Ordner `Replays` ergänzen.

## Community-Funktionen

`AetherDPS.Engine/Community/` – alles, was ins Netz geht:
- `CommunityService`: täglicher Zähler (`POST /v1/ping`, nur mit Zustimmung `MeterSettings.UsageStats`, höchstens einmal pro UTC-Tag), Fehlerberichte (`POST /v1/report`), `status.json` von GitHub (Nachrichten an alle, Discord-Link, optional neue Server-Adresse `api`). Test gegen lokalen Server: `AETHERDPS_API`, `AETHERDPS_STATUS`.
- `ReportText`: Absturz merken (`absturz.txt` im Datenordner), Log lesen, Namen entfernen.
- `PatchDetector`: 3000 Pakete ohne ein Grundpaket (Zeit, Spawn, Leben, Schaden, Karte) = Spiel-Update vermutet.
- In der App: `CommunityController` (Hinweiskarten, Schleife alle 15 Min.), `ReportViewModel`/`ReportWindow`.
- `DiscordPresence` + `PresenceTracker`/`PresenceText` (`Presence.cs`): Rich Presence, nur mit Zustimmung (`MeterSettings.DiscordPresence`), nur lokal über `\\.\pipe\discord-ipc-0..9` (Handshake op 0, `SET_ACTIVITY` op 1). Ohne Discord alle 30 s neuer Versuch, Aktualisierung höchstens alle 15 s. Client-ID 1560475211114090566 (App „AetherDPS“ im Developer Portal), großes Bild = Asset `logo` (Rich Presence → Art Assets). Ohne Fenster gegen das echte Discord prüfen: `aetherdps-cli presence demo` (oder mit einem Mitschnitt statt `demo`).

Kosten: ein Worker-Aufruf pro Nutzer und Tag plus Fehlerberichte; `status.json` kommt von GitHub und kostet nichts.

**Signatur:** Die exe ist noch nicht signiert, deshalb warnt SmartScreen. Kostenlos für Open-Source-Projekte geht das über die SignPath Foundation (Antrag mit öffentlichem Repo nötig). Wäre ein Schritt in der Release-Pipeline.
