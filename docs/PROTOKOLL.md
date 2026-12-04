# AION-2-Protokoll (Server → Client)

Neue Pakete findet die geführte Aufnahme (Tray → „Geführte Aufnahme starten“) zusammen mit
`aetherdps-cli research <aufnahme.txt> [ausgabeordner]`: Opcodes je Abschnitt zwischen zwei F8-Marken,
seltene Opcodes, erkannte Ereignisse. `AETHERDPS_FULL=E005,3616` schreibt komplette Pakete,
`AETHERDPS_WINDOW=02:46:40-02:46:56` alle Pakete eines Zeitfensters. Ausgabe nie ins Repo (Spielernamen).

Stand: Oktober 2026, ausgelesen aus RATmeter, NOIA2 und a2kit. Die maßgebliche Wahrheit ist der Code in
`AionDpsMeter.Services/PacketProcessing`.

- **Keine Verschlüsselung** in Richtung Server → Client. Nur Client → Server ist verschlüsselt, und die Richtung brauchen wir nicht.
- **Sync-Muster** `0E 00 36`: ein 11-Byte-Keepalive, an dem sich der TCP-Strom ausrichtet.
- **Rahmen:** `varint L` + Daten. Die Gesamtlänge ist `L + len(varint) − 4`. Danach kommt ein 2-Byte-Opcode (little endian).
- **Container:** Opcode `FF FF` → `u32` entpackte Größe + LZ4-Block. Der Inhalt sind wieder Rahmen. Optional steht ein Flag-Byte `0xF0–0xFE` davor.

| Opcode | Bedeutung |
|---|---|
| `0x3804` | Schaden |
| `0x3805` | Schaden über Zeit (DoT) |
| `0x3603` | Serverzeit (daraus wird der Ping berechnet) |
| `0x8D00` | Rest-HP |
| `0x8D04` | Tod einer Einheit |
| `0x3641` | Mob/Beschwörung erscheint |
| `0x382A`, `0x382B` | Buffs |
| `0x3633` | eigener Charakter |
| `0x3645` | andere Spieler: `[Entity varint] 4 Byte, Flag, varint Länge, Name`, 8 Byte nach dem Namen `x y z f32` (Position beim Erscheinen), danach Aussehen und Ausrüstung (rund 1,4 KB, nicht einzeln gelesen) |
| `0x3620` | Verknüpfung globale ↔ Session-ID |
| `0x3649` | Charakterwerte |
| `0x9702` | Gruppe |
| `0x3847` | Skill-Abklingzeit |
| `0x3616` | Serverwechsel: neue Spielserver-Adresse als Text (z. B. `87.232.75.228`). Kommt beim Betreten und Verlassen eines Dungeons, nicht bei Teleports. Der Name des Dungeons steht nicht drin |
| `0xE005` | Stagger-Leiste eines Bosses: `[Boss varint] 03 01 [Max u32] [Aktuell u32] [Zustand]`, Zustand 3 = angekündigt, 2 = läuft, 0/1 = vorbei. `[Boss] 00 03 02 00` = Leiste gebrochen. Jeder Skill senkt sie um einen festen Wert (Tabelle in `StaggerTracker`) |
| `0x3621` | Karte geladen: `u32 Zähler, u32 Karten-Id`. Instanzen haben Ids ab 600000 = Dungeon-Id mit Schwierigkeit (A2Tools). In der EU-Aufnahme: Draupnir 600032, Verteron 1010 |
| `0x9101` | Feldboss-Liste der Karte, jede Sekunde solange die Karte im Spiel offen ist: `u16 0, Karte u32, Anzahl u8, n × (lebt u8, Slot varint, [lebt: x y z f32], [u8?], Zeit i64 ms)`. Slot = Karte×100+Platz (Eltnen/Morheim: NPC-Code). Zeit = seit wann er lebt bzw. Respawn. Geprüft an EU-Aufnahme (Verteron, 24 Bosse) |
| `0x6100` | Zeitlimit im Dungeon: `Karte u32, Art u8, Start i64 ms, Ende i64 ms`. Draupnir: Art 1 = 30 s Start-Countdown, Art 2 = 60 Min. |
| `0x371B` / `0x371C` / `0x371A` | Bewegung einer Einheit (Spieler und Mobs): losgehen / unterwegs (etwa 1×/s) / stehen bleiben. `[Entity varint] 2 Byte, x y z f32, u16 Blickrichtung` (beim Stehenbleiben nur einmal). Geprüft an EU-Aufnahme und live (17.10.2026) |
| `0x371D` | Schritt einer Einheit (10×/s): `[Entity varint] Flags, kleine relative Werte, Blickrichtung`. Nicht genutzt, die absoluten Positionen aus `0x371C` reichen |
| `0x3729`, `0x372A`, `0x372F` | Bewegung von Mobs bzw. Projektilen mit Zielrichtung (Floats), nicht genutzt |
| `0x3802` | Skill benutzt: `[Entity varint] u8, Skill u32, …`. Kommt für alle Einheiten in Sichtweite, auch ohne Treffer und ohne laufenden Meter (Bot-Radar) |
| `0x8D21` | Kampf an/aus eines Mobs: `[Mob varint] 00 {00/01}` (laut Aion2Flow/TK; noch nicht genutzt) |
| `0x9707` | Beitrittsanfrage an deine Gruppe (Name, Klasse, Kampfkraft, Server; laut TK-open-public/Waffle; in EU noch nicht gesehen, noch nicht genutzt) |
| `0x3804` mit Skill 0 | normaler Angriff eines Mobs (z. B. auf dich) – RATmeter verwirft ihn, wir nutzen ihn für den Todes-Rückblick |

**Reichweite** (gemessen an 7 Draupnir-Replays, 19.10.2026): Schaden der Gruppe am Boss kommt aus der ganzen Instanz (über 250 m), ebenso Stagger-Leiste und Skill-Pakete des Bosses. Treffer von Mobs auf *andere* Spieler kommen nur aus der Nähe: 95 % aus höchstens 40–65 m, kaum einer über 80 m. Wer als Läufer die Teleporter aktiviert, sieht am Boss also Schaden und Stagger, aber nicht, wen der Boss trifft (`ReplayAnalysis.SightRange`, `AwaySpans`).

**Schadenspaket:**
1. `target varint`
2. `switch varint` (`&0x0F`, 4–7)
3. `flag varint`
4. `actor varint`
5. `skill u32`
6. `u8`
7. `damageType varint` (3 = kritisch)
8. bei switch ≠ 4: `flags u8, u8, direction u8`
9. `u32` und 4 Byte
10. `varint`
11. `damage varint`

Die Klasse ergibt sich aus den ersten zwei Ziffern der Skill-ID: 11 Gladiator, 12 Templer, 13 Assassine, 14 Waldläufer, 15 Magier, 16 Beschwörer, 17 Kleriker, 18 Kantor, 19 Faustkämpfer.

**Was nach Patches typischerweise bricht** (laut RATmeter-Historie):
- Der Aufbau des Gruppen-Pakets (mehrmals im Sommer 2026)
- Der Aufbau des Schadenspakets (Season 1)
- Opcodes verschieben sich selten, das ist bisher einmal passiert (Patch 6.10)
