using AionDpsMeter.Services.Services.Entity;
using AionDpsMeter.Services.Services.Session;

namespace AetherDPS.Engine;

public sealed record DeathHit(string Source, string Skill, long Damage, int Count, bool IsPlayer = false);

/// <summary>Woran bin ich gestorben? Schaden auf dich in den letzten Sekunden vor dem Tod.</summary>
/// <param name="KilledBy">Täter laut Todes-Paket (<see cref="KillFeed"/>): Spielername oder NPC-Name, sonst null.</param>
public sealed record DeathReport(DateTime At, TimeSpan Window, long TotalDamage, IReadOnlyList<DeathHit> Hits,
    string? KilledBy = null, string? KilledBySkill = null, bool KilledByPlayer = false);

/// <summary>
/// Merkt sich den Schaden, den DU in den letzten Sekunden bekommst (RATmeter verwirft Treffer von
/// Mobs, wir fangen sie über <c>RawDamage</c> ab), und meldet beim eigenen Tod eine Zusammenfassung.
/// Treffer von Spielern zählen mit, außer von dir und deiner Gruppe (PvP im Abyss, Rückmeldung 18.10.: dort stand
/// sonst nur ein Mob oder „Mechanik“ im Rückblick).
/// </summary>
public sealed class DeathRecap
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(8);

    private readonly SelfIdentity self;
    private readonly EntityTracker entities;
    private readonly PartyRoster roster;
    private readonly KillFeed feed;
    private readonly Lock gate = new();
    private readonly Queue<(DateTime At, int Actor, int Skill, long Damage)> incoming = new();
    private DateTime lastReport;

    public DeathRecap(CombatSessionManager sessions, EntityTracker entities, SelfIdentity self, PartyRoster roster, KillFeed feed)
    {
        this.feed = feed;
        this.self = self;
        this.entities = entities;
        this.roster = roster;
        sessions.RawDamage += OnRawDamage;
        entities.EntityDied += OnDied;
    }

    public event Action<DeathReport>? Died;

    /// <summary>Uhr – für die Auswertung von Mitschnitten auf Paketzeit umstellbar.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    public int IncomingHits { get; private set; }

    private void OnRawDamage(int targetId, int actorId, int skillCode, long damage)
    {
        if (self.SelfId != targetId || actorId == targetId || damage <= 0) return;
        // Heilungen und Buffs von Mitspielern kommen im selben Paket – nur Gegner zählen (14.10.: Heiler stand sonst im Rückblick)
        if (AionDpsMeter.Core.GameData.Services.GameDataProvider.Instance.IsHealingSkill(skillCode)) return;
        if (entities.GetPlayerEntity(actorId) is { } player && (player.IsUser || IsPartyMember(player.Name))) return;
        var now = Clock();
        lock (gate)
        {
            incoming.Enqueue((now, actorId, skillCode, damage));
            IncomingHits++;
            while (incoming.Count > 0 && now - incoming.Peek().At > Window) incoming.Dequeue();
        }
    }

    private void OnDied(int entityId)
    {
        if (self.SelfId != entityId) return;
        var now = Clock();
        List<(DateTime At, int Actor, int Skill, long Damage)> hits;
        lock (gate)
        {
            if (now - lastReport < TimeSpan.FromSeconds(3)) return;   // doppelte Todespakete
            lastReport = now;
            hits = incoming.Where(h => now - h.At <= Window).ToList();
            incoming.Clear();
        }
        var grouped = hits
            .GroupBy(h => (h.Actor, h.Skill))
            .Select(g => new DeathHit(SourceName(g.Key.Actor), SkillName(g.Key.Skill), g.Sum(h => h.Damage), g.Count(),
                entities.GetPlayerEntity(g.Key.Actor) is not null))
            .OrderByDescending(h => h.Damage)
            .ToList();
        // Das Todes-Paket kommt unmittelbar vor EntityDied und nennt den Täter selbst (auch NPCs ohne Treffer im Fenster)
        string? killedBy = null, killedBySkill = null;
        bool byPlayer = false;
        if (feed.Last is { HasKiller: true } kill && kill.VictimId == entityId && (feed.Clock() - kill.At).Duration() < TimeSpan.FromSeconds(3))
        {
            byPlayer = kill.KillerIsPlayer;
            killedBy = byPlayer
                ? (GameText.ServerName(kill.KillerServerId) is { } server ? $"{kill.KillerName} [{server}]" : kill.KillerName)
                : GameText.NpcName(kill.KillerMobCode) ?? Loc.T("death.npc", kill.KillerMobCode);
            killedBySkill = kill.SkillCode != 0 ? SkillName(kill.SkillCode) : null;
        }
        Died?.Invoke(new DeathReport(now, Window, hits.Sum(h => h.Damage), grouped, killedBy, killedBySkill, byPlayer));
    }

    private bool IsPartyMember(string name) => roster.Count > 0 && roster.Members.Any(m => m.Name == name);

    private string SourceName(int actorId)
    {
        if (entities.GetTargetMob(actorId) is { MobCode: > 0 } mob) return GameText.MobName(mob);
        if (entities.GetPlayerEntity(actorId) is { } player && !player.Name.StartsWith("Player_", StringComparison.Ordinal)) return player.Name;
        return Loc.T("common.unknown");
    }

    private static string SkillName(int skillCode)
    {
        if (skillCode == 0) return Loc.T("death.attack");
        var name = AionDpsMeter.Core.GameData.Services.GameDataProvider.Instance.GetSkillOrDefault(skillCode)?.Name;
        return string.IsNullOrWhiteSpace(name) || name.StartsWith("Unknown", StringComparison.Ordinal) ? Loc.T("death.attack") : name;
    }
}
