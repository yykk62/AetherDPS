using System.Text.Json;

namespace AetherDPS.Engine;

/// <summary>
/// Unsere eigenen Einstellungen (aetherdps.json im Datenordner). Deckkraft und
/// „Du statt Name“ liegen in den Upstream-Einstellungen (appsettings.user.json).
/// </summary>
public sealed class MeterSettings
{
    public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4;

    /// <summary>Nur Mitglieder der eigenen Gruppe anzeigen (offene Welt).</summary>
    public bool PartyOnly { get; set; } = true;

    /// <summary>Win32-Modifier (MOD_CONTROL usw.) und virtueller Tastencode. Standard: STRG+W.</summary>
    public uint HotkeyModifiers { get; set; } = ModControl;
    public uint HotkeyKey { get; set; } = 0x57;
    public string HotkeyText { get; set; } = "STRG+W";

    /// <summary>Screenshot des Spiel-Bildschirms, Vollbild auf dem Zweitbildschirm. Standard: STRG+S.</summary>
    public bool ScreenshotEnabled { get; set; } = true;
    public uint ScreenshotModifiers { get; set; } = ModControl;
    public uint ScreenshotKey { get; set; } = 0x53;
    public string ScreenshotText { get; set; } = "STRG+S";

    /// <summary>Platzierungsmodus: alle Overlays mit Beispieldaten zeigen und verschieben. Standard: STRG+P.</summary>
    public uint PlacementModifiers { get; set; } = ModControl;
    public uint PlacementKey { get; set; } = 0x50;
    public string PlacementText { get; set; } = "STRG+P";

    /// <summary>Overlays nach Lage: Stadt Timer, Dungeon Kampfanzeige, Bosskampf zusätzlich Stagger. Standard: aus.</summary>
    public bool OverlaysBySituation { get; set; }

    /// <summary>
    /// Overlays nur zeigen, solange AION (oder AetherDPS selbst) im Vordergrund ist – am Desktop und in anderen
    /// Programmen verschwinden sie. Standard: an (Wunsch 20.10.2026).
    /// </summary>
    public bool OverlaysOnlyInGame { get; set; } = true;

    /// <summary>Overlays an fester Position: kein Verschieben mit der Maus, nur noch im Platzierungsmodus. Standard: aus (Wunsch 19.10.2026).</summary>
    public bool OverlaysFixed { get; set; }


    /// <summary>Zuletzt erkannter eigener Charakter – damit der Name auch ohne Teleport stimmt.</summary>
    public string? CharacterName { get; set; }
    public string? CharacterServer { get; set; }
    public int CharacterClassId { get; set; }

    /// <summary>Tritt jemand der Gruppe bei, sein Profil (Kampfkraft, Itemstufe, Waffe) kurz einblenden – lädt bei NCSOFT.</summary>
    public bool PartyJoinPopup { get; set; } = true;

    /// <summary>Pet-Radar (fehlende Pets in der Nähe): „map“ = solange die Spielkarte offen ist, „always“ = dauerhaft, „off“. Position in Bildschirm-Pixeln.</summary>
    public string PetRadarMode { get; set; } = "map";

    /// <summary>Welche Pets Pet-Finder und Radar zeigen: „all“, „missing“ (noch nicht gesammelt), „open“ (nicht auf Höchststufe).</summary>
    public string PetFilter { get; set; } = "open";

    /// <summary>Gattung im Pet-Finder (null = alle) – gilt auch fürs Radar.</summary>
    public string? PetSpecies { get; set; }

    /// <summary>Liste unter der Radar-Karte aufgeklappt.</summary>
    public bool PetRadarList { get; set; } = true;
    public double? PetRadarLeft { get; set; }
    public double? PetRadarTop { get; set; }

    /// <summary>Zoom des Pet-Radars: sichtbarer Umkreis in Metern (null = Standard 600 m).</summary>
    public double? PetRadarMeters { get; set; }

    /// <summary>Größe des Pet-Radars (Breite und Kartenhöhe in DIP; null = so groß wie die Spielkarte, mittig).</summary>
    public double? PetRadarWidth { get; set; }
    public double? PetRadarMapHeight { get; set; }

