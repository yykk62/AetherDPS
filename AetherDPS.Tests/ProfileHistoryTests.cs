using AetherDPS.Engine.Community;

namespace AetherDPS.Tests;

/// <summary>Verlauf des eigenen Charakters: Punkte, Zusammenfassen gleicher Werte, Tageshöchststände, Speichern.</summary>
public sealed class ProfileHistoryTests : IDisposable
{
    private readonly string file = Path.Combine(Path.GetTempPath(), "aetherdps-verlauf-" + Guid.NewGuid().ToString("N") + ".json");

    private static ArmoryProfile Profile(int cp, int il) =>
        new("Testheld", "Hogalum", 1317, "Waldläufer", 45, il, cp, "Elyos", [new ArmoryItem("MainHand", "Bogen", "Epic", 5, null)], [], DateTime.Now);

    [Fact]
    public void Haelt_Punkte_fest_und_fasst_gleiche_zusammen()
    {
        var history = new ProfileHistory(file);
        var t = new DateTime(2026, 10, 1, 12, 0, 0);
        history.Add(Profile(70_000, 1_300), t);
        history.Add(Profile(70_000, 1_300), t.AddMinutes(20));   // gleiche Werte, gleiche Stunde → kein neuer Punkt
        history.Add(Profile(70_500, 1_305), t.AddHours(4));
        history.Add(Profile(70_500, 1_305), t.AddHours(8));      // gleiche Werte, aber später → neuer Punkt
        var points = history.Points("testheld", 1317);
        Assert.Equal(3, points.Count);
        Assert.Equal(70_500, points[^1].CombatPower);
        Assert.Equal("MainHand", Assert.Single(history.Latest("Testheld", 1317)!.Gear).Slot);

        var reloaded = new ProfileHistory(file);   // aus der Datei
        Assert.Equal(3, reloaded.Points("Testheld", 1317).Count);
        Assert.Empty(reloaded.Points("Testheld", 2317));
    }

    [Fact]
    public void Tageshoechststand_zaehlt_und_niedrigere_Werte_bleiben_nur_als_Punkt()
    {
        var history = new ProfileHistory(file);
        var t = new DateTime(2026, 10, 18, 6, 0, 0);
        history.Add(Profile(74_759, 1_367), t);
        history.Add(Profile(77_390, 992), t.AddHours(10));        // NCSOFT-Ausreißer am selben Tag
        Assert.Equal(992, history.Points("Testheld", 1317)[^1].ItemLevel);   // gemerkt …
        var day = Assert.Single(history.Days("Testheld", 1317));
        Assert.Equal((77_390, 1_367), (day.CombatPower, day.ItemLevel));      // … aber der Höchststand bleibt
        Assert.Equal(1_367, history.Latest("Testheld", 1317)!.ItemLevel);

        // Am nächsten Tag nur Ausreißer: der Vortag gilt weiter, ein echter höherer Wert zählt sofort
        history.Add(Profile(77_390, 990), t.AddDays(1));
        Assert.Equal(1_367, history.Days("Testheld", 1317)[^1].ItemLevel);
        history.Add(Profile(77_500, 1_380), t.AddDays(1).AddHours(4));
        Assert.Equal(1_380, history.Days("Testheld", 1317)[^1].ItemLevel);
        Assert.Equal(2, history.Days("Testheld", 1317).Count);

        // Echter Rückgang (Kampfkraft sinkt mit) zählt am neuen Tag
        history.Add(Profile(60_000, 1_100), t.AddDays(2));
        Assert.Equal(1_100, history.Latest("Testheld", 1317)!.ItemLevel);
    }

    [Fact]
    public void Laden_setzt_den_Tageshoechststand_in_den_letzten_Stand()
    {
        // 17.10.2026: NCSOFT lieferte 953 statt 1359 bei gleicher Kampfkraft; ältere Versionen trugen das in Latest ein
        File.WriteAllText(file, """
            {"Characters":{"1317|testheld":{"Points":[
              {"At":"2026-10-17T18:09:00","CombatPower":74363,"ItemLevel":1359},
              {"At":"2026-10-17T22:10:00","CombatPower":74363,"ItemLevel":953}],
             "Latest":{"Name":"Testheld","Server":"Hogalum","ClassName":"Waldläufer","ClassId":14,"Portrait":null,
              "CombatPower":74363,"ItemLevel":953,"AverageEnchant":6.4,"Gear":[],"At":"2026-10-17T22:10:00"}}}}
            """);
        var reloaded = new ProfileHistory(file);
        Assert.Equal(1_359, reloaded.Latest("Testheld", 1317)!.ItemLevel);
        Assert.Equal(1_359, Assert.Single(reloaded.Days("Testheld", 1317)).ItemLevel);
    }

    public void Dispose()
    {
        try { File.Delete(file); } catch (IOException) { }
    }
}
