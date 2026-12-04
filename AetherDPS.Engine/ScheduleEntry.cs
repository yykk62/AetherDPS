using System.Globalization;
using System.Text.Json.Serialization;

namespace AetherDPS.Engine;

/// <summary>
/// Fester Zeitplan (Riss, Weltboss, Event …): entweder Wochentage + Uhrzeiten oder ein Takt
/// („alle 3 Stunden ab 02:00“). Alle Zeiten in deiner lokalen Uhrzeit.
/// </summary>
public sealed class ScheduleEntry
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "Event";
    public bool Enabled { get; set; } = true;
    public bool ShowInOverlay { get; set; } = true;
    public bool Reminder { get; set; } = true;

    /// <summary>Leer = jeden Tag.</summary>
    public List<DayOfWeek> Days { get; set; } = [];

    /// <summary>Uhrzeiten „HH:mm“. Bei Takt: die erste Zeit ist der Startpunkt.</summary>
    public List<string> Times { get; set; } = [];

    /// <summary>&gt; 0: wiederholt sich in diesem Takt (Stunden) ab der ersten Uhrzeit.</summary>
    public double IntervalHours { get; set; }

    /// <summary>So lange ist der Termin nach dem Start offen (Riss: Portal ca. 10 Min.); 0 = unbekannt.</summary>
    public int OpenMinutes { get; set; }

    /// <summary>Während der Termin offen ist, weiter anzeigen (statt gleich auf den nächsten Termin zu springen).</summary>
    public bool ShowOpen { get; set; } = true;

    /// <summary>Vorlage, deren Zeiten für EU noch nicht bestätigt sind.</summary>
    public bool Unconfirmed { get; set; }

    public DateTime? Next(DateTime now)
    {
        var times = Times.Select(t => TimeSpan.TryParse(t, CultureInfo.InvariantCulture, out var ts) ? ts : (TimeSpan?)null)
            .OfType<TimeSpan>().OrderBy(t => t).ToList();
        if (times.Count == 0) return null;

        if (IntervalHours > 0)
            return TimerService.NextRift(now, times[0].ToString(@"hh\:mm"), IntervalHours);

        for (int d = 0; d <= 7; d++)
        {
            var date = now.Date.AddDays(d);
            if (Days.Count > 0 && !Days.Contains(date.DayOfWeek)) continue;
            foreach (var t in times)
                if (date + t > now) return date + t;
        }
        return null;
    }

    /// <summary>Start des Termins, der gerade offen ist (Start ≤ jetzt &lt; Start + <see cref="OpenMinutes"/>), sonst null.</summary>
    public DateTime? OpenSince(DateTime now) =>
        OpenMinutes > 0 && Next(now.AddMinutes(-OpenMinutes)) is DateTime start && start <= now ? start : null;

    /// <summary>„Mo, Do, Sa · 20:00, 23:00“ oder „alle 3 Std. ab 02:00“, dahinter der Hinweis (z. B. welche Bosse).</summary>
    public string Describe()
    {
        string when;
        if (IntervalHours == 1)
            when = Loc.T("schedule.hourly", (Times.FirstOrDefault() ?? "00:00")[^2..]);
        else if (IntervalHours > 0)
            when = Loc.T("schedule.every", IntervalHours.ToString("0.##", Loc.Culture), Times.FirstOrDefault() ?? "–");
        else
        {
            var days = Days.Count == 0 ? Loc.T("schedule.daily")
                : string.Join(", ", Days.OrderBy(d => ((int)d + 6) % 7).Select(d => Loc.Culture.DateTimeFormat.AbbreviatedDayNames[(int)d]));
            when = $"{days} · {string.Join(", ", Times)}";
        }
        return Note is { Length: > 0 } note ? $"{when} · {note}" : when;
    }

    /// <summary>Hinweis hinter den Zeiten (Abyss-Bosse: Namen und Ebene); kommt beim Start aus dem Katalog.</summary>
    [JsonIgnore] public string? Note { get; set; }

    /// <summary>Anzeigename aus den Spieldaten (Abyss-Bosse); kommt beim Start aus dem Katalog.</summary>
    [JsonIgnore] public string? Label { get; set; }

    /// <summary>Nur in Vorschau-Builds: Beritra, Shugofesta und die Abyss-Bosse als Termine (wie auf der Webseite).</summary>
    [JsonIgnore] public bool IsPreviewOnly => Id is "beritra" or "shugo" || Id?.StartsWith("abyss_", StringComparison.Ordinal) == true;

    /// <summary>Fester Termin aus dem Katalog (<see cref="Builtins"/>); leer = selbst angelegt (alt).</summary>
    public string? Id { get; set; }

    /// <summary>Anzeigename: feste Termine in der gewählten Sprache.</summary>
    public string DisplayName => Label ?? (Id is { } id && !id.StartsWith("abyss_", StringComparison.Ordinal) ? Loc.T("schedule.default." + id) : Name);

    /// <summary>
    /// Die festen EU-Termine (Europe/Berlin), die sicher stimmen – an- und abwählbar, nicht bearbeitbar.
    /// Raumzeit-Riss alle 3 Std. ab 02:00 und Artefakt-Belagerung Mo/Do/Sa 21:00 nach TheLoop705/aion2dps
    /// (GPL-3.0-or-later; die Belagerung bestätigt die spieleigene Bossliste). Abyss-Bosse (Nahma,
    /// Vollstrecker, Kaira) stehen mit ihren festen Zeiten bei den Feldbossen.
    /// </summary>
    public static List<ScheduleEntry> Builtins() =>
    [
        new() { Id = "rift", Name = Loc.T("schedule.default.rift"), Category = "Riss", Times = ["02:00"], IntervalHours = 3, OpenMinutes = 10 },
        new()
        {
            Id = "artifact_siege", Name = Loc.T("schedule.default.artifact_siege"), Category = "Event",
            Days = [DayOfWeek.Monday, DayOfWeek.Thursday, DayOfWeek.Saturday], Times = ["21:00"], OpenMinutes = 30,
        },
    ];

    /// <summary>
    /// Vorschau: Termine wie auf der Webseite (web/src/data/events.ts). Beritra-Luftangriff stündlich zur halben
    /// Stunde (für EU noch nicht bestätigt), Shugofesta stündlich zur vollen, Eintritt 3 Min. (bestätigt). Dazu die Abyss-Bosse mit
    /// fester Zeit aus den Spieldaten, je Zeitplan ein Termin (wie lib/timeline-data.ts der Webseite).
    /// </summary>
    public static List<ScheduleEntry> PreviewBuiltins(IEnumerable<FieldBossMap> maps)
    {
        var list = new List<ScheduleEntry>
        {
            new()
            {
                Id = "beritra", Name = Loc.T("schedule.default.beritra"), Category = "Weltboss", Times = ["00:30"], IntervalHours = 1,
                OpenMinutes = 5, Unconfirmed = true, Reminder = false, Note = Loc.T("schedule.note.beritra"),
            },
            new()
            {
                // Eintritt genau 3 Min. ab der vollen Stunde (im Spiel bestätigt 20.10.2026)
                Id = "shugo", Name = Loc.T("schedule.default.shugo"), Category = "Event", Times = ["00:00"], IntervalHours = 1,
                OpenMinutes = 3, Reminder = false, Note = Loc.T("schedule.note.shugo"),
            },
        };

        var groups = new List<(FixedSpawn Fixed, List<string> Names, List<string> Where)>();
        foreach (var map in maps)
            foreach (var boss in map.Bosses)
            {
                if (boss.Fixed is not { } f) continue;
                var g = groups.FirstOrDefault(g => SameSpawn(g.Fixed, f));
                if (g.Fixed is null) groups.Add(g = (f, [], []));
                g.Names.Add(boss.Name);
                if (!g.Where.Contains(map.Name)) g.Where.Add(map.Name);
            }
        foreach (var (f, names, where) in groups)
        {
            var distinct = names.Distinct().ToList();
            var list2 = string.Join(", ", distinct.Select(n => names.Count(x => x == n) is var c && c > 1 ? $"{n} ({c}×)" : n));
            var e = new ScheduleEntry
            {
                Id = f.Kind == "cycle" ? $"abyss_c{f.Base?.Replace(":", "")}_{f.EveryMinutes}" : $"abyss_w{string.Concat(f.Days ?? [])}_{f.At?.Replace(":", "")}",
                Category = "Weltboss", OpenMinutes = f.OpenMinutes,
                // „Wächtergott Nahma“ statt „Wächtergott Nahma / Wütender Wächtergott Nahma“
                Label = distinct.Count > 2 ? Loc.T("schedule.default.abyss_world")
                    : distinct.Aggregate((a, b) => b.Contains(a, StringComparison.Ordinal) ? a : a.Contains(b, StringComparison.Ordinal) ? b : $"{a} / {b}"),
                Note = $"{list2} · {string.Join(", ", where)}",
            };
            e.Name = e.Label;
            if (f.Kind == "cycle")
            {
                e.Times = [f.Base ?? "00:00"];
                e.IntervalHours = f.EveryMinutes / 60.0;
            }
            else
            {
                e.Days = (f.Days ?? []).Select(d => (DayOfWeek)d).ToList();
                e.Times = [f.At ?? "00:00"];
            }
            list.Add(e);
        }
        return list;
    }

    private static bool SameSpawn(FixedSpawn a, FixedSpawn b) =>
        a.Kind == b.Kind && a.At == b.At && a.Base == b.Base && a.EveryMinutes == b.EveryMinutes && a.OpenMinutes == b.OpenMinutes
        && (a.Days ?? []).SequenceEqual(b.Days ?? []);
}
