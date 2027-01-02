using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class CityPollutionTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;

	public CityPollutionTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
	}

	// Always rolls the given percentile.
	private class FixedRandom(int roll) : Random {
		public override int Next(int maxValue) => Math.Min(roll, maxValue - 1);
		public override int Next(int minValue, int maxValue) => Math.Min(roll, maxValue - 1);
	}

	private Building BuildingNamed(string name) => gameData.Buildings.Find(b => b.name == name);

	private City CityOfSize(int size) {
		Tile tile = gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity()));
		City city = CityInteractions.BuildCity(tile, human, "Smogville");
		while (city.residents.Count < size) {
			city.residents.Add(new CityResident { nationality = human.civilization, city = city, citizenType = city.residents[0].citizenType });
		}
		return city;
	}

	[Fact]
	public void PollutionNeverFallsOnTheCityWhenEveryOtherTileIsDirty() {
		City city = CityOfSize(5);
		city.AddBuilding(BuildingNamed("Factory"));
		foreach (Tile tile in city.location.GetTilesWithinRankDistance(gameData.rules.MaxRankOfWorkableTiles)
			.Where(t => Tile.IsTileValid(t) && t != city.location && t.IsLand()))
			tile.Pollute();

		CityPollution.DoTurn(city, gameData, new FixedRandom(0));

		Assert.False(city.location.HasPollution());
	}


	[Fact]
	public void TheRulesetSaysWhichBuildingsPollute() {
		Assert.Equal(2, BuildingNamed("Factory").pollution);
		Assert.Equal(4, BuildingNamed("Iron Works").pollution);
		Assert.Equal(1, BuildingNamed("Research Lab").pollution);
		Assert.True(BuildingNamed("Mass Transit System").removesPopulationPollution);
		Assert.True(BuildingNamed("Recycling Center").reducesBuildingPollution);
	}

	[Fact]
	public void EachCitizenAboveTwelvePollutes() {
		City city = CityOfSize(12);
		Assert.Equal(0, CityPollution.Points(city, gameData.rules));

		city = CityOfSize(15);
		Assert.Equal(3, CityPollution.Points(city, gameData.rules));

		city.AddBuilding(BuildingNamed("Mass Transit System"));
		Assert.Equal(1, CityPollution.Points(city, gameData.rules));
	}

	[Fact]
	public void FactoriesPolluteUntilTheWasteIsRecycled() {
		City city = CityOfSize(5);
		city.AddBuilding(BuildingNamed("Factory"));
		city.AddBuilding(BuildingNamed("Coal Plant"));
		Assert.Equal(4, CityPollution.Points(city, gameData.rules));
		Assert.Equal(4, CityPollution.Chance(city, gameData.rules));

		city.AddBuilding(BuildingNamed("Recycling Center"));
		Assert.Equal(1, CityPollution.Points(city, gameData.rules));
	}

	[Fact]
	public void ACelebratingCityPollutesAsMuchAsAnyOther() {
		City city = CityOfSize(16);
		city.celebratingWeLoveTheKingDay = true;

		Assert.Equal(4, CityPollution.Points(city, gameData.rules));
	}

	[Fact]
	public void APollutingCityPollutesASquareAroundIt() {
		City city = CityOfSize(5);
		city.AddBuilding(BuildingNamed("Factory"));
		int before = gameData.map.tiles.Count(t => t.HasPollution());

		CityPollution.DoTurn(city, gameData, new FixedRandom(0));

		List<Tile> polluted = city.location.GetTilesWithinRankDistance(gameData.rules.MaxRankOfWorkableTiles)
			.Where(t => t.HasPollution()).ToList();
		Assert.Single(polluted);
		Assert.Equal(before + 1, gameData.map.tiles.Count(t => t.HasPollution()));
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgShowTemporaryPopup);
	}

	[Fact]
	public void ACleanCityPollutesNothing() {
		City city = CityOfSize(5);
		int before = gameData.map.tiles.Count(t => t.HasPollution());

		CityPollution.DoTurn(city, gameData, new FixedRandom(0));

		Assert.Equal(before, gameData.map.tiles.Count(t => t.HasPollution()));
	}

	[Fact]
	public void CityPollutionWarmsTheWorld() {
		City city = CityOfSize(5);
		Dictionary<Tile, TerrainType> before = gameData.map.tiles.ToDictionary(t => t, t => t.overlayTerrainType);
		GlobalWarming.DoTurn(gameData, new FixedRandom(0));
		Assert.Equal(0, gameData.map.tiles.Count(t => before[t] != t.overlayTerrainType));

		city.AddBuilding(BuildingNamed("Factory"));
		GlobalWarming.DoTurn(gameData, new FixedRandom(0));

		// Each of the factory's two triangles warms a square.
		Assert.Equal(2, gameData.map.tiles.Count(t => before[t] != t.overlayTerrainType));
	}
}
