using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using QueryCiv3.Biq;
using Xunit;

namespace EngineTests.GameData;

// Terrain some units cross freely, terrain that causes disease, and the
// landmark variants of terrain found in the Conquests scenarios.
public class TerrainRulesTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player us;

	private class FixedRandom(int value) : Random {
		public override int Next(int maxValue) => Math.Min(value, maxValue - 1);
	}

	public TerrainRulesTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		us = game.players.First(p => !p.isHuman && !p.isBarbarians);
		Tile start = us.units[0].location;
		CityInteractions.BuildCity(start, us, "Test City");
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private TerrainType Terrain(string key) => game.terrainTypes.Find(t => t.Key == key);
	private UnitPrototype Unit(string name) => game.unitPrototypes.Find(u => u.name == name);
	private static bool IsFree(Tile t) => Tile.IsTileValid(t) && t.IsLand() && t.unitsOnTile.Count == 0 && !t.HasCity();

	private Tile FreeTile() => game.map.tiles.First(t => IsFree(t) && t.neighbors.Values.Any(IsFree));

	private MapUnit Fortified(Tile tile, string name = "Warrior") {
		MapUnit unit = game.SpawnUnit(us, Unit(name), tile);
		unit.isFortified = true;
		return unit;
	}

	[Theory]
	[InlineData("Keshik", "hills", 1)]
	[InlineData("Keshik", "mountains", 1)]
	[InlineData("Keshik", "jungle", 3)]
	[InlineData("Chasqui Scout", "mountains", 1)]
	[InlineData("Knight", "mountains", 3)]
	public void SomeUnitsIgnoreTheCostOfHillsAndMountains(string name, string terrain, int cost) {
		Tile from = FreeTile();
		var (direction, to) = from.neighbors.First(n => IsFree(n.Value));
		foreach (Tile tile in new[] { from, to }) {
			tile.overlayTerrainType = Terrain(terrain);
			tile.overlays.terrainImprovementByLayer.Clear();
		}
		MapUnit unit = game.SpawnUnit(us, Unit(name), from);
		Assert.Equal(cost, TilePath.GetMovementCost(unit, from, direction, to));
	}

	[Fact]
	public void TheImportReadsWhichTerrainIsIgnored() {
		var prto = new PRTO();
		Assert.Empty(ImportCiv3.ImportIgnoredTerrain(prto));
		int offset = (int)Marshal.OffsetOf<PRTO>(nameof(PRTO.IgnoreMovementCost));
		Span<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref prto, 1));
		bytes[offset + 5] = bytes[offset + 6] = 1;
		Assert.Equal(["hills", "mountains"], ImportCiv3.ImportIgnoredTerrain(prto));
	}

	[Theory]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void RoadTravelUsesTheSameFractionAsImportedMovement(int rate) {
		var save = fixture.saveGame.Clone();
		save.TerrainImprovements = SaveTerrainImprovement.Civ3Improvements(rate).ToList();
		var worker = save.Units.First(u => u.owner == us.id);
		worker.prototype = "Warrior";
		ImportCiv3.ImportMovement(worker, new PRTO { Movement = 1 }, rate - 1, rate);
		var loaded = save.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var unit = loaded.mapUnits.Single(u => u.id == worker.id);
		var from = unit.location;
		var (dir, to) = from.neighbors.First(n => n.Value.IsLand() && !from.HasRiverCrossing(n.Key));
		var road = loaded.terrainImprovements.Single(i => i.key == Tile.TileOverlays.ROAD);
		from.overlays.Add(road);
		to.overlays.Add(road);
		float cost = TilePath.GetMovementCost(unit, from, dir, to);
		Assert.Equal(1f / rate, cost);
		Assert.Equal(cost, unit.movementPoints.remaining, 5);
		unit.movementPoints.onUnitMove(cost);
		Assert.False(unit.movementPoints.canMove);
	}

	[Fact]
	public void ExpensiveFinalStepCannotLeaveNegativeMovement() {
		var unit = new SaveUnit();
		ImportCiv3.ImportMovement(unit, new PRTO { Movement = 1 }, 9, 3);
		Assert.Equal(0, unit.movePointsRemaining);
		Assert.Null(unit.civ3MovementSpent);
	}

	[Theory]
	[InlineData("flood plain", true)]
	[InlineData("jungle", false)]
	[InlineData("marsh", false)]
	public void SanitationCuresFloodPlainsOnly(string terrain, bool cured) {
		Tile tile = FreeTile();
		Tech sanitation = game.techs.Single(t => t.DisablesDiseases);
		Assert.Equal("TECH_Sanitation", sanitation.CivilopediaEntry);
		us.knownTechs.Remove(sanitation.id);
		Assert.False(TropicalDisease.Threatens(us, WithTerrain(tile, "grassland")));
		Assert.True(TropicalDisease.Threatens(us, WithTerrain(tile, terrain)));
		us.knownTechs.Add(sanitation.id);
		Assert.Equal(!cured, TropicalDisease.Threatens(us, tile));
	}

	private Tile WithTerrain(Tile tile, string terrain) {
		tile.overlayTerrainType = Terrain(terrain);
		return tile;
	}

	[Fact]
	public void DiseaseKillsFortifiedUnitsOnly() {
		Tile jungle = WithTerrain(FreeTile(), "jungle");
		MapUnit resting = Fortified(jungle), passing = Fortified(jungle);
		passing.isFortified = false;

		TropicalDisease.StrikeUnits(game, new FixedRandom(50));
		Assert.Contains(resting, game.mapUnits);
		TropicalDisease.StrikeUnits(game, new FixedRandom(49));
		Assert.DoesNotContain(resting, game.mapUnits);
		Assert.Contains(passing, game.mapUnits);
	}

	[Fact]
	public void DiseaseKillsOneCitizenOfACityButNeverTheLast() {
		City city = us.cities[0];
		foreach (Tile tile in city.location.GetTilesWithinRankDistance(2).Where(t => t.IsLand() && t != city.location)) {
			WithTerrain(tile, "marsh");
		}
		while (city.residents.Count < 3) city.AddDefaultCitizen(game);
		Assert.Contains(city.residents, r => r.tileWorked.overlayTerrainType.Key == "marsh");
		int size = city.residents.Count;

		TropicalDisease.StrikeCity(city, new FixedRandom(0));
		Assert.Equal(size - 1, city.residents.Count);

		city.RemoveCitizens(city.residents.Count - 1);
		TropicalDisease.StrikeCity(city, new FixedRandom(0));
		Assert.Single(city.residents);
	}

	[Theory]
	[InlineData(unchecked((int)0xCCCCCCC0), false, false)]
	[InlineData(unchecked((int)0xCCCCCCC2), false, false)]
	[InlineData(unchecked((int)0xCCCCCCC6), true, false)]
	[InlineData(unchecked((int)0xCCCCCCCC), true, true)]
	public void TheImportReadsWhichTerrainCausesDisease(int flags, bool causes, bool cured) {
		TerrainType terrain = TerrainType.ImportFromCiv3(4, new TERR { TerrainFlags = flags, DiseaseStrength = 50 });
		Assert.Equal((causes, cured, causes ? 50 : 0),
			(terrain.causesDisease, terrain.diseaseCuredBySanitation, terrain.diseaseStrength));
	}

	// The Cedars of Lebanon of the Mesopotamia conquest.
	private static readonly TERR Cedars = new() {
		Food = 1, Shields = 2, MovementCost = 2, DefenseBonus = 25,
		LandmarkEnabled = 1, LandmarkFood = 1, LandmarkShields = 3, LandmarkMovementBonus = 1, LandmarkDefensiveBonus = 50,
	};

	[Fact]
	public void LandmarkTerrainOverridesTheOrdinaryValuesAndSurvivesASave() {
		SaveGame save = fixture.saveGame.Clone();
		TerrainType forest = save.TerrainTypes.Find(t => t.Key == "forest");
		forest.landmark = TerrainType.ImportFromCiv3(7, Cedars).landmark;
		Assert.Null(TerrainType.ImportFromCiv3(7, new TERR()).landmark);
		save.TerrainImprovements.Find(i => i.key == Tile.TileOverlays.ROAD).bonusYields["forest" + TerrainType.LandmarkSuffix]
			= new() { [Tile.YieldType.Commerce] = 2 };
		SaveTile saved = save.Map.tiles.First(t => t.overlayTerrain == "forest");
		saved.features.Add("landmark");

		var loaded = SaveGame.FromGameData(save.ToGameData(fixture.behaviors)).Clone().ToGameData(fixture.behaviors);
		Tile tile = loaded.map.tileAt(saved.X, saved.Y);
		TerrainType plain = loaded.terrainTypes.Find(t => t.Key == "forest");
		Assert.True(tile.overlayTerrainType.isLandmark);
		Assert.Same(plain.landmark, tile.overlayTerrainType);
		Assert.True(tile.HasForest());
		Assert.Equal((1, 3, 1, 0.5), (tile.overlayTerrainType.baseFoodProduction, tile.overlayTerrainType.baseShieldProduction,
			tile.MovementCost(), tile.overlayTerrainType.defenseBonus.amount));
		Assert.Equal(1, loaded.map.tiles.Count(t => t.overlayTerrainType.isLandmark));
		TerrainImprovement road = loaded.terrainImprovements.Find(i => i.key == Tile.TileOverlays.ROAD);
		Assert.Equal(2, road.GetYieldBonus(tile.overlayTerrainType, Tile.YieldType.Commerce));
		Assert.Equal(1, road.GetYieldBonus(plain, Tile.YieldType.Commerce));

		tile.ClearTerrainOverlay();
		Assert.False(tile.overlayTerrainType.isLandmark);
	}
}
