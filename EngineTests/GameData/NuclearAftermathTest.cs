using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI.UnitAI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// What a nuclear war leaves behind: pollution to clean up, roads blown away,
// global warming, and an AI that builds nukes and puts them to sea.
public class NuclearAftermathTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player enemy;

	public NuclearAftermathTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		enemy = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		human.EnsureRelationshipExists(enemy);
		enemy.EnsureRelationshipExists(human);
		human.DeclareWarOn(enemy, gameData.turn);
	}

	private UnitPrototype Proto(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private TerrainType Terrain(string key) => gameData.terrainTypes.Find(t => t.Key == key);

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, Proto(unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	// A bare land square with only bare land around it.
	private Tile OpenLand(int skip = 0) {
		return gameData.map.tiles
			.Where(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
				&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity() && n.unitsOnTile.Count == 0))
			.Skip(skip)
			.First();
	}

	private static void SetTerrain(Tile tile, TerrainType baseType, TerrainType overlay) {
		tile.baseTerrainType = baseType;
		tile.overlayTerrainType = overlay;
	}

	private TerrainImprovement Improvement(string key) => gameData.terrainImprovements.Find(i => i.key == key);

	// Always rolls the given percentile.
	private class FixedRandom(int roll) : Random {
		public override int Next(int maxValue) => Math.Min(roll, maxValue - 1);
		public override int Next(int minValue, int maxValue) => Math.Min(roll, maxValue - 1);
	}

	[Fact]
	public void AWorkerClearsDamage() {
		Tile tile = OpenLand();
		MapUnit worker = Spawn(human, "Worker", tile);
		Terraform clearDamage = gameData.Terraforms.Find(t => t.Name == "Clear Damage");
		Assert.False(worker.CanPerformTerraformAction(clearDamage));

		tile.overlays.Add(Improvement(Tile.TileOverlays.POLLUTION));
		Assert.True(worker.CanPerformTerraformAction(clearDamage));

		tile.CleanPollution();
		Assert.False(tile.HasPollution());
	}

	[Fact]
	public void TheBlastBlowsAwayRoadsButNotTheCityStreets() {
		Tile target = OpenLand();
		Tile next = target.GetTilesWithinRankDistance(1).First(t => t != target);
		CityInteractions.BuildCity(target, enemy, "Target");
		target.overlays.Add(Improvement(Tile.TileOverlays.ROAD));
		next.overlays.Add(Improvement(Tile.TileOverlays.ROAD));
		int falloutBefore = gameData.nuclearFallout;

		NuclearStrike.Detonate(gameData, human, target, new FixedRandom(99));

		Assert.False(next.HasRoad());
		Assert.True(target.HasRoad());
		Assert.Equal(falloutBefore + 1, gameData.nuclearFallout);
	}

	[Fact]
	public void TheFalloutIsSaved() {
		gameData.nuclearFallout = 3;

		SaveGame save = SaveGame.FromGameData(gameData);

		Assert.Equal(3, save.NuclearFallout);
		Assert.Equal(3, save.ToGameData(fixture.behaviors).nuclearFallout);
	}

	[Fact]
	public void TheRulesetSaysWhatWarmingDoesToEachTerrain() {
		Assert.Equal("plains", Terrain("grassland").pollutionEffect);
		Assert.Equal("desert", Terrain("plains").pollutionEffect);
		Assert.Equal(TerrainType.RevealBase, Terrain("forest").pollutionEffect);
		Assert.Equal(TerrainType.RevealBase, Terrain("jungle").pollutionEffect);
		Assert.Null(Terrain("tundra").pollutionEffect);
		Assert.Null(Terrain("hills").pollutionEffect);
	}

	[Fact]
	public void WarmingDriesTheLandOut() {
		Random random = new FixedRandom(0);
		Tile forest = OpenLand();
		SetTerrain(forest, Terrain("grassland"), Terrain("forest"));
		GlobalWarming.Warm(gameData, forest, random);
		Assert.Equal("grassland", forest.overlayTerrainType.Key);

		GlobalWarming.Warm(gameData, forest, random);
		Assert.Equal("plains", forest.overlayTerrainType.Key);
		Assert.Equal("plains", forest.baseTerrainType.Key);

		GlobalWarming.Warm(gameData, forest, random);
		Assert.Equal("desert", forest.overlayTerrainType.Key);
		Assert.Null(GlobalWarming.WarmedTerrain(gameData, forest));
	}

	[Fact]
	public void WarmingSparesTundraHillsAndMarshes() {
		Tile tile = OpenLand();
		foreach (string overlay in new[] { "tundra", "hills", "marsh" }) {
			SetTerrain(tile, Terrain("grassland"), Terrain(overlay));
			Assert.Null(GlobalWarming.WarmedTerrain(gameData, tile));
		}
		SetTerrain(tile, Terrain("tundra"), Terrain("tundra"));
		Assert.Null(GlobalWarming.WarmedTerrain(gameData, tile));
	}

	[Fact]
	public void FalloutWarmsTheWorldAndWearsOff() {
		gameData.nuclearFallout = 1;
		Dictionary<Tile, TerrainType> before = gameData.map.tiles.ToDictionary(t => t, t => t.overlayTerrainType);

		// The roll of 0 both warms a square and wears the fallout off.
		GlobalWarming.DoTurn(gameData, new FixedRandom(0));

		Assert.Equal(0, gameData.nuclearFallout);
		MsgTerrainChanged changed = EngineStorage.messagesToUI.OfType<MsgTerrainChanged>().Single();
		Tile warmed = Assert.Single(changed.tiles);
		Assert.NotSame(before[warmed], warmed.overlayTerrainType);
		Assert.Equal(1, gameData.map.tiles.Count(t => before[t] != t.overlayTerrainType));
	}

	[Fact]
	public void WithoutFalloutTheWorldStaysCool() {
		GlobalWarming.DoTurn(gameData, new FixedRandom(0));

		Assert.DoesNotContain(EngineStorage.messagesToUI, m => m is MsgTerrainChanged);
	}

	[Fact]
	public void WartimeArsenalIsCappedAndTacticalMissilesWaitForWar() {
		City city = CityInteractions.BuildCity(OpenLand(), human, "Silo");
		UnitPrototype nuke = Proto("Tactical Nuke");
		UnitPrototype missile = Proto("Cruise Missile");

		Assert.False(ChooseProducible.WantsMissile(human, city, nuke, atWar: false));
		Assert.True(ChooseProducible.WantsMissile(human, city, nuke, atWar: true));
		Assert.True(ChooseProducible.WantsMissile(human, city, missile, atWar: true));

		Spawn(human, "Tactical Nuke", city.location);
		Spawn(human, "ICBM", city.location);
		Assert.False(ChooseProducible.WantsMissile(human, city, nuke, atWar: true));

		for (int i = 0; i < human.cities.Count; i++) {
			Spawn(human, "Cruise Missile", city.location);
		}
		Assert.False(ChooseProducible.WantsMissile(human, city, missile, atWar: true));
	}

	[Fact]
	public void AVisibleNuclearRivalPromptsOnlyOnePeacetimeDeterrent() {
		var city = CityInteractions.BuildCity(OpenLand(), enemy, "Capital");
		var other = CityInteractions.BuildCity(OpenLand(8), enemy, "Factory");
		PlayerRelationship.SignPeaceAfterWar(human, enemy, gameData);
		var missile = Spawn(human, "ICBM", OpenLand());
		enemy.tileKnowledge.activeTiles.Remove(missile.location);
		Assert.False(ChooseProducible.WantsMissile(enemy, city, missile.unitType, atWar: false));
		enemy.tileKnowledge.activeTiles.Add(missile.location);
		Assert.True(ChooseProducible.WantsMissile(enemy, city, missile.unitType, atWar: false));
		other.SetItemBeingProduced(missile.unitType);
		Assert.False(ChooseProducible.WantsMissile(enemy, city, missile.unitType, atWar: false));
	}

	private City CoastalCity() {
		Tile coast = gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0 && t.NeighborsOcean()
			&& t.GetTilesWithinRankDistance(1).Any(n => n.IsWater()));
		return CityInteractions.BuildCity(coast, human, "Port");
	}

	[Fact]
	public void TheAIBuildsASubmarineForATacticalNuke() {
		City port = CoastalCity();
		Assert.False(ChooseProducible.WantsNukeCarrier(human, port, atWar: true));

		Spawn(human, "Tactical Nuke", port.location);
		Assert.True(ChooseProducible.WantsNukeCarrier(human, port, atWar: true));
		Assert.False(ChooseProducible.WantsNukeCarrier(human, port, atWar: false));

		Spawn(human, "Nuclear Submarine", port.location);
		Assert.False(ChooseProducible.WantsNukeCarrier(human, port, atWar: true));
	}

	[Fact]
	public async Task ASubmarineTakesTheNukeAboard() {
		City port = CoastalCity();
		MapUnit nuke = Spawn(human, "Tactical Nuke", port.location);
		MapUnit sub = Spawn(human, "Nuclear Submarine", port.location);

		Assert.IsType<NukeSubAI>(PlayerAI.GetAIForUnit(sub, human));
		C7GameData.UnitAI ai = new NukeSubAI();
		await ai.PlayTurn(human, sub);

		Assert.True(nuke.IsLoadedIn(sub));
	}

	[Fact]
	public async Task ASubmarineWaitsForRetaliationAndFiresOnlyInReach() {
		City port = CoastalCity();
		Tile sea = port.location.GetTilesWithinRankDistance(1).First(t => t.IsWater());
		Tile target = gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& sea.DistanceTo(t) is >= 3 and <= 5
			&& t.GetTilesWithinRankDistance(1).All(n => Tile.IsTileValid(n) && n.OwningPlayer() == null
				&& n.unitsOnTile.Count == 0 && !n.HasCity()));
		City city = CityInteractions.BuildCity(target, enemy, "Target");
		MapUnit sub = Spawn(human, "Nuclear Submarine", sea);
		MapUnit nuke = Spawn(human, "Tactical Nuke", sea);
		nuke.BoardTransport(sub);

		human.tileKnowledge.AddTileToKnown(target, true);
		C7GameData.UnitAI ai = new NukeSubAI();
		await ai.PlayTurn(human, sub);
		Assert.True(nuke.IsLoadedIn(sub));
		Assert.False(human.usedNuclearWeapons);
		enemy.playerRelationships[human.id].launchedNukeThisWar = true;
		sub.OnBeginTurn();
		nuke.OnBeginTurn();
		Assert.True(nuke.CanNukeTile(target));
		Assert.Same(target, MissileAI.NuclearTarget(human, nuke, [enemy]));
		await ai.PlayTurn(human, sub);

		Assert.DoesNotContain(nuke, gameData.mapUnits);
		Assert.True(human.usedNuclearWeapons);
		Assert.Contains(sub, gameData.mapUnits);
	}
}
