using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Nuclear plant meltdowns and volcanic eruptions.
public class DisastersTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player other;

	public DisastersTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		other = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
	}

	// Always rolls the given percentile.
	private class FixedRandom(int roll) : Random {
		public override int Next(int maxValue) => Math.Min(roll, maxValue - 1);
		public override int Next(int minValue, int maxValue) => Math.Min(roll, maxValue - 1);
	}

	private Building BuildingNamed(string name) => gameData.Buildings.Find(b => b.name == name);

	// A bare land square with only bare land around it.
	private Tile OpenLand(int skip = 0) {
		return gameData.map.tiles
			.Where(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0 && !t.IsVolcano()
				&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity() && n.unitsOnTile.Count == 0))
			.Skip(skip)
			.First();
	}

	private City CityOfSize(Player owner, Tile tile, int size) {
		City city = CityInteractions.BuildCity(tile, owner, "Reactorville");
		while (city.residents.Count < size) {
			city.residents.Add(new CityResident { nationality = owner.civilization, city = city, citizenType = city.residents[0].citizenType });
		}
		return city;
	}

	private Tile MakeVolcano(Tile tile) {
		tile.overlayTerrainType = gameData.terrainTypes.Find(t => t.Key == "volcano");
		return tile;
	}

	[Fact]
	public void TheRulesComeFromTheEditor() {
		Assert.Equal(5000, gameData.rules.EruptionPeriod);
		Assert.Equal(10, gameData.rules.MeltdownChancePercent);
		Assert.True(BuildingNamed("Nuclear Plant").canMeltdown);
		Assert.False(BuildingNamed("Coal Plant").canMeltdown);
	}

	[Fact]
	public void APlantMeltsDownOnlyAfterAWholeTurnOfDisorder() {
		City city = CityOfSize(human, OpenLand(), 10);
		city.AddBuilding(BuildingNamed("Nuclear Plant"));

		Assert.False(NuclearMeltdown.CanMeltDown(city));
		NuclearMeltdown.DoTurn(gameData, city, new FixedRandom(0));
		Assert.Equal(10, city.residents.Count);

		// The flag is read before this turn's mood update.
		city.isInCivilDisorder = true;
		city.turnsInCivilDisorder = 1;
		Assert.True(NuclearMeltdown.CanMeltDown(city));
		NuclearMeltdown.DoTurn(gameData, city, new FixedRandom(10));
		Assert.Equal(10, city.residents.Count);

		NuclearMeltdown.DoTurn(gameData, city, new FixedRandom(9));
		Assert.Equal(5, city.residents.Count);
	}

	private sealed class PlantRolls(params int[] rolls) : Random {
		public int Checks { get; private set; }
		public override int Next(int maxValue) => maxValue == 100 ? rolls[Checks++] : 0;
	}

	[Theory]
	[InlineData(9, 1)]
	[InlineData(10, 2)]
	public void EachPlantGetsACheckUntilOneFails(int first, int checks) {
		City city = CityOfSize(human, OpenLand(), 7);
		city.isInCivilDisorder = true;
		city.AddBuilding(BuildingNamed("Nuclear Plant"));
		Building second = BuildingNamed("Barracks");
		second.canMeltdown = true;
		city.AddBuilding(second);
		var random = new PlantRolls(first, 0);
		int before = gameData.nuclearFallout;

		NuclearMeltdown.DoTurn(gameData, city, random);

		Assert.Equal(checks, random.Checks);
		Assert.Equal(4, city.residents.Count);
		Assert.Equal(before + 1, gameData.nuclearFallout);
	}

	[Fact]
	public void AMeltdownKillsHalfThePeopleAndPollutesAround() {
		Tile tile = OpenLand();
		City city = CityOfSize(human, tile, 9);
		city.AddBuilding(BuildingNamed("Nuclear Plant"));
		gameData.SpawnUnit(human, gameData.unitPrototypes.Find(u => u.name == "Infantry"), tile);
		MapUnit guard = human.units.Last();
		int falloutBefore = gameData.nuclearFallout;

		NuclearMeltdown.MeltDown(gameData, city);

		Assert.Equal(5, city.residents.Count);
		Assert.All(tile.GetTilesWithinRankDistance(1).Where(t => t != tile), t => Assert.True(t.HasPollution()));
		Assert.False(tile.HasPollution());
		Assert.Contains(city.GetBuildings(), b => b.building.name == "Nuclear Plant");
		Assert.Contains(guard, gameData.mapUnits);
		Assert.Equal(falloutBefore + 1, gameData.nuclearFallout);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgShowTemporaryPopup);
	}

	[Fact]
	public void TheYearsOfATurnFollowTheTimeScale() {
		Assert.Equal(50, gameData.timeOptions.YearsInTurn(1));
		Assert.Equal(1, gameData.timeOptions.YearsInTurn(gameData.timeOptions.turnLimit));
	}

	[Fact]
	public void AVolcanoWakesBeforeItErupts() {
		Tile volcano = MakeVolcano(OpenLand());

		Volcanoes.DoTurn(gameData, new FixedRandom(0));

		Assert.True(Volcanoes.IsActive(gameData, volcano));
		Volcanoes.ActiveVolcano active = gameData.activeVolcanoes.First(a => a.x == volcano.XCoordinate && a.y == volcano.YCoordinate);
		Assert.Equal(gameData.turn + 1, active.eruptsOnTurn);
		Assert.DoesNotContain(volcano.GetTilesWithinRankDistance(1), t => t.HasPollution());
	}

	[Fact]
	public void AQuietVolcanoStaysQuiet() {
		Tile volcano = MakeVolcano(OpenLand());

		Volcanoes.DoTurn(gameData, new FixedRandom(int.MaxValue));

		Assert.False(Volcanoes.IsActive(gameData, volcano));
	}

	[Fact]
	public void LavaBurnsEverythingInItsWay() {
		Tile volcano = MakeVolcano(OpenLand());
		List<Tile> slopes = Volcanoes.Slopes(volcano);
		Tile cityTile = slopes[0];
		CityOfSize(other, cityTile, 4);
		Tile camp = slopes[3];
		gameData.SpawnUnit(human, gameData.unitPrototypes.Find(u => u.name == "Warrior"), camp);
		MapUnit warrior = human.units.Last();
		Tile road = slopes[5];
		road.overlays.Add(gameData.terrainImprovements.Find(i => i.key == Tile.TileOverlays.ROAD));

		List<Tile> hit = Volcanoes.Erupt(gameData, volcano, new FixedRandom(0));

		Assert.Equal(slopes.Count, hit.Count);
		Assert.Null(cityTile.cityAtTile);
		Assert.DoesNotContain(warrior, gameData.mapUnits);
		Assert.False(road.HasRoad());
		Assert.All(slopes, t => Assert.True(t.HasPollution()));
		Assert.True(volcano.IsVolcano());
		Assert.False(volcano.HasPollution());
	}

	[Fact]
	public void LavaKillsTheCitizenWorkingTheSquare() {
		Tile tile = OpenLand();
		City city = CityOfSize(human, tile, 3);
		CityResident worker = city.residents.First(r => r.tileWorked != Tile.NONE && r.tileWorked != tile);
		// A volcano next to the worked square but out of reach of the city.
		Tile volcano = MakeVolcano(worker.tileWorked.GetTilesWithinRankDistance(1)
			.First(t => t != worker.tileWorked && !t.GetTilesWithinRankDistance(1).Contains(tile)));
		Assert.Contains(worker.tileWorked, Volcanoes.Slopes(volcano));

		Volcanoes.Erupt(gameData, volcano, new FixedRandom(0));

		Assert.Same(city, tile.cityAtTile);
		Assert.Equal(2, city.residents.Count);
		Assert.DoesNotContain(worker, city.residents);
	}

	[Fact]
	public void LavaHitsAtLeastOneSquare() {
		Tile volcano = MakeVolcano(OpenLand());

		List<Tile> hit = Volcanoes.Erupt(gameData, volcano, new FixedRandom(99));

		Tile only = Assert.Single(hit);
		Assert.True(only.HasPollution());
	}

	[Fact]
	public void AnActiveVolcanoEruptsOnItsTurn() {
		Tile volcano = MakeVolcano(OpenLand());
		gameData.activeVolcanoes.Add(new Volcanoes.ActiveVolcano { x = volcano.XCoordinate, y = volcano.YCoordinate, eruptsOnTurn = gameData.turn });

		Volcanoes.DoTurn(gameData, new FixedRandom(int.MaxValue));

		Assert.False(Volcanoes.IsActive(gameData, volcano));
		Assert.Single(Volcanoes.Slopes(volcano), t => t.HasPollution());
	}

	[Fact]
	public void DisastersInTheMakingAreSaved() {
		Tile volcano = MakeVolcano(OpenLand());
		gameData.activeVolcanoes.Add(new Volcanoes.ActiveVolcano { x = volcano.XCoordinate, y = volcano.YCoordinate, eruptsOnTurn = 42 });
		City city = CityOfSize(human, OpenLand(), 3);
		city.turnsInCivilDisorder = 2;

		C7GameData.GameData loaded = SaveGame.FromGameData(gameData).ToGameData(fixture.behaviors);

		Volcanoes.ActiveVolcano active = Assert.Single(loaded.activeVolcanoes);
		Assert.Equal((volcano.XCoordinate, volcano.YCoordinate, 42), (active.x, active.y, active.eruptsOnTurn));
		Assert.Equal(2, loaded.cities.First(c => c.name == city.name && c.location.XCoordinate == city.location.XCoordinate).turnsInCivilDisorder);
	}

	[Fact]
	public void LoadingDisorderPreservesTheRiskBeforeTheNextMoodUpdate() {
		City city = CityOfSize(human, OpenLand(), 4);
		city.AddBuilding(BuildingNamed("Nuclear Plant"));
		city.isInCivilDisorder = true;
		city.turnsInCivilDisorder = 1;

		var loaded = SaveGame.FromGameData(gameData).ToGameData(fixture.behaviors);
		City restored = loaded.cities.Single(c => c.id == city.id);
		Assert.True(NuclearMeltdown.CanMeltDown(restored));
		Assert.Equal(10, loaded.rules.MeltdownChancePercent);
	}
}