    /// <summary>Pet-Radar eingeklappt: nur eine kleine Leiste, Klick klappt es wieder auf.</summary>
    public bool PetRadarCollapsed { get; set; }

    /// <summary>Session-ID des Charakters beim letzten Login/Teleport – gilt, solange das Spiel nicht neu gestartet wurde.</summary>
    public int CharacterSessionId { get; set; }
    public DateTime? CharacterSeenAt { get; set; }

    /// <summary>AION 2 über Steam mitstarten, wenn der Meter startet (und das Spiel noch nicht läuft).</summary>
    public bool LaunchGameWithMeter { get; set; }

    /// <summary>Servername, den du selbst eingetragen hast (EU-Server fehlen in den Spieldaten).</summary>
    public string? ServerName { get; set; }

    /// <summary>
    /// Automatisch erfassen: Jeder Bosskampf startet die Aufzeichnung von selbst, ohne Hotkey.
    /// Das Overlay bleibt dann als schmale Leiste sichtbar und klappt im Kampf auf.
    /// </summary>
    public bool AutoTrack { get; set; }

    /// <summary>Kampf-Hinweise: Stagger-Phase (Ankündigung + Ergebnis), Todes-Rückblick, auslaufende Buffs.</summary>
    public bool CombatHints { get; set; } = true;

    /// <summary>Große, halbtransparente Stagger-Warnung mitten im Bild (Restzeit + Leiste). Standard: aus.</summary>
    public bool StaggerWarning { get; set; }

    /// <summary>Stelle der Stagger-Warnung in Bildschirm-Pixeln (null = oben mittig).</summary>
    public double? StaggerLeft { get; set; }
    public double? StaggerTop { get; set; }

    /// <summary>Neue Versionen von GitHub laden (geprüft per SHA-256) und beim nächsten Start installieren.</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>Sprache der Oberfläche und Spieltexte („auto“ = wie Windows). Gilt nach Neustart.</summary>
    public string Language { get; set; } = "auto";

    /// <summary>Anonymer Nutzungszähler: null = noch nicht gefragt, sonst die Antwort.</summary>
    public bool? UsageStats { get; set; }

    /// <summary>
    /// Community-Daten (vorerst nur Vorschau-Builds): Spieldaten ohne Namen an den AetherDPS-Server, für
    /// Live-Feldboss-Timer je Server, Auslastung und Auswertungen über viele Läufe. null = noch nicht gefragt.
    /// </summary>
    public bool? CommunityData { get; set; }

    /// <summary>
    /// Testaufnahme (nur Vorschau-Builds): solange die App läuft, ALLE Rohdaten in Mitschnitte\aufnahme_*.txt schreiben
    /// (wie die geführte Aufnahme, ohne Schritte). Für Testrunden, die hinterher mit aetherdps-cli ausgewertet werden.
    /// Enthält Spielernamen, bleibt lokal. Seit 18.10.2026 zeichnen Vorschau-Builds immer auf; der Schalter bleibt nur für
    /// alte Einstellungsdateien und <see cref="ApplyOverrides"/>.
    /// </summary>
    public bool TestCapture { get; set; }

    /// <summary>
    /// App-Schlüssel eines AetherDPS-Kontos (Konten-Server abgeschaltet): Läufe aus den Community-Daten werden zusätzlich
    /// diesem Konto zugeordnet (persönlicher Verlauf auf aetherdps.com/konto). Leer = anonym.
    /// </summary>
    public string? AccountToken { get; set; }

    /// <summary>UTC-Tag der letzten Gesundheitsmeldung der Community-Daten (höchstens eine je Tag).</summary>
    public string? CommunityHealthDay { get; set; }

    /// <summary>UTC-Tag des letzten Zähler-Signals („2026-10-15“) – höchstens eins pro Tag.</summary>
    public string? LastPingDay { get; set; }

    /// <summary>Version beim letzten Start – ist sie neuer, zeigt der Meter „Was ist neu“.</summary>
    public string? LastSeenVersion { get; set; }

