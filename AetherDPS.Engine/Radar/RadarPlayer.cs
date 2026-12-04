namespace AetherDPS.Engine.Radar;

/// <summary>Alles, was das Radar über einen Spieler in der Nähe gesehen hat. Zugriff nur unter der Sperre von <see cref="BotRadar"/>.</summary>
public sealed class RadarPlayer(string name, string server)
{
    public const int MaxPoints = 20_000, MaxSkills = 4_000;
    /// <summary>Lücke, ab der eine Anwesenheit als unterbrochen gilt.</summary>
    public static readonly TimeSpan Break = TimeSpan.FromMinutes(10);

    public string Name { get; } = name;
    /// <summary>Server, falls bekannt (leer = nicht im Paket; kann später nachkommen, siehe <see cref="BotRadar"/>).</summary>
    public string Server { get; internal set; } = server;
    public string Key => BotRadar.KeyOf(Name, Server);
    public int Entity { get; set; }
    public int ClassId { get; set; }
    public string ClassName { get; set; } = "";
    public int MapId { get; set; }
    /// <summary>Zuletzt in einer Instanz (Dungeon) gesehen – dort zählen Gruppen nicht.</summary>
    public bool InInstance { get; set; }
    public long FirstMs { get; set; }
    public long LastMs { get; set; }
    /// <summary>Beginn der laufenden Anwesenheit (ohne Lücke über <see cref="Break"/>).</summary>
    public long StreakStartMs { get; set; }
    public HashSet<ulong>? Look { get; set; }

    public List<RadarPoint> Points { get; } = [];
    public List<(long Ms, int Code)> Skills { get; } = [];
    /// <summary>Punktzahl alle 30 s (für „wird auffälliger“).</summary>
    public List<(long Ms, int Score)> Scores { get; } = [];
    public BotVerdict? Verdict { get; set; }

    public TimeSpan Streak => TimeSpan.FromMilliseconds(Math.Max(0, LastMs - StreakStartMs));

    internal void Seen(long ms)
    {
        if (FirstMs == 0) FirstMs = StreakStartMs = ms;
        else if (ms - LastMs > Break.TotalMilliseconds) StreakStartMs = ms;
        LastMs = Math.Max(LastMs, ms);
    }

    internal void Add(RadarPoint point)
    {
        Seen(point.Ms);
        Points.Add(point);
        if (Points.Count > MaxPoints) Points.RemoveRange(0, Points.Count - MaxPoints * 9 / 10);
    }

    internal void AddSkill(long ms, int code)
    {
        Seen(ms);
        // mehrere Pakete für denselben Skill (mehrere Ziele) zählen einmal
        if (Skills.Count > 0 && Skills[^1].Code == code && ms - Skills[^1].Ms < 300) return;
        Skills.Add((ms, code));
        if (Skills.Count > MaxSkills) Skills.RemoveRange(0, Skills.Count - MaxSkills * 9 / 10);
    }
}
