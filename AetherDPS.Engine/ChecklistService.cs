using System.Text.Encodings.Web;
using System.Text.Json;

namespace AetherDPS.Engine;

public enum ChecklistPeriod { Daily, Weekly }

public sealed class ChecklistItem
{
    public string Text { get; set; } = "";
    public ChecklistPeriod Period { get; set; }
    public DateTime? DoneAt { get; set; }
}

public sealed class ChecklistData
{
    /// <summary>
    /// 09:00 Uhr deutscher Zeit: im Spiel bestätigt am 18.10.2026 („Pflichten“: um 06:43 noch 2 Std. 17 übrig).
    /// Bis dahin nahm die App 06:00 an.
    /// </summary>
    public int DailyResetHour { get; set; } = 9;
    public DayOfWeek WeeklyResetDay { get; set; } = DayOfWeek.Wednesday;
    public int WeeklyResetHour { get; set; } = 9;

    /// <summary>Gesetzt, sobald alte Dateien von 06:00 auf 09:00 umgestellt sind (fehlt in Dateien vor 18.10.2026).</summary>
    public bool? ResetFixed { get; set; }
    public int ReminderMinutes { get; set; } = 30;
    public List<ChecklistItem> Items { get; set; } =
    [
        new() { Text = Loc.T("check.default.daily_quests"), Period = ChecklistPeriod.Daily },
        new() { Text = Loc.T("check.default.daily_dungeons"), Period = ChecklistPeriod.Daily },
        new() { Text = Loc.T("schedule.default.rift"), Period = ChecklistPeriod.Daily },
        new() { Text = Loc.T("check.default.weekly_quests"), Period = ChecklistPeriod.Weekly },
        new() { Text = Loc.T("check.default.weekly_dungeons"), Period = ChecklistPeriod.Weekly },
    ];
}

/// <summary>
/// Daily-/Weekly-Checkliste. Ein Haken gilt bis zum nächsten Reset (Zeiten einstellbar,
/// weil sie je nach Server abweichen können). Erinnert vor dem Reset an Offenes.
/// </summary>
public sealed class ChecklistService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string file;
    private readonly Lock gate = new();
    private readonly HashSet<string> reminded = [];

    public ChecklistData Data { get; }

    public event Action<string, string>? Reminder;
    public event EventHandler? Changed;

    public ChecklistService(MeterOptions options)
    {
        file = Path.Combine(options.DataDir, "checkliste.json");
        try
        {
            Data = File.Exists(file) ? JsonSerializer.Deserialize<ChecklistData>(File.ReadAllText(file), Json) ?? new() : new();
        }
        catch (JsonException)
        {
            Data = new();
        }
        // Alte Annahme 06:00 → 09:00 (nur der alte Standard, eigene Einstellungen bleiben)
        if (Data.ResetFixed != true)
        {
            if (Data.DailyResetHour == 6) Data.DailyResetHour = 9;
            if (Data.WeeklyResetHour == 6) Data.WeeklyResetHour = 9;
            Data.ResetFixed = true;
            if (File.Exists(file)) Save();
        }
    }

    public static DateTime LastDailyReset(DateTime now, int hour)
    {
        var reset = now.Date.AddHours(hour);
        return reset > now ? reset.AddDays(-1) : reset;
    }

    public static DateTime LastWeeklyReset(DateTime now, DayOfWeek day, int hour)
    {
        var reset = now.Date.AddDays(-(((int)now.DayOfWeek - (int)day + 7) % 7)).AddHours(hour);
        return reset > now ? reset.AddDays(-7) : reset;
    }

    public DateTime LastReset(ChecklistPeriod period, DateTime now) => period == ChecklistPeriod.Daily
        ? LastDailyReset(now, Data.DailyResetHour)
        : LastWeeklyReset(now, Data.WeeklyResetDay, Data.WeeklyResetHour);

    public DateTime NextReset(ChecklistPeriod period, DateTime now) =>
        LastReset(period, now).AddDays(period == ChecklistPeriod.Daily ? 1 : 7);

    public bool IsDone(ChecklistItem item, DateTime? at = null) =>
        item.DoneAt is DateTime done && done >= LastReset(item.Period, at ?? DateTime.Now);

    public void SetDone(ChecklistItem item, bool done)
    {
        lock (gate) item.DoneAt = done ? DateTime.Now : null;
        Save();
    }

    public void Add(string text, ChecklistPeriod period)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (gate) Data.Items.Add(new ChecklistItem { Text = text.Trim(), Period = period });
        Save();
    }

    public void Remove(ChecklistItem item)
    {
        lock (gate) Data.Items.Remove(item);
        Save();
    }

    /// <summary>Regelmäßig aufrufen: erinnert X Minuten vor dem Reset an offene Punkte.</summary>
    public void Tick(DateTime? at = null)
    {
        var now = at ?? DateTime.Now;
        foreach (var period in new[] { ChecklistPeriod.Daily, ChecklistPeriod.Weekly })
        {
            var next = NextReset(period, now);
            if (next - now > TimeSpan.FromMinutes(Data.ReminderMinutes)) continue;
            int open;
            lock (gate) open = Data.Items.Count(i => i.Period == period && !IsDone(i, now));
            if (open == 0 || !reminded.Add($"{period}:{next:O}")) continue;
            Reminder?.Invoke(Loc.T(period == ChecklistPeriod.Daily ? "check.reset_daily" : "check.reset_weekly", next), Loc.T("check.open_items", open));
        }
    }

    public void Save()
    {
        lock (gate) File.WriteAllText(file, JsonSerializer.Serialize(Data, Json));
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
