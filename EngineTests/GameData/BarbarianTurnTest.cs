using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using QueryCiv3;
using Xunit;

namespace EngineTests.GameData;

// What barbarian units do in their turn, and their tribes, by the rules read
// from Civ3Conquests.exe; the addresses are in BarbarianAI and BarbarianTribes.
public class BarbarianTurnTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player human, barbarians;
	private readonly Tile center;
	private readonly Random rng;

	// An empty plain of 17x17 squares on a map without any other units.
	public BarbarianTurnTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		barbarians = gameData.players.First(p => p.isBarbarians);
		rng = C7GameData.GameData.rng;
		foreach (MapUnit unit in gameData.mapUnits.ToList()) gameData.RemoveUnit(unit);

		center = gameData.map.tiles.Where(t => t.IsLand())
			.First(t => t.GetTilesWithinTileSquare(8).All(Tile.IsTileValid));
		foreach (Tile tile in center.GetTilesWithinTileSquare(8)) Terrain(tile, "grassland", center.continent);
		EngineStorage.messagesToUI.Clear();
	}

	public void Dispose() => C7GameData.GameData.rng = rng;

	private void Terrain(Tile tile, string key, int continent) {
		tile.baseTerrainType = tile.overlayTerrainType = gameData.terrainTypes.Find(t => t.Key == key);
		tile.continent = continent;
		tile.riverNorth = tile.riverNortheast = tile.riverEast = tile.riverSoutheast = false;
		tile.riverSouth = tile.riverSouthwest = tile.riverWest = tile.riverNorthwest = false;
		foreach (TerrainImprovement improvement in tile.overlays.GetImprovements().ToList()) tile.overlays.Remove(improvement);
	}

	private UnitPrototype Named(string name) => gameData.unitPrototypes.Find(u => u.name == name);
	private TerrainImprovement Improvement(string key) => gameData.terrainImprovements.Find(i => i.key == key);

	// East and south in steps of one square.
	private Tile At(int east, int south = 0) => gameData.map.tileAt(center.XCoordinate + 2 * east, center.YCoordinate + 2 * south);

	private MapUnit Barbarian(Tile tile, UnitPrototype type = null) =>
		gameData.SpawnUnit(barbarians, type ?? gameData.barbarianInfo.basicBarbarian, tile);

	private void Camp(Tile tile, int tribe = BarbarianTribes.Nameless) {
		tile.barbarianTribe = tribe;
		tile.overlays.Add(gameData.terrainImprovements.First(t => t.layer == TerrainImprovement.Layer.BarbarianCamp));
		gameData.map.barbarianCamps.Add(tile);
	}

	private City NewCity(Tile tile, Player owner = null) => CityInteractions.BuildCity(tile, owner ?? human, "Testville" + gameData.cities.Count);

	private Task Turn() => BarbarianAI.PlayTurn(barbarians, gameData);

	[Theory]
	[InlineData(BarbarianActivity.None)]
	[InlineData(BarbarianActivity.Sedentary)]
	[InlineData(BarbarianActivity.Raging)]
	public async Task UnitsHuntWhateverTheActivity(BarbarianActivity activity) {
		gameData.barbarianInfo.barbarianActivity = activity;
		gameData.SpawnUnit(human, Named("Warrior"), At(5));
		MapUnit unit = Barbarian(center);
		await Turn();
		Assert.Equal(4, unit.location.DistanceTo(At(5)));
	}

	[Fact]
	public async Task WithoutPreyAUnitStaysWhereItIs() {
		gameData.SpawnUnit(human, Named("Warrior"), At(7)); // beyond the 13x13 square
		MapUnit unit = Barbarian(center);
		for (int turn = 0; turn < 5; turn++) {
			await Turn();
			unit.OnBeginTurn();
		}
		Assert.Equal(center, unit.location);
		Assert.True(unit.isFortified);

		// A fortified unit notices prey that comes closer.
		gameData.SpawnUnit(human, Named("Warrior"), At(6));
		await Turn();
		Assert.Equal(5, unit.location.DistanceTo(At(6)));
	}

	[Fact]
	public async Task OneBasicUnitKeepsTheCamp() {
		Camp(center);
		gameData.SpawnUnit(human, Named("Warrior"), At(5));
		UnitPrototype advanced = gameData.barbarianInfo.advancedBarbarian;
		MapUnit horseman = Barbarian(center, advanced), first = Barbarian(center), second = Barbarian(center);
		await Turn();
		Assert.NotEqual(center, horseman.location);
		Assert.NotEqual(center, first.location);
		Assert.Equal(center, second.location);
		Assert.True(second.isFortified);
	}

	[Fact]
	public async Task TheLastDefenderOfAnotherTypeKeepsTheCampToo() {
		Camp(center);
		gameData.SpawnUnit(human, Named("Warrior"), At(5));
		MapUnit horseman = Barbarian(center, gameData.barbarianInfo.advancedBarbarian);
		await Turn();
		Assert.Equal(center, horseman.location);
	}

	[Theory]
	[InlineData(3, 5, true)]  // the city counts as nearer than a unit at 3
	[InlineData(3, 6, true)]  // 6 against 2 x 3: the order of the squares decides
	[InlineData(2, 5, false)]
	public async Task ACityIsWorthTwiceTheWayOfAUnit(int toUnit, int toCity, bool city) {
		gameData.SpawnUnit(human, Named("Spearman"), At(-toUnit));
		NewCity(At(toCity));
		gameData.SpawnUnit(human, Named("Spearman"), At(toCity));
		MapUnit unit = Barbarian(center);
		await Turn();
		if (toCity == 2 * toUnit) Assert.NotEqual(center, unit.location);
		else Assert.Equal(city ? toCity - 1 : toUnit - 1, unit.location.DistanceTo(At(city ? toCity : -toUnit)));
	}

	[Fact]
	public async Task UnitsAttackWhateverTheOddsAndOnlyOnce() {
		MapUnit tank = gameData.SpawnUnit(human, Named("Mech Infantry"), At(1));
		MapUnit unit = Barbarian(center);
		await Turn();
		Assert.DoesNotContain(unit, barbarians.units);
		Assert.Contains(tank, human.units);

		MapUnit horseman = Barbarian(center, gameData.barbarianInfo.advancedBarbarian);
		horseman.hasAttackedThisTurn = true;
		await Turn();
		Assert.Equal(center, horseman.location);
		Assert.True(horseman.isFortified);
	}

	[Fact]
	public async Task ACertainWinComesBeforeTheNearerDefender() {
		gameData.SpawnUnit(human, Named("Spearman"), At(1));
		Tile camp = At(-2);
		gameData.SpawnUnit(human, Named("Worker"), camp);
		// Two moves reach the worker this turn.
		MapUnit horseman = Barbarian(center, gameData.barbarianInfo.advancedBarbarian);
		await Turn();
		Assert.True(horseman.location.DistanceTo(camp) <= 1);
		Assert.DoesNotContain(human.units, u => u.location == camp);
	}

	[Fact]
	public async Task AnUndefendedCityIsRansackedAtOnce() {
		human.gold = 100;
		NewCity(At(1));
		gameData.SpawnUnit(human, Named("Spearman"), At(-1));
		MapUnit unit = Barbarian(center);
		unit.barbarianTribe = 27;
		await Turn();
		Assert.DoesNotContain(unit, barbarians.units);
		Assert.Equal(barbarians.civilization.cityNames[27],
			Assert.Single(EngineStorage.messagesToUI.OfType<MsgCityRansacked>()).barbTribe);
	}

	[Fact]
	public async Task UnitsPillageAnEnemysLandButNotNoMansLand() {
		City city = NewCity(At(2));
		gameData.SpawnUnit(human, Named("Spearman"), city.location);
		Tile inside = At(1), outside = At(-4);
		inside.owningCity = city;
		outside.owningCity = null;
		inside.overlays.Add(Improvement("road"));
		outside.overlays.Add(Improvement("road"));
		MapUnit raider = Barbarian(inside), stray = Barbarian(outside);
		await Turn();
		Assert.Equal(inside, raider.location);
		Assert.False(inside.HasRoad());
		Assert.True(outside.HasRoad());
		Assert.NotEqual(outside, stray.location);
	}

	[Fact]
	public async Task TheWoundedRestOutsideForeignBorders() {
		gameData.SpawnUnit(human, Named("Warrior"), At(0, 2));
		MapUnit unit = Barbarian(center);
		unit.hitPointsRemaining = 1;
		await Turn();
		Assert.Equal(center, unit.location);
		unit.OnBeginTurn();
		Assert.Equal(2, unit.hitPointsRemaining);

		// Nobody heals inside foreign borders, so it leaves them first.
		City city = NewCity(At(1, -6));
		foreach (Tile tile in gameData.map.tiles) tile.owningCity = null;
		foreach (Tile tile in center.GetTilesWithinTileSquare(1)) tile.owningCity = city;
		unit.hitPointsRemaining = 1;
		await Turn();
		Assert.Equal(1, unit.location.DistanceTo(center));
		unit.OnBeginTurn();
		await Turn();
		Assert.Null(unit.location.OwningPlayer());
	}

	[Fact]
	public async Task ShipsHuntShipsOfTheirOwnWatersAndNeverTowns() {
		int water = gameData.map.tiles.Max(t => t.continent) + 1;
		for (int i = -1; i <= 5; i++) Terrain(At(i), "coast", water);
		UnitPrototype galley = gameData.barbarianInfo.barbarianSeaUnitProto;
		NewCity(At(0, 1));
		MapUnit ship = Barbarian(At(0), galley);
		await Turn();
		Assert.Equal(At(0), ship.location);

		MapUnit victim = gameData.SpawnUnit(human, galley, At(5));
		await Turn();
		Assert.True(ship.location.DistanceTo(victim.location) < 5);
		Assert.True(ship.location.IsWater());
	}

	[Fact]
	public async Task EachTribesFirstAttackIsAnnounced() {
		int Ambushes() => EngineStorage.messagesToUI.OfType<MsgShowTemporaryPopup>().Count(m => m.message.Contains("Ambushed"));
		gameData.SpawnUnit(human, Named("Mech Infantry"), At(1));
		async Task Attack(int tribe) {
			Barbarian(center).barbarianTribe = tribe;
			await Turn();
		}
		await Attack(20);
		await Attack(20);
		Assert.Equal(1, Ambushes());
		await Attack(21);
		Assert.Equal(2, Ambushes());

		var loaded = SaveGame.FromGameData(gameData).ToGameData(fixture.behaviors);
		Assert.Equal([20, 21], loaded.players.First(p => p.isHuman).barbarianFoes.Order());
	}

	[Fact]
	public void ACampTakesAFreeTribeOfTheNearestCitysCulture() {
		NewCity(center);
		int culture = human.civilization.cultureGroup.index;
		HashSet<int> tribes = new();
		for (int i = 0; i < BarbarianTribes.PerCultureGroup; i++) {
			int tribe = BarbarianTribes.ForCamp(gameData, At(3));
			Assert.InRange(tribe, 15 * culture, 15 * culture + 14);
			Assert.True(tribes.Add(tribe));
			Camp(gameData.map.tiles[i], tribe);
		}
		Assert.Equal(BarbarianTribes.Nameless, BarbarianTribes.ForCamp(gameData, At(3)));

		// A dispersed camp frees its name.
		Tile gone = gameData.map.barbarianCamps[4];
		gameData.map.barbarianCamps.Remove(gone);
		Assert.Equal(gone.barbarianTribe, BarbarianTribes.ForCamp(gameData, At(3)));
	}

	[Fact]
	public void CampsNameTheirUnitsAndSavesKeepTheNames() {
		NewCity(center);
		Assert.True(BarbarianInteractions.CreateCamp(gameData, barbarians));
		Tile camp = Assert.Single(gameData.map.barbarianCamps);
		Assert.NotEqual(BarbarianTribes.Nameless, camp.barbarianTribe);
		Assert.Equal(2, barbarians.units.Count);
		Assert.All(barbarians.units, u => Assert.Equal(camp.barbarianTribe, u.barbarianTribe));

		SaveGame save = SaveGame.FromGameData(gameData);
		var loaded = save.ToGameData(fixture.behaviors);
		Assert.Equal(camp.barbarianTribe, Assert.Single(loaded.map.barbarianCamps).barbarianTribe);
		Assert.All(loaded.players.First(p => p.isBarbarians).units, u => Assert.Equal(camp.barbarianTribe, u.barbarianTribe));

		// Saves from before the tribes.
		foreach (SaveTile tile in save.Map.tiles) tile.barbarianTribe = null;
		foreach (SaveUnit unit in save.Units) unit.barbarianTribe = null;
		foreach (SavePlayer player in save.Players) player.barbarianFoes = null;
		loaded = save.ToGameData(fixture.behaviors);
		Assert.Equal(BarbarianTribes.Nameless, Assert.Single(loaded.map.barbarianCamps).barbarianTribe);
		Assert.Empty(loaded.players.First(p => p.isHuman).barbarianFoes);
		Assert.Equal(barbarians.civilization.cityNames[75], BarbarianTribes.Name(gameData, BarbarianTribes.Nameless));
	}

	[Fact]
	public void DispersingACampNamesItsTribe() {
		Camp(At(1), 33);
		gameData.SpawnUnit(human, Named("Warrior"), center).Move(TileDirection.EAST).Wait();
		Assert.Equal(barbarians.civilization.cityNames[33],
			Assert.Single(EngineStorage.messagesToUI.OfType<MsgBarbarianCampDispersed>()).tribe);
	}

	[Fact]
	public void AHutsBarbariansAreKinToItsFinder() {
		GoodyHutContext hut = new(gameData, human, center);
		var units = Enumerable.Range(1, 3).Select(i => hut.SpawnUnitOfType(barbarians, gameData.barbarianInfo.basicBarbarian, At(i))).ToList();
		int tribe = Assert.Single(units.Select(u => u.barbarianTribe).Distinct());
		Assert.Equal(human.civilization.cultureGroup.index, tribe / BarbarianTribes.PerCultureGroup);
	}

	[SkippableFact]
	public void AScenariosCampsKeepTheirTribes() {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		string root = Civ3Location.GetCiv3Path(), path = Path.Combine(root, "Conquests/Conquests", "4 Middle Ages.biq");
		Skip.If(!File.Exists(path), "Scenario not present in this Civ3 installation.");
		SaveGame save = ImportCiv3.ImportBiq(path, Path.Combine(root, "Conquests", "conquests.biq"),
			_ => Path.Combine(root, "Conquests", "Text", "PediaIcons.txt"),
			_ => Path.Combine(root, "Conquests", "Text", "Civilopedia.txt"));
		var camps = save.Map.tiles.Where(t => t.overlays.Contains(Tile.TileOverlays.BARBARIAN_CAMP)).ToList();
		Assert.Equal([0, 0, 1, 1, 2, 2, 2], camps.Select(t => t.barbarianTribe.Value).Order());
		Assert.All(camps, t => Assert.True(save.Units.Count(u => u.currentLocation.X == t.X && u.currentLocation.Y == t.Y
			&& u.barbarianTribe == t.barbarianTribe) >= 2));
	}
}
