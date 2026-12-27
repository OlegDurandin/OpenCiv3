using System;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Deposits that run out, riots and barbarian uprisings.
public class WorldEventsTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player human;

	public WorldEventsTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
	}

	private class FixedRandom(int roll) : Random {
		public override int Next(int maxValue) => Math.Min(roll, maxValue - 1);
	}

	private City NewCity(int skip = 0, int size = 1) {
		Tile tile = gameData.map.tiles.Where(t => t.IsLand() && !t.HasCity() && !t.HasBarbarianCamp()
			&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && !n.HasCity() && n.unitsOnTile.Count == 0)).Skip(skip).First();
		City city = CityInteractions.BuildCity(tile, human, "Testville" + human.cities.Count);
		while (city.residents.Count < size) {
			city.residents.Add(new CityResident { nationality = human.civilization, city = city, citizenType = city.residents[0].citizenType });
		}
		return city;
	}

	private Building BuildingNamed(string name) => gameData.Buildings.Find(b => b.name == name);

	private static string[] Popups() => EngineStorage.messagesToUI.OfType<MsgShowTemporaryPopup>().Select(m => m.message).ToArray();

	// Iron next to a city, inside its borders.
	private (Tile tile, Resource iron) IronNearCity() {
		City city = NewCity();
		Resource iron = gameData.Resources.Find(r => r.Key == "Iron");
		Tile tile = city.location.neighbors.Values.First(t => t.IsLand() && t.OwningPlayer() == human);
		foreach (Tile t in gameData.map.tiles.Where(t => t.Resource == iron)) {
			t.Resource = Resource.NONE;
			t.ResourceKey = Resource.NONE.Key;
		}
		tile.Resource = iron;
		tile.ResourceKey = iron.Key;
		if (iron.Prerequisite != null) human.knownTechs.Add(iron.Prerequisite);
		human.UpdateResourcesInBorders(gameData.map.tiles.Where(t => t.OwningPlayer() == human));
		return (tile, iron);
	}

	[Fact]
	public void OnlyAConnectedDepositWithAChanceRunsOut() {
		(Tile tile, Resource iron) = IronNearCity();
		Assert.Equal(800, iron.DisappearanceRatio);
		Assert.False(ResourceDepletion.CanRunOut(gameData, tile));

		tile.overlays.Add(gameData.terrainImprovements.First(i => i.key == Tile.TileOverlays.ROAD));
		Assert.True(ResourceDepletion.CanRunOut(gameData, tile));

		human.knownTechs.Remove(iron.Prerequisite);
		Assert.False(ResourceDepletion.CanRunOut(gameData, tile));
		human.knownTechs.Add(iron.Prerequisite);

		tile.Resource = gameData.Resources.Find(r => r.Key == "Horses");
		Assert.False(ResourceDepletion.CanRunOut(gameData, tile));
	}

	[Fact]
	public void ADepositThatRunsOutReappearsElsewhere() {
		(Tile tile, Resource iron) = IronNearCity();
		tile.overlays.Add(gameData.terrainImprovements.First(i => i.key == Tile.TileOverlays.ROAD));

		ResourceDepletion.DoTurn(gameData, new FixedRandom(1));
		Assert.Equal(iron, tile.Resource);

		EngineStorage.messagesToUI.Clear();
		ResourceDepletion.DoTurn(gameData, new FixedRandom(0));
		Assert.Equal(Resource.NONE, tile.Resource);
		Tile moved = Assert.Single(gameData.map.tiles, t => t.Resource == iron);
		Assert.Equal("Iron", moved.ResourceKey);
		Assert.Contains("Iron", moved.overlayTerrainType.allowedResources);
		Assert.Equal(moved.OwningPlayer() == human, human.resourcesInBorders.ContainsKey(iron));
		Assert.Contains(Popups(), m => m.Contains("exhausted"));
		Assert.Single(EngineStorage.messagesToUI.OfType<MsgTerrainChanged>());
	}

	[Fact]
	public void ADepositWithNowhereToGoStays() {
		(Tile tile, Resource iron) = IronNearCity();
		foreach (TerrainType type in gameData.terrainTypes) type.allowedResources.Remove(iron.Key);

		Assert.Null(ResourceDepletion.Move(gameData, tile, new FixedRandom(0)));
		Assert.Equal(iron, tile.Resource);
	}

	[Fact]
	public void RiotersDestroyABuildingOnlyInProlongedDisorder() {
		City city = NewCity();
		city.constructed_buildings.Clear();
		city.AddBuilding(BuildingNamed("Palace"));
		city.AddBuilding(BuildingNamed("Temple"));
		city.SetStoredShields(0);

		city.turnsInCivilDisorder = 1;
		Riots.DoTurn(gameData, new FixedRandom(0));
		Assert.Equal(2, city.constructed_buildings.Count);

		city.turnsInCivilDisorder = 2;
		Riots.DoTurn(gameData, new FixedRandom(20)); // the chance is 20%
		Assert.Equal(2, city.constructed_buildings.Count);

		Riots.DoTurn(gameData, new FixedRandom(19));
		Assert.Equal("Palace", Assert.Single(city.constructed_buildings).building.name);
		Assert.Contains(Popups(), m => m.Contains("Temple"));

		// With nothing else left, the project suffers.
		city.SetStoredShields(7);
		Riots.DoTurn(gameData, new FixedRandom(0));
		Assert.Equal(0, city.shieldsStored);
	}

	[Fact]
	public void RiotsAllOverTheCountryBringDownTheGovernment() {
		City first = NewCity(), second = NewCity(5);
		first.turnsInCivilDisorder = second.turnsInCivilDisorder = 2;
		Riots.DoTurn(gameData, new FixedRandom(0));
		Assert.False(human.government.transitionType);

		NewCity(10).turnsInCivilDisorder = 2;
		Riots.DoTurn(gameData, new FixedRandom(50));
		Assert.False(human.government.transitionType);
		Riots.DoTurn(gameData, new FixedRandom(0));
		Assert.True(human.government.transitionType);
		Assert.True(human.inAnarchyUntilTurn > gameData.turn);
		Assert.Contains(Popups(), m => m.Contains("overthrown"));
	}

	[Theory]
	[InlineData(BarbarianActivity.Sedentary, 0)]
	[InlineData(BarbarianActivity.Roaming, 8)]
	[InlineData(BarbarianActivity.Raging, 24)]
	public void TheSecondCivilizationInAnEraSetsOffAnUprisingOnce(BarbarianActivity activity, int perCamp) {
		Player barbarians = gameData.players.First(p => p.isBarbarians);
		gameData.barbarianInfo.barbarianActivity = activity;
		NewCity();
		if (gameData.map.barbarianCamps.Count == 0) gameData.map.barbarianCamps.Add(gameData.map.tiles.Last(t => t.IsLand() && !t.HasCity()));
		int camps = gameData.map.barbarianCamps.Count, before = barbarians.units.Count;
		var civs = gameData.players.Where(p => !p.isBarbarians).ToList();
		foreach (Player p in civs) p.eraCivilopediaName = "ERAS_Ancient_Times";

		Assert.False(BarbarianInteractions.CheckForUprising(gameData)); // the first look
		civs[0].eraCivilopediaName = "ERAS_Middle_Ages";
		Assert.False(BarbarianInteractions.CheckForUprising(gameData));
		civs[1].eraCivilopediaName = "ERAS_Middle_Ages";
		Assert.Equal(perCamp > 0, BarbarianInteractions.CheckForUprising(gameData));
		Assert.Equal(before + camps * perCamp, barbarians.units.Count);
		Assert.False(BarbarianInteractions.CheckForUprising(gameData));
		Assert.Equal(perCamp > 0, Popups().Any(m => m.Contains("uprising")));

		Assert.Equal(1, SaveGame.FromGameData(gameData).ToGameData(fixture.behaviors).uprisingEra);
	}

	[Fact]
	public void BarbariansTakeMoreThanGold() {
		City city = NewCity(size: 8);
		human.gold = 100;
		city.SetStoredShields(5);
		city.AddBuilding(BuildingNamed("Walls"));
		Assert.Equal(4, BarbarianInteractions.PossibleLosses(city).Count);
		Player barbarians = gameData.players.First(p => p.isBarbarians);
		MapUnit raider = gameData.SpawnUnit(barbarians, gameData.barbarianInfo.basicBarbarian, city.location);

		BarbarianInteractions.Ransack(raider, city, BarbarianInteractions.Loss.Production, () => 25);
		Assert.Equal(0, city.shieldsStored);
		BarbarianInteractions.Ransack(raider, city, BarbarianInteractions.Loss.Population, () => 25);
		Assert.Equal(6, city.residents.Count);
		BarbarianInteractions.Ransack(raider, city, BarbarianInteractions.Loss.Walls, () => 25);
		Assert.False(city.HasWalls());
		Assert.Equal(100, human.gold);
		BarbarianInteractions.Ransack(raider, city, BarbarianInteractions.Loss.Gold, () => 25);
		Assert.Equal(75, human.gold);
		Assert.Equal(4, EngineStorage.messagesToUI.OfType<MsgCityRansacked>().Select(m => m.loss).Distinct().Count());
	}
}
