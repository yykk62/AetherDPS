using AetherDPS.Engine;
using AetherDPS.Engine.Capture;

namespace AetherDPS.Tests;

/// <summary>Dauer-Aufnahme der Vorschau: Paket-ABC, freie Marken, Packen und Kürzen alter Mitschnitte.</summary>
public sealed class CaptureToolsTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "aetherdps-capture-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Paket_ABC_setzt_Marken_und_merkt_sich_Runden()
    {
        using var host = new MeterHost(new MeterOptions { DataDir = dir });
        var recorder = host.Get<ResearchRecorder>();
        var abc = host.Get<PacketAbc>();
        Assert.False(abc.Start());   // ohne Aufnahme nicht
        var file = recorder.Start(Path.Combine(dir, "Mitschnitte"), "0.0.0");
        Assert.True(abc.Start());
        Assert.Equal(PacketAbc.Tasks[0], abc.Current);
        Assert.Equal(PacketAbc.Tasks[0], abc.Complete(true));
        Assert.Equal(PacketAbc.Tasks[1], abc.Complete(false));   // übersprungen: kommt in dieser Sitzung nicht wieder
        Assert.Equal(PacketAbc.Tasks[2], abc.Current);
        Assert.Equal(1, recorder.AddMark());
        recorder.Stop();

        var marks = ResearchRecorder.ReadMarks(file).Select(m => (m.Key, m.Result)).ToList();
        Assert.Contains(("abc_" + PacketAbc.Tasks[0], "erledigt"), marks);
        Assert.Contains(("abc_" + PacketAbc.Tasks[1], "übersprungen"), marks);
        Assert.Contains(("f8_1", "marke"), marks);

        // Neue Sitzung: erledigte Aufgabe erst in Runde 2, übersprungene ist wieder offen
        var again = new PacketAbc(new MeterOptions { DataDir = dir }, recorder);
        Assert.Equal(1, again.Count(PacketAbc.Tasks[0]));
        Assert.Equal(PacketAbc.Tasks[1], again.Current);
        Assert.Equal(1, again.Round);
    }

    [Fact]
    public void Alte_Mitschnitte_werden_gepackt_und_bleiben_lesbar()
    {
        Directory.CreateDirectory(dir);
        var old = Path.Combine(dir, "aufnahme_alt.txt");
        CaptureFile.Write(old, [new RawChunk(1_760_000_000_000, "s", [1, 2, 3])]);
        var running = Path.Combine(dir, "aufnahme_jetzt.txt");
        File.WriteAllText(running, "# läuft\n");
        var ancient = Path.Combine(dir, "aufnahme_uralt.txt.gz");
        File.WriteAllBytes(ancient, [0]);
        File.SetLastWriteTime(ancient, DateTime.Now.AddDays(-40));

        CaptureHousekeeping.Tidy(dir, running);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(running));          // laufender Mitschnitt bleibt
        Assert.False(File.Exists(ancient));         // älter als 30 Tage
        var chunk = Assert.Single(CaptureFile.Read(old + ".gz"));
        Assert.Equal(new byte[] { 1, 2, 3 }, chunk.Payload);
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }
}
