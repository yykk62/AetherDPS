using AetherDPS.Engine;
using AetherDPS.Engine.Radar;
using AetherDPS.Engine.Testing;

namespace AetherDPS.Tests;

/// <summary>Bot-Radar: Pakete lesen, Bots in der Demo-Szene erkennen, Menschen in Ruhe lassen.</summary>
public sealed class BotRadarTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), $"a2m-radar-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Bewegung_aus_echtem_Paket_wird_gelesen()
    {
        // 0x371C aus einer EU-Aufnahme (nur Einheit und Position, kein Name)
        var move = RadarPackets.ParseMove(0x371C, Convert.FromHexString("1A1C37A2010503F124D64775C237C73CA14946CA33CA33"));
        Assert.NotNull(move);
        Assert.Equal(162, move.Value.Entity);
        Assert.Equal(109641.9, move.Value.X, 0.1);
        Assert.Equal(-47042.5, move.Value.Y, 0.1);
        Assert.Equal(RadarMove.Move, move.Value.Kind);

        var stop = RadarPackets.ParseMove(0x371A, Convert.FromHexString("181A37A20100006D37E04753503CC7002C4C46FCDB"));
        Assert.Equal(RadarMove.Stop, stop!.Value.Kind);
        Assert.Null(RadarPackets.ParseMove(0x371D, Convert.FromHexString("111D37A2012F03367413252E252E")));
    }

    [Fact]
    public void Skill_aus_echtem_Paket_wird_gelesen()
    {
        var skill = RadarPackets.ParseSkill(Convert.FromHexString("190238B8760039B921000200B876F0798743904E0100"));
        Assert.NotNull(skill);
        Assert.Equal(15160, skill.Value.Entity);
    }

    [Fact]
    public void Demo_Bots_werden_erkannt_Menschen_nicht()
    {
        Loc.Load("de");
        using var host = new MeterHost(new MeterOptions { DataDir = dir });
        foreach (var (ms, packet) in RadarDemo.Scene(1_800_000_000_000, TimeSpan.FromMinutes(80)))
            host.Feed(packet, ms);
        var radar = host.Get<BotRadar>();
        var list = radar.Snapshot();

        foreach (var name in RadarDemo.BotNames)
        {
            var bot = Assert.Single(list, e => e.Name == name);
            Assert.True(bot.Verdict.Level >= BotLevel.Suspicious, $"{name}: {bot.Verdict.Score} {bot.Verdict.Level}");
            Assert.True(bot.Verdict.Signals.Single(s => s.Key == "look").Strength > 0);
        }
        foreach (var name in RadarDemo.HumanNames)
        {
            var human = Assert.Single(list, e => e.Name == name);
            Assert.True(human.Verdict.Level <= BotLevel.Normal, $"{name}: {human.Verdict.Score} {human.Verdict.Level}");
        }
        Assert.Equal(RadarDemo.BotNames.ToHashSet(), list.Take(3).Select(e => e.Name).ToHashSet());

        // Gruppe: die Bots halten an denselben festen Punkten und finden sich gegenseitig
        foreach (var name in RadarDemo.BotNames)
        {
            var bot = list.Single(e => e.Name == name);
            Assert.Equal(RadarDemo.BotNames.Where(n => n != name).ToHashSet(), bot.Partners.ToHashSet());
            Assert.True(bot.Verdict.Signals.Single(s => s.Key == "group").Strength >= 0.5);
            Assert.True(bot.IsBotGroup);
        }
        // Freunde laufen zusammen: Hinweis ja, Verdacht nein
        foreach (var name in RadarDemo.FriendNames)
        {
            var friend = list.Single(e => e.Name == name);
            Assert.Equal(RadarDemo.FriendNames.Where(n => n != name), friend.Partners);
            var group = friend.Verdict.Signals.Single(s => s.Key == "group");
            Assert.Equal(0, group.Points);
            Assert.False(friend.IsBotGroup);
            Assert.True(friend.Verdict.Level <= BotLevel.Normal, $"{name}: {friend.Verdict.Score} {friend.Verdict.Level}");
        }

        // Minuten je Tag landen im Datenordner, Wege nicht
        radar.Flush();
        var json = File.ReadAllText(Path.Combine(dir, "radar.json"));
        Assert.Contains(RadarDemo.BotNames[0], json);
        Assert.DoesNotContain("Points", json);
    }

    [Fact]
    public void Gleicher_Name_mit_und_ohne_Server_ist_ein_Spieler()
    {
        // live gesehen: derselbe Charakter kam einmal ohne lesbaren Server, später mit – das waren keine zwei Spieler
        Loc.Load("de");
        using var host = new MeterHost(new MeterOptions { DataDir = dir });
        var look = new byte[300];
        new Random(5).NextBytes(look);
        host.Feed(SyntheticPackets.Heartbeat(), 1_000);
        host.Feed(SyntheticPackets.PlayerSpawn(9301, "Valerian", 0, 110_000, -48_000, look), 2_000);
        host.Feed(SyntheticPackets.Move(0x371C, 9301, 110_500, -48_000), 3_000);
        host.Feed(SyntheticPackets.MapLoad(1010, 2), 300_000);
        host.Feed(SyntheticPackets.PlayerSpawn(9455, "Valerian", RadarDemo.Server, 111_000, -48_000, look), 301_000);
        host.Feed(SyntheticPackets.Move(0x371C, 9455, 111_500, -48_000), 302_000);

        var list = host.Get<BotRadar>().Snapshot();
        var only = Assert.Single(list);
        Assert.NotEqual("", only.Server);
        Assert.Equal(0, only.Verdict.Signals.Single(s => s.Key == "look").Points);   // nicht „sieht aus wie“ sich selbst
    }

    [Fact]
    public void Dauer_Sprinten_in_der_Stadt_ist_keine_feste_Skill_Folge()
    {
        // Nutzer: in der Stadt sprintet man mit Shift und Flügeln (V) im Wechsel – das sind Skill-Pakete ohne Schaden
        Loc.Load("de");
        using var host = new MeterHost(new MeterOptions { DataDir = dir });
        var look = new byte[300];
        host.Feed(SyntheticPackets.Heartbeat(), 1_000);
        host.Feed(SyntheticPackets.PlayerSpawn(9501, "Valerian", 0, 110_000, -48_000, look), 2_000);
        for (int i = 0; i < 200; i++)
            host.Feed(SyntheticPackets.SkillUse(9501, i % 2 == 0 ? 3000020 : 3000024), 3_000 + i * 900L);
        var player = Assert.Single(host.Get<BotRadar>().Snapshot());
        var rhythm = player.Verdict.Signals.Single(s => s.Key == "rhythm");
        Assert.Equal(0, rhythm.Points);
        Assert.Equal(0, player.Skills);
    }

    [Fact]
    public void Pausiert_sammelt_das_Radar_nichts()
    {
        using var host = new MeterHost(new MeterOptions { DataDir = dir });
        var radar = host.Get<BotRadar>();
        radar.Enabled = false;
        foreach (var (ms, packet) in RadarDemo.Scene(1_800_000_000_000, TimeSpan.FromMinutes(5)))
            host.Feed(packet, ms);
        Assert.Empty(radar.Snapshot());
    }

    [Theory]
    [InlineData("Xkqvtrz", true)]
    [InlineData("asdfgh", true)]
    [InlineData("Qwdfgh", true)]
    [InlineData("bk7rt2", true)]
    [InlineData("Lunaria", false)]
    [InlineData("Kaelthorn", false)]
    [InlineData("Mirabel", false)]
    [InlineData("Theodric", false)]
    [InlineData("Seraphina", false)]
    [InlineData("다에바", false)]
    public void Zufallsnamen_werden_erkannt(string name, bool random) =>
        Assert.Equal(random, BotScore.NameRandomness(name) >= 0.5);
}
