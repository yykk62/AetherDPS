using AetherDPS.Engine;

namespace AetherDPS.Tests;

/// <summary>Nur echte Dungeons fließen in Vergleiche und Bestzeiten ein.</summary>
public sealed class RunCategoryTests
{
    private static ArchivedRun Run(string name, int dungeon = 0, int map = 0, bool instance = false) =>
        new("x", DateTime.Now, 60, 40, name, 1000, 10, [], [], dungeon, map, instance);

    [Fact]
    public void Ordnet_Laeufe_ein()
    {
        GameText.Apply("de");
        Assert.Equal(RunKind.Expedition, RunCategory.Of(Run("Krao", dungeon: 600002, map: 600002, instance: true)));   // Erkundung
        Assert.Equal(RunKind.Conquest, RunCategory.Of(Run("Krao", dungeon: 600004, map: 600004, instance: true)));     // Eroberung (schwer)
        Assert.Equal(RunKind.Transcendence, RunCategory.Of(Run("Arkanis", dungeon: 600062, map: 600062, instance: true)));
        Assert.Equal(RunKind.Abyss, RunCategory.Of(Run("Nahma", map: 20)));
        Assert.Equal(RunKind.World, RunCategory.Of(Run("Henker Nemok", map: 1010)));
        Assert.Equal(RunKind.Instance, RunCategory.Of(Run("Quest", map: 650001, instance: true)));
        // alte Läufe ohne Ids: über den Dungeon-Namen, sonst unbekannt
        Assert.Equal(RunKind.Expedition, RunCategory.Of(Run(GameText.DungeonName(600002)!)));
        Assert.Equal(RunKind.Unknown, RunCategory.Of(Run("Henker Nemok")));
        Assert.False(RunCategory.IsComparable(Run("Henker Nemok", map: 1010)));
        // Testläufe 18.10.2026: Draupnir-Herausforderung, täglicher Dungeon, Albtraum
        Assert.Equal(RunKind.Expedition, RunCategory.Of(Run("Draupnir", dungeon: 600031, map: 600031, instance: true)));
        Assert.Equal(RunKind.Conquest, RunCategory.Of(Run("Draupnir", dungeon: 600032, map: 600032, instance: true)));
        Assert.Equal(RunKind.Daily, RunCategory.Of(Run("Bio", dungeon: 900001, map: 900001, instance: true)));
        Assert.Equal("Daeva-Bioforschungsbasis", GameText.DungeonName(900001));
        Assert.Equal(RunKind.Nightmare, RunCategory.Of(Run("Albtraum", dungeon: 200003, map: 200003, instance: true)));
        Assert.Equal(RunKind.Nightmare, RunCategory.Of(Run("Torwächter Pinopi", map: 200003)));   // von 0.9.105 als Welt abgelegt
        Assert.True(GameText.IsInstanceMap(200003) && GameText.IsInstanceMap(900001) && !GameText.IsInstanceMap(1010));
        // Raumzeit-Riss (18.10.2026): eigene kurze Instanzen, eigene Kategorie, nicht vergleichbar
        Assert.True(GameText.IsInstanceMap(320016) && GameText.IsInstanceMap(142005) && GameText.IsRiftMap(320005) && !GameText.IsInstanceMap(1110));
        Assert.Equal(RunKind.Rift, RunCategory.Of(Run("Raumzeit-Riss", dungeon: 320016, map: 320016, instance: true)));
        Assert.False(RunCategory.IsComparable(RunKind.Rift));
        Assert.Equal(RunKind.Rift, RunCategory.OfMap(320015, inInstance: true));
        Assert.Equal(RunKind.World, RunCategory.OfMap(1110, inInstance: false));
        Assert.True(RunCategory.IsComparable(Run("Nahma", map: 20)));
    }
}
