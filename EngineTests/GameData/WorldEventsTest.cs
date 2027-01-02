using System;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Deposits that run out and riots.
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

	// Hands out the given rolls in order, then only zeros.
	private class Rolls(params int[] rolls) : Random {
		public int Used { get; private set; }
		public override int Next(int maxValue) => Used < rolls.Length ? Math.Min(rolls[Used++], maxValue - 1) : 0;
	}

	private int KindOf(string name) => gameData.Buildings.FindIndex(b => b.name == name);

	private City RiotingCity(int size, params string[] buildings) {
		NewCity(); // the capital
		City city = NewCity(5, size);
		foreach (string name in buildings) city.AddBuilding(BuildingNamed(name));
		city.turnsInCivilDisorder = 2;
		return city;
	}

	// Conquests, 0x4be080.
	[Fact]
	public void RiotersDestroyABuildingOnlyInProlongedDisorder() {
		City city = RiotingCity(7, "Temple", "Library");
		city.SetStoredShields(7);
		int library = KindOf("Library");

		city.turnsInCivilDisorder = 1;
		Riots.DoTurn(city, gameData, new Rolls(0, library));
		Assert.Equal(2, city.constructed_buildings.Count);

		city.turnsInCivilDisorder = 2;
		Riots.DoTurn(city, gameData, new Rolls(20, library)); // the chance is 20%
		Assert.Equal(2, city.constructed_buildings.Count);

		Riots.DoTurn(city, gameData, new Rolls(19, library));
		Assert.Equal("Temple", Assert.Single(city.constructed_buildings).building.name);
		Assert.Contains(Popups(), m => m.Contains("Library"));
		Assert.Equal(7, city.shieldsStored);
	}

	// Conquests, 0x4be238 and 0x4be387: the player hears of disorder every turn
	// it lasts, once a turn, and when it ends.
	[Fact]
	public void DisorderIsAnnouncedEveryTurnUntilItEnds() {
		City city = RiotingCity(7, "Library");
		city.isInCivilDisorder = true;
		string[] Heard() => Popups().Where(m => m.Contains(city.name)).ToArray();
		for (int turn = 1; turn <= 2; turn++) {
			EngineStorage.messagesToUI.Clear();
			city.turnsInCivilDisorder = turn;
			Riots.DoTurn(city, gameData, new Rolls(99));
			Assert.Equal($"Civil disorder in {city.name}!", Assert.Single(Heard()));
		}
		EngineStorage.messagesToUI.Clear();
		Riots.DoTurn(city, gameData, new Rolls(0, KindOf("Library")));
		Assert.Contains("Library", Assert.Single(Heard()));

		EngineStorage.messagesToUI.Clear();
		while (city.residents.Count > 1) city.residents.RemoveAt(1);
		city.UpdateDisorder(gameData);
		Assert.False(city.isInCivilDisorder);
		Assert.Contains($"Civil disorder in {city.name} is over.", Heard());

		EngineStorage.messagesToUI.Clear();
		Riots.DoTurn(city, gameData, new Rolls(0));
		Assert.Empty(Heard());
	}

	[Theory]
	[InlineData(6, 39, true)]
	[InlineData(6, 40, false)]
	[InlineData(7, 40, true)]
	public void ATownMustAlsoRollUnderTwiceTheChance(int size, int second, bool destroyed) {
		City city = RiotingCity(size, "Temple");
		int temple = KindOf("Temple");
		Riots.DoTurn(city, gameData, size > 6 ? new Rolls(0, temple) : new Rolls(0, second, temple));
		Assert.Equal(destroyed, city.constructed_buildings.Count == 0);
	}

	[Theory]
	[InlineData("Palace")]
	[InlineData("The Pyramids")]
	[InlineData("Heroic Epic")]
	[InlineData("Aqueduct")]
	[InlineData("Hospital")]
	public void RiotersSpareWondersAndWhatLetsTheCityGrow(string name) {
		City city = RiotingCity(7, name);
		var rolls = Enumerable.Repeat(KindOf(name), 60).ToArray();
		rolls[0] = 0;
		var random = new Rolls(rolls);
		Riots.DoTurn(city, gameData, random);
		Assert.Single(city.constructed_buildings);
		// One roll for the riot, then 21 searches and one for each citizen.
		Assert.Equal(1 + 21 + 7, random.Used);
	}

	[Fact]
	public void TheCapitalNeverRiotsAndNoRiotBringsDownTheGovernment() {
		City capital = NewCity(0, 7), second = NewCity(5, 7), third = NewCity(10, 7);
		Assert.True(capital.IsCapital());
		capital.AddBuilding(BuildingNamed("Temple"));
		foreach (City city in new[] { capital, second, third }) city.turnsInCivilDisorder = 9;
		Assert.False(Riots.CanRiot(capital));
		Assert.True(Riots.CanRiot(second));
		foreach (City city in new[] { capital, second, third }) Riots.DoTurn(city, gameData, new FixedRandom(0));
		Assert.Contains(capital.constructed_buildings, b => b.building.name == "Temple");
		Assert.False(human.government.transitionType);
	}

	// Conquests takes a rioting city's shields (0x4b1220) and has it eat all it
	// harvests (0x4b05d0), but still collects its commerce (0x560110).
	[Theory]
	[InlineData(0, 3)]
	[InlineData(20, 3)]
	[InlineData(0, 12)]
	public void DisorderStopsShieldsAndGrowthButNotCommerce(int fieldFood, int size) {
		NewCity();
		City city = NewCity(5, size);
		foreach (var terrain in gameData.terrainTypes) {
			terrain.baseFoodProduction = fieldFood;
			terrain.baseShieldProduction = terrain.baseCommerceProduction = 6;
		}
		human.DoCorruptionCalculations(gameData);
		city.foodStored = 1;
		var commerce = city.CurrentCommerceYield();
		int surplus = city.FoodGrowthPerTurn();
		Assert.NotEqual(0, surplus);
		Assert.Equal(surplus, city.FoodSurplus());
		Assert.True(commerce.taxes + commerce.beakers + commerce.happiness > 0);
		Assert.True(city.CurrentProductionYield().useful > 0);

		city.isInCivilDisorder = true;
		Assert.Equal(commerce, city.CurrentCommerceYield());
		Assert.Equal(0, city.CurrentProductionYield().useful);
		Assert.Equal(0, city.FoodSurplus());
		Assert.Equal(surplus, city.FoodGrowthPerTurn());
		city.HandleCityGrowth(gameData);
		Assert.Equal(1, city.foodStored);
		Assert.Equal(size, city.residents.Count);
	}
}