    /// <summary>Discord-Webhook für „An Discord senden“ bei Läufen (leer = aus).</summary>
    public string? DiscordWebhook { get; set; }

    /// <summary>Im Discord-Profil zeigen, was du machst (Rich Presence, nur lokal über den Discord-Client). Standard: aus.</summary>
    public bool DiscordPresence { get; set; }

    /// <summary>Rich Presence: Dungeon- und Bossnamen mit anzeigen (sonst nur „Im Dungeon“/„Bosskampf“).</summary>
    public bool DiscordPresenceNames { get; set; } = true;

    /// <summary>Einmal im Hauptfenster gefragt, ob die Rich Presence an soll (danach nie wieder).</summary>
    public bool DiscordPresenceOffered { get; set; }

    /// <summary>Eigenes Profil alle paar Stunden bei NCSOFT abrufen und den Verlauf lokal festhalten (abschaltbar). Standard: an.</summary>
    public bool ProfileHistory { get; set; } = true;

    /// <summary>Bot-Radar (nur Vorschau-Builds): liest mit, wer in der Nähe ist, und bewertet es. Standard: an.</summary>
    public bool BotRadar { get; set; } = true;

    /// <summary>Bot-Radar, Umgebung: zuletzt gewählte Ansicht und wie viele Wege wie lange zu sehen sind.</summary>
    public bool RadarSurround { get; set; }
    public int RadarTrailMinutes { get; set; } = 5;
    /// <summary>Wege der auffälligsten N Spieler (0 = aller).</summary>
    public int RadarTrailCount { get; set; } = 10;
    public bool RadarAllNames { get; set; }

    /// <summary>Schon angezeigte Nachrichten an alle (Ids aus status.json).</summary>
    public List<string> SeenMessages { get; set; } = [];

    private string? path;

    public event EventHandler? Changed;

    public static MeterSettings Load(string dataDir)
    {
        var file = Path.Combine(dataDir, "aetherdps.json");
        MeterSettings settings;
        try
        {
            settings = File.Exists(file)
                ? JsonSerializer.Deserialize<MeterSettings>(File.ReadAllText(file)) ?? new MeterSettings()
                : new MeterSettings();
        }
        catch (JsonException)
        {
            settings = new MeterSettings();
        }
        settings.path = file;
        // Tastennamen in der Sprache der Oberfläche („STRG+W“ ↔ „CTRL+W“)
        settings.HotkeyText = LocalizeKeys(settings.HotkeyText);
        settings.ScreenshotText = LocalizeKeys(settings.ScreenshotText);
        settings.PlacementText = LocalizeKeys(settings.PlacementText);
        return settings;
    }

    /// <summary>
    /// Vorbereitete Einstellungen für eine Testrunde (nur Vorschau-Builds): <c>vorschau-einstellungen.json</c> im Datenordner,
    /// z. B. <c>{"TestCapture": true, "AutoTrack": true}</c>. Wird einmal übernommen, gespeichert und gelöscht. So überleben
    /// sie auch eine ältere laufende Version, die unbekannte Felder beim Speichern weglassen würde.
    /// </summary>
    public IReadOnlyList<string> ApplyOverrides(string dataDir)
    {
        var file = Path.Combine(dataDir, "vorschau-einstellungen.json");
        var applied = new List<string>();
        if (!File.Exists(file)) return applied;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var p in doc.RootElement.EnumerateObject())
                if (typeof(MeterSettings).GetProperty(p.Name) is { CanWrite: true } prop)
                {
                    prop.SetValue(this, p.Value.Deserialize(prop.PropertyType));
                    applied.Add(p.Name);
                }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { }
        Save();
        try { File.Delete(file); } catch (IOException) { }
        return applied;
    }

    private static string LocalizeKeys(string text)
    {
        var parts = text.Split('+');
        if (parts.Length > 1 && parts[0] is "STRG" or "CTRL") parts[0] = Loc.T("key.ctrl");
        return string.Join('+', parts);
    }

    public void Save()
    {
        try
        {
            if (path is not null)
                File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
        catch (IOException)
        {
            // z. B. kurz von einem Virenscanner gesperrt – beim nächsten Speichern klappt es
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
