using AetherDPS.Engine;
using AetherDPS.Engine.Replay;
using AetherDPS.Engine.Testing;

namespace AetherDPS.Tests;

/// <summary>Boss-Replay: Versuche finden, Wipe auswerten (Stagger, Todesursache), Speichern und Laden.</summary>
public sealed class ReplayTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), $"a2m-replay-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Demo_hat_einen_Wipe_und_einen_Kill()
    {
        Loc.Load("de");
        var r = ReplayDemo.Build();
        Assert.Equal(2, r.Attempts.Count);
        Assert.False(r.Attempts[0].Kill);
        Assert.True(r.Attempts[1].Kill);
        Assert.All(r.Attempts, a => Assert.Equal(ReplayDemo.Boss, a.Boss));
    }

    [Fact]
    public void Wipe_zeigt_verfehlten_Stagger_und_die_toedliche_Faehigkeit()
    {
        Loc.Load("de");
        var r = ReplayDemo.Build();
        var an = ReplayAnalysis.Analyze(r, r.Attempts[0]);

        Assert.Contains(an.Staggers, s => !s.Broken && s.Left > 0);
        Assert.Equal(ReplayDemo.Crew.Length, an.Deaths.Select(d => d.Player).Distinct().Count());
        // Der Wipe: fast alle sterben an derselben Fähigkeit, und die heißt nach ihrem Verhalten „Wipe-Mechanik“
        var killer = an.Deaths.GroupBy(d => d.Label).OrderByDescending(g => g.Count()).First();
        Assert.True(killer.Count() >= ReplayDemo.Crew.Length - 1);
        Assert.Equal(Loc.T("replay.skill_wipe"), killer.Key);
        Assert.Contains(an.Aoes, a => a.Targets.Count >= 2);
        Assert.True(an.BossHpEndPercent > 0);
    }

    [Fact]
    public void Wipe_Mechanik_nach_verfehltem_Stagger_mit_Wirken_Einschlag_und_Toten()
    {
        Loc.Load("de");
        var r = ReplayDemo.Build();
        var an = ReplayAnalysis.Analyze(r, r.Attempts[0]);
        var wipe = an.Wipe;
        Assert.NotNull(wipe);
        Assert.Equal(AbilityKind.Wipe, wipe!.Kind);
        Assert.True(wipe.CastMs < wipe.Ms, "gewirkt vor dem Einschlag");
        Assert.Equal(ReplayDemo.Crew.Length - 1, wipe.Dead.Count);   // einer war schon vorher tot
        Assert.True(wipe.Radius >= 1_500);
        Assert.Equal(AbilityKind.Wipe, an.Abilities[0].Kind);   // Wipe zuerst
        // Flächen heißen „Flächenangriff 1, 2“, keine Buchstaben
        Assert.Contains(an.Abilities, ab => ab.Kind == AbilityKind.Area && ab.Name == Loc.T("replay.skill_area", 1));
        // im Kill kommt keine Wipe-Mechanik
        Assert.Null(ReplayAnalysis.Analyze(r, r.Attempts[1]).Wipe);
    }

    [Fact]
    public void Boss_ist_ab_Kampfbeginn_da_auch_wenn_er_noch_steht()
    {
        var r = ReplayDemo.Build();
        var a = r.Attempts[0];
        Assert.DoesNotContain(r.Positions, p => p.Actor == ReplayDemo.Boss && p.Ms < a.StartMs + 10_000);
        var at = ReplayAnalysis.BossAt(r, a, a.StartMs);
        Assert.NotNull(at);
        Assert.False(at!.Value.Guessed);   // dort, wo er später losläuft
        var first = r.Positions.First(p => p.Actor == ReplayDemo.Boss && p.Ms >= a.StartMs);
        Assert.Equal(first.X, at.Value.X);
    }

    [Fact]
    public void Wer_still_steht_bleibt_an_seiner_Stelle()
    {
        var r = new FightReplay();
        r.Actors.Add(new ReplayActor(1, "Caster", true, false, 15, 0, false, 0));
        r.Positions.Add(new ReplayPos(10_000, 1, 500, 700));   // läuft einmal hin, dann 50 s still
        var a = new ReplayAttempt(1, 5_000, 70_000, false, 99, "Boss");
        Assert.Null(r.PositionAt(1, 40_000));                 // die rohe Position ist nach 15 s „zu alt“
        Assert.Equal((500f, 700f), ReplayAnalysis.PlayerAt(r, a, 1, 40_000));
        Assert.Equal((500f, 700f), ReplayAnalysis.PlayerAt(r, a, 1, 6_000));   // vor der ersten Meldung: dort, wo er auftaucht
    }

    [Fact]
    public void Laufende_Aufnahme_wird_zwischengespeichert_und_am_Ende_vollstaendig()
    {
        Loc.Load("de");
        using var host = new MeterHost(new MeterOptions { DataDir = dir });
        host.Mode.Activate();
        var recorder = host.Get<ReplayRecorder>();
        recorder.Always = true;
        const int boss = 7001, ruthilis = 2300708, player = 101;
        var look = new byte[8];
        host.Feed(SyntheticPackets.Heartbeat(), 1_000);
        host.Feed(SyntheticPackets.PlayerSpawn(player, "Valerian", 0, 1_000, 1_000, look), 1_100);
        host.Feed(SyntheticPackets.MobInfo(boss, ruthilis, 4_000_000), 1_200);
        long hp = 4_000_000;
        for (long t = 2_000; t < 130_000; t += 500)
        {
            host.Feed(SyntheticPackets.Damage(boss, player, 11000001, 9_000), t);
            host.Feed(SyntheticPackets.RemainHp(boss, hp -= 9_000), t + 10);
        }
        var folder = ReplayRecorder.Folder(new MeterOptions { DataDir = dir });
        // Zwischenstand schreibt ein Hintergrund-Thread
        for (int i = 0; i < 50 && !(Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.json").Any()); i++) Thread.Sleep(100);
        var file = Assert.Single(Directory.EnumerateFiles(folder, "*.json"));
        var partial = FightReplay.Load(file)!;
        Assert.NotEmpty(partial.Attempts);
        Assert.True(partial.LengthMs < 128_000);

        recorder.Finish(save: true);   // z. B. Meter im Dungeon beendet
        var done = FightReplay.Load(Assert.Single(Directory.EnumerateFiles(folder, "*.json")))!;
        Assert.True(done.LengthMs >= 127_000, $"{done.LengthMs}");
        Assert.True(done.Hits.Count > partial.Hits.Count);
    }

    [Fact]
    public void Kill_ohne_Tode_und_mit_Schaden_aller()
    {
        Loc.Load("de");
        var r = ReplayDemo.Build();
        var an = ReplayAnalysis.Analyze(r, r.Attempts[1]);
        Assert.Empty(an.Deaths);
        Assert.Equal(ReplayDemo.Crew.Length, an.Players.Count);
        Assert.All(an.Players, p => Assert.True(p.Dealt > 0));
    }

    [Fact]
    public void Speichern_und_Laden_behaelt_alles()
    {
        var r = ReplayDemo.Build();
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "x.json");
        r.Save(path);
        var back = FightReplay.Load(path);
        Assert.NotNull(back);
        Assert.Equal(r.Positions.Count, back!.Positions.Count);
        Assert.Equal(r.Hits.Count, back.Hits.Count);
        Assert.Equal(r.Attempts.Count, back.Attempts.Count);
        Assert.Equal(r.Actors.Single(a => a.IsUser).Name, back.Actors.Single(a => a.IsUser).Name);
    }

    /// <summary>
    /// Läufer (wie in Draupnir: aktiviert die Teleporter, kommt erst kurz vor dem Kill): Trash unterwegs ist keine
    /// Boss-Fähigkeit, die DPS zählen ab Ankunft, die Zeit unterwegs ist markiert, und ein Stagger, der beim Kill noch
    /// läuft, ist nicht verfehlt.
    /// </summary>
    [Fact]
    public void Laeufer_kommt_spaeter_und_Trash_unterwegs_zaehlt_nicht()
    {
        Loc.Load("de");
        const int me = 1, mate = 2, boss = 50, trash = 60;
        var r = new FightReplay();
        r.Actors.Add(new ReplayActor(me, "Ich", true, true, 14, 0, false, 0));
        r.Actors.Add(new ReplayActor(mate, "Tank", true, false, 11, 0, false, 0));
        r.Actors.Add(new ReplayActor(boss, "Boss", false, false, 0, 2300401, true, 1_000_000));
        r.Actors.Add(new ReplayActor(trash, "Sniper", false, false, 0, 2300415, false, 50_000));
        r.Positions.Add(new ReplayPos(0, boss, 0, 0));
        r.Positions.Add(new ReplayPos(0, mate, 500, 0));
        // ich bin 200 m weg und laufe bei 30 s zum Boss
        for (int ms = 0; ms <= 30_000; ms += 2_000) r.Positions.Add(new ReplayPos(ms, me, 20_000 - ms * 0.6f, 0));
        r.Positions.Add(new ReplayPos(31_000, me, 800, 0));
        for (int ms = 0; ms <= 40_000; ms += 1_000)
        {
            r.Hits.Add(new ReplayHit(ms, mate, boss, 11000001, 10_000));
            r.Positions.Add(new ReplayPos(ms, mate, 500, 0));
        }
        for (int ms = 23_000; ms <= 40_000; ms += 1_000) r.Hits.Add(new ReplayHit(ms, me, boss, 14000001, 10_000));
        r.Hits.Add(new ReplayHit(10_000, trash, me, 77, 6_000));   // Trash unterwegs, 190 m vom Boss
        r.Hits.Add(new ReplayHit(35_000, boss, mate, 88, 2_000));
        // erster Stagger gebrochen, der zweite läuft noch, als der Boss stirbt
        r.Stagger.Add(new ReplayStagger(1_000, boss, 100, 100, 3, false));
        r.Stagger.Add(new ReplayStagger(8_000, boss, 100, 0, 0, true));
        r.Stagger.Add(new ReplayStagger(36_000, boss, 100, 100, 3, false));
        r.Stagger.Add(new ReplayStagger(39_000, boss, 100, 90, 2, false));
        r.Deaths.Add(new ReplayDeath(40_000, boss));
        var a = new ReplayAttempt(1, 0, 40_000, true, boss, "Boss");
        r.Attempts.Add(a);

        var an = ReplayAnalysis.Analyze(r, a);
        var mine = an.Players.Single(p => p.Player == me);
        Assert.True(mine.Late);
        Assert.InRange(mine.JoinedMs, 20_000, 32_000);           // ab 70 m in Sicht
        Assert.Equal(0, mine.Taken);                                   // Trash zählt nicht
        Assert.DoesNotContain(an.BossSkills, k => k.Skill == 77);
        Assert.InRange(mine.Dps, 8_000, 12_000);                       // ab Ankunft, nicht über 40 s verdünnt
        Assert.False(an.Players.Single(p => p.Player == mate).Late);
        Assert.NotEmpty(an.Away);
        Assert.True(an.Away[0].StartMs <= 2_000 && an.Away[0].EndMs >= 20_000);
        var last = an.Staggers[^1];
        Assert.True(last.EndedByKill);
        Assert.False(last.Failed);
        Assert.DoesNotContain(ReplayAnalysis.Abilities(r, "Boss").Values, ab => ab.Kind == AbilityKind.Wipe);
    }
}
