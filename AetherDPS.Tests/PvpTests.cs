using System.Text;
using AetherDPS.Engine;
using AionDpsMeter.Services.PacketProcessing.Routing;
using AionDpsMeter.Services.Services.Entity;

namespace AetherDPS.Tests;

/// <summary>Todes-Paket 0x8D04 (Täter, Skill, NPC-Code) und die PvP-Bilanz daraus.</summary>
public sealed class PvpTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "aetherdps-pvp-" + Guid.NewGuid().ToString("N"));

    // Echt aus dem Raumzeit-Riss (18.10.2026): du (8734) stirbst durch NPC 2950012 (Wache) mit Skill 1001080
    private static readonly byte[] KilledByGuard = Convert.FromHexString("1F048D9E4478460F00B8EA01000000000000FC86B401000000000102");

    /// <summary>Spieler-Tod im selben Aufbau, mit Pseudonymen statt echter Namen.</summary>
    private static byte[] PlayerKill(int victim, int skill, int killer, int server, string name, string guild = "")
    {
        var body = new List<byte> { 0x04, 0x8D };
        body.AddRange(Varint(victim));
        body.AddRange(BitConverter.GetBytes(skill));
        body.AddRange(Varint(killer));
        body.AddRange(BitConverter.GetBytes((ushort)server));
        body.Add((byte)Encoding.UTF8.GetByteCount(name));
        body.AddRange(Encoding.UTF8.GetBytes(name));
        body.Add((byte)Encoding.UTF8.GetByteCount(guild));
        body.AddRange(Encoding.UTF8.GetBytes(guild));
        body.AddRange([0, 0, 0, 0, 0, 0, 0, 1, 0]);
        return [.. Varint(body.Count + 1), .. body];
    }

    private static byte[] Varint(int value)
    {
        var bytes = new List<byte>();
        uint v = (uint)value;
        do { byte b = (byte)(v & 0x7F); v >>= 7; bytes.Add((byte)(v != 0 ? b | 0x80 : b)); } while (v != 0);
        return [.. bytes];
    }

    [Fact]
    public void Todes_Paket_nennt_NPC_und_Spieler_als_Taeter()
    {
        var npc = KillFeed.Parse(KilledByGuard, DateTime.Now)!;
        Assert.Equal(8734, npc.VictimId);
        Assert.Equal(1001080, npc.SkillCode);
        Assert.Equal(30008, npc.KillerId);
        Assert.Equal(2950012, npc.KillerMobCode);
        Assert.False(npc.KillerIsPlayer);

        var pvp = KillFeed.Parse(PlayerKill(8734, 13_350_000, 9266, 2317, "Gegner", "Legion"), DateTime.Now)!;
        Assert.True(pvp.KillerIsPlayer);
        Assert.Equal(("Gegner", "Legion", 2317, 9266), (pvp.KillerName, pvp.KillerGuild, pvp.KillerServerId, pvp.KillerId));
        Assert.Equal(13, PvpLog.ClassOf(pvp.SkillCode));   // Assassine
        Assert.Equal(0, PvpLog.ClassOf(1001080));          // NPC-Skill

        Assert.Null(KillFeed.Parse([0x05, 0x04, 0x8D, 0x9E], DateTime.Now));   // abgeschnitten
    }

    [Fact]
    public void Bilanz_je_Gegner_und_Rueckblick_mit_Taeter()
    {
        using var host = new MeterHost(new MeterOptions { DataDir = dir });
        var entities = host.Get<EntityTracker>();
        entities.SetSessionPlayerName(8734, "Testheld", 0, "#1317", isUser: true);
        entities.SetSessionPlayerName(5000, "Opfer", 0, "#2317");
        var dispatch = host.Get<PacketDispatchService>();
        var log = host.Get<PvpLog>();
        DeathReport? report = null;
        host.Get<DeathRecap>().Died += r => report = r;

        dispatch.Observer!(KillFeed.Op, PlayerKill(8734, 13_350_000, 9266, 2317, "Gegner"));
        dispatch.Observer!(KillFeed.Op, PlayerKill(8734, 13_350_000, 9266, 2317, "Gegner"));
        dispatch.Observer!(KillFeed.Op, PlayerKill(9266, 14_080_340, 8734, 1317, "Testheld"));   // 9266 nie erschienen: könnte ein Mob sein, zählt nicht
        dispatch.Observer!(KillFeed.Op, PlayerKill(5000, 14_080_340, 8734, 1317, "Testheld"));   // du tötest „Opfer“
        dispatch.Observer!(KillFeed.Op, KilledByGuard);                                         // NPC: keine PvP-Bilanz

        var gegner = Assert.Single(log.Opponents, o => o.Name == "Gegner");
        Assert.Equal((2, 0, 13, 2317), (gegner.KilledYou, gegner.KilledByYou, gegner.ClassId, gegner.ServerId));
        var opfer = Assert.Single(log.Opponents, o => o.Name == "Opfer");
        Assert.Equal((0, 1, 2317), (opfer.KilledYou, opfer.KilledByYou, opfer.ServerId));
        Assert.Equal(0, log.UnnamedKills);
        Assert.Equal(2, log.Opponents.Count);

        // Neu geladen aus pvp.json
        var again = new PvpLog(Path.Combine(dir, "pvp.json"), host.Get<KillFeed>(), host.Get<SelfIdentity>(), entities, host.Get<ZoneTracker>());
        Assert.Equal(2, again.Opponents.Single(o => o.Name == "Gegner").KilledYou);

        // Todes-Rückblick: Täter aus dem Paket, auch ohne Treffer im Fenster
        entities.RaiseEntityDied(8734);
        Assert.NotNull(report);
        Assert.False(report!.KilledByPlayer);
        Assert.Contains("2950012", report.KilledBy);
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }
}

/// <summary>Währungen aus den Inventar-Paketen 0x5611 (Stand beim Laden) und 0x561B (Änderung).</summary>
public sealed class CurrencyTests
{
    private static byte[] Inventory(ushort op, params (int Id, long Amount)[] items)
    {
        var body = new List<byte> { (byte)(op & 0xFF), (byte)(op >> 8), 0x02, 0x01, 0x00 };
        foreach (var (id, amount) in items)
        {
            body.AddRange([0x06, 0xD0, 0x0E, 0x00, 0x00, 0x1E, 0x00, 0x00]);   // Platz wie im echten Paket
            body.AddRange(BitConverter.GetBytes(id));
            body.AddRange(BitConverter.GetBytes(amount));
            body.AddRange([0x00, 0x01, 0x23, 0x00]);
        }
        return [(byte)(body.Count + 1), .. body];
    }

    [Fact]
    public void Stand_beim_Laden_und_Aenderungen_ergeben_den_Ertrag()
    {
        Assert.Equal([(930_100_001, 36_000L), (930_100_031, 412_908L)],
            Currencies.Parse(Inventory(Currencies.OpInventory, (930_100_001, 36_000), (930_100_031, 412_908))));
        Assert.Empty(Currencies.Parse(Inventory(Currencies.OpUpdate, (12_345_678, 5))));   // kein Währungs-Gegenstand

        using var host = new MeterHost(new MeterOptions { DataDir = Path.Combine(Path.GetTempPath(), "aetherdps-cur-" + Guid.NewGuid().ToString("N")) });
        var dispatch = host.Get<PacketDispatchService>();
        var currencies = host.Get<Currencies>();
        dispatch.Observer!(Currencies.OpInventory, Inventory(Currencies.OpInventory, (930_100_001, 36_000), (930_100_003, 4_161)));
        dispatch.Observer!(Currencies.OpUpdate, Inventory(Currencies.OpUpdate, (930_100_001, 51_000)));
        dispatch.Observer!(Currencies.OpUpdate, Inventory(Currencies.OpUpdate, (930_100_001, 40_000)));   // Kauf
        var kinah = currencies.All.Single(c => c.Id == 930_100_001);
        Assert.Equal((36_000L, 40_000L, 4_000L), (kinah.Start, kinah.Current, kinah.Gained));
        Assert.Equal(0, currencies.All.Single(c => c.Id == 930_100_003).Gained);
        Assert.Equal(930_100_001, currencies.All[0].Id);   // mit Bewegung zuerst
    }
}

/// <summary>Tägliche Aufträge aus der Liste 0x8D1C.</summary>
public sealed class CommissionTests
{
    [Fact]
    public void Auftragsliste_mit_Status_und_Belohnungen()
    {
        var list = Commissions.Parse(AetherDPS.Engine.Testing.SyntheticPackets.CommissionList(1, (1_302_172, 11, Commission.Accepted), (1_302_121, 12, Commission.Done), (1_302_127, 0, Commission.Open)), DateTime.Now)!;
        Assert.Equal(1, list.CompletedToday);
        Assert.Equal(1, list.Accepted);
        Assert.Equal([1_302_172, 1_302_121, 1_302_127], list.Entries.Select(e => e.Id));
        Assert.Equal(Commission.Done, list.Entries[1].Status);
        Assert.Equal(new CommissionReward(930_100_001, 38_000, 25), list.Entries[0].Rewards[1]);
        Assert.Equal(new CommissionReward(531_900_005, 200, 100), list.Entries[2].Rewards[0]);
        Assert.Null(Commissions.Parse([0x05, 0x1C, 0x8D, 0x02, 0x00], DateTime.Now));
    }
}
