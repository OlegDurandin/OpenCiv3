using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using QueryCiv3;
using Xunit;

namespace EngineTests.GameData;

// Camps, their troops, uprisings and raids by the rules read from
// Civ3Conquests.exe; the addresses are in BarbarianInteractions.
public class BarbarianActivityTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player human, barbarians;
	private readonly int civs;
	private readonly Random rng;

	public BarbarianActivityTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		barbarians = gameData.players.First(p => p.isBarbarians);
		civs = gameData.players.Count(p => !p.isBarbarians);
		rng = C7GameData.GameData.rng;
	}

	public void Dispose() => C7GameData.GameData.rng = rng;

	// Every one-in-n roll succeeds or fails; other draws stay random.
	private class Odds(bool succeed) : Random(1) {
		public override int Next(int maxValue) => maxValue == 8 ? (succeed ? 0 : 7) : base.Next(maxValue);
	}

	private IEnumerable<Tile> OpenLand() => gameData.map.tiles.Where(t => t.IsLand() && !t.HasCity() && !t.HasBarbarianCamp()
		&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && !n.HasCity() && n.unitsOnTile.Count == 0));

	private City NewCity(int size = 1) {
		City city = CityInteractions.BuildCity(OpenLand().First(), human, "Testville" + human.cities.Count);
		while (city.residents.Count < size)
			city.residents.Add(new CityResident { nationality = human.civilization, city = city, citizenType = city.residents[0].citizenType });
		return city;
	}

	// Only the number of cities matters to the barbarians' turn.
	private void Cities(int count) {
		City city = NewCity();
		human.cities.Clear();
		human.cities.AddRange(Enumerable.Repeat(city, count));
	}

	private Tile Camp(Func<Tile, bool> where = null) {
		Tile tile = OpenLand().First(where ?? (_ => true));
		tile.overlays.Add(gameData.terrainImprovements.First(t => t.layer == TerrainImprovement.Layer.BarbarianCamp));
		gameData.map.barbarianCamps.Add(tile);
		return tile;
	}

	private void Turn(BarbarianActivity activity, bool roll) {
		gameData.barbarianInfo.barbarianActivity = activity;
		C7GameData.GameData.rng = new Odds(roll);
		BarbarianInteractions.SpawnBarbarians(gameData);
	}

	private int BodySize(Tile tile) => gameData.map.tiles.Count(t => t.continent == tile.continent);

	[Fact]
	public void MapGenerationPlacesNoCamps() {
		Assert.Empty(gameData.map.barbarianCamps);
		Assert.DoesNotContain(gameData.map.tiles, t => t.HasBarbarianCamp());
	}

	[Theory]
	[InlineData(BarbarianActivity.None, 0, 0)]
	[InlineData(BarbarianActivity.Sedentary, 0, 0)]
	[InlineData(BarbarianActivity.Roaming, -1, 0)] // one city short of two per civilization
	[InlineData(BarbarianActivity.Roaming, 0, 1)]
	[InlineData(BarbarianActivity.Raging, 0, 1)]
	public void OneCampAppearsATurnOnceThereAreTwoCitiesPerCivilization(BarbarianActivity activity, int extraCities, int camps) {
		Cities(2 * civs + extraCities);
		Turn(activity, roll: false);

		Assert.Equal(camps, gameData.map.barbarianCamps.Count);
		Assert.Equal(2 * camps, barbarians.units.Count);
		Assert.All(barbarians.units, u => {
			Assert.Equal(gameData.barbarianInfo.basicBarbarian, u.unitType);
			Assert.True(u.location.HasBarbarianCamp());
		});
	}

	[Fact]
	public void CampsStopAtOnePerLivingCivilization() {
		Cities(2 * civs);
		for (int turn = 0; turn < 5 * civs; turn++) Turn(BarbarianActivity.Roaming, roll: false);
		int camps = gameData.map.barbarianCamps.Count;
		Assert.InRange(camps, 2, civs);

		gameData.players.Last(p => !p.isBarbarians && !p.isHuman).defeated = true;
		while (gameData.map.barbarianCamps.Count < civs - 1) Camp();
		int full = gameData.map.barbarianCamps.Count;
		Turn(BarbarianActivity.Roaming, roll: false);
		Assert.Equal(full, gameData.map.barbarianCamps.Count);
	}

	[Fact]
	public void CampSitesKeepTheirDistance() {
		NewCity();
		Assert.True(BarbarianInteractions.CreateCamp(gameData, barbarians));
		Tile site = OpenLand().First(t => BarbarianInteractions.IsCampSite(gameData.map, t));

		// 100x100: no other camp within six tiles, no borders within two.
		Assert.All(gameData.map.barbarianCamps[0].GetTilesWithinTileSquare(6).Where(Tile.IsTileValid),
			t => Assert.False(BarbarianInteractions.IsCampSite(gameData.map, t)));
		Assert.All(human.cities[0].location.GetTilesWithinTileSquare(2).Where(Tile.IsTileValid),
			t => Assert.False(BarbarianInteractions.IsCampSite(gameData.map, t)));

		Tile near = Enumerable.Range(9, 16).Select(site.GetTileAtNeighborIndex).First(Tile.IsTileValid); // the second ring
		UnitPrototype Named(string name) => gameData.unitPrototypes.Find(u => u.name == name);
		gameData.SpawnUnit(human, Named("Worker"), near);
		Assert.True(BarbarianInteractions.IsCampSite(gameData.map, site));
		gameData.SpawnUnit(human, Named("Warrior"), near);
		Assert.False(BarbarianInteractions.IsCampSite(gameData.map, site));
	}

	[Fact]
	public void NoCampOnLandWithoutACity() {
		Assert.All(gameData.players, p => Assert.Empty(p.cities));
		Assert.False(BarbarianInteractions.CreateCamp(gameData, barbarians));
	}

	[Theory]
	[InlineData(BarbarianActivity.Roaming, 2)]
	[InlineData(BarbarianActivity.Raging, 6)]
	public void CampsRaiseTroopsUpToTheCap(BarbarianActivity activity, int perCiv) {
		Cities(4 * civs);
		Tile camp = Camp();
		Turn(activity, roll: true);
		Assert.Equal(gameData.barbarianInfo.basicBarbarian, camp.unitsOnTile.Single().unitType);

		// New camps bring their two units whatever the cap.
		while (gameData.map.barbarianCamps.Count < civs) Camp();
		for (int turn = 0; turn < 10 * perCiv; turn++) Turn(activity, roll: true);
		Assert.Equal(perCiv * civs, barbarians.units.Count(u => u.IsLandUnit()));
		Assert.DoesNotContain(barbarians.units, u => u.IsWaterUnit());
	}

	[Fact]
	public void BeyondFourCitiesPerCivilizationCampsSendAdvancedUnitsAndShips() {
		Cities(4 * civs + 1);
		Tile camp = Camp(t => t.neighbors.Values.Any(n => n.IsWater() && BodySize(n) > 20));
		while (gameData.map.barbarianCamps.Count < civs) Camp();
		Turn(BarbarianActivity.Restless, roll: true);

		Assert.Equal(gameData.barbarianInfo.advancedBarbarian, camp.unitsOnTile.Single().unitType);
		MapUnit ship = barbarians.units.First(u => u.IsWaterUnit());
		Assert.Contains(ship.location, camp.neighbors.Values);
		for (int turn = 0; turn < 20; turn++) Turn(BarbarianActivity.Restless, roll: true);
		Assert.Equal(civs * 2 / 2, barbarians.units.Count(u => u.IsWaterUnit()));
	}

	[Fact]
	public void ShipsAvoidLakesAndForeignShips() {
		Tile camp = Camp(t => t.neighbors.Values.Count(n => n.IsWater() && BodySize(n) > 20) == 1);
		Tile water = BarbarianInteractions.ShipTile(barbarians, camp);
		Assert.True(water.IsWater());
		gameData.SpawnUnit(human, gameData.barbarianInfo.barbarianSeaUnitProto, water);
		Assert.Null(BarbarianInteractions.ShipTile(barbarians, camp));
	}

	[Theory]
	[InlineData(BarbarianActivity.Sedentary, 0)]
	[InlineData(BarbarianActivity.Roaming, 8)]
	[InlineData(BarbarianActivity.Raging, 24)]
	public void TheSecondCivilizationInAnEraSetsOffAnUprising(BarbarianActivity activity, int perCamp) {
		gameData.barbarianInfo.barbarianActivity = activity;
		gameData.turn = 50;
		NewCity();
		Tile camp = Camp();
		var players = gameData.players.Where(p => !p.isBarbarians).ToList();
		foreach (Player p in players) p.eraCivilopediaName = "ERAS_Ancient_Times";
		// All but one ancient advance: learning the last opens the next era.
		var ancient = gameData.techs.Where(t => t.EraCivilopediaName == "ERAS_Ancient_Times").ToList();
		void Advance(Player p) {
			foreach (Tech tech in ancient.SkipLast(1)) p.knownTechs.Add(tech.id);
			p.freeTechsRemaining = 1;
			Assert.True(p.ClaimFreeTech(gameData, ancient.Last()));
			Assert.Equal("ERAS_Middle_Ages", p.eraCivilopediaName);
		}
		int Horsemen(Tile t) => t.unitsOnTile.Count(u => u.owner == barbarians && u.unitType == gameData.barbarianInfo.advancedBarbarian);

		Advance(players[0]);
		Assert.Equal(0, Horsemen(camp));
		Advance(players[1]);
		Assert.All(gameData.map.barbarianCamps, c => Assert.Equal(perCamp, Horsemen(c)));
		// The camps are first brought up to one per civilization.
		if (perCamp > 0) Assert.InRange(gameData.map.barbarianCamps.Count, 2, civs);
		else Assert.Single(gameData.map.barbarianCamps);
		int before = barbarians.units.Count;
		Advance(players[2]);
		Assert.Equal(before, barbarians.units.Count);
		Assert.Equal(perCamp > 0 ? 1 : 0, EngineStorage.messagesToUI.OfType<MsgShowTemporaryPopup>().Count(m => m.message.Contains("uprising")));
	}

	private Building Walls => gameData.Buildings.Find(b => b.name == "Walls");

	private MsgCityRansacked Raid(City city) {
		EngineStorage.messagesToUI.Clear();
		MapUnit raider = gameData.SpawnUnit(barbarians, gameData.barbarianInfo.basicBarbarian, city.location);
		BarbarianInteractions.Ransack(raider, city, BarbarianInteractions.ChooseLoss(city), () => 25);
		return EngineStorage.messagesToUI.OfType<MsgCityRansacked>().SingleOrDefault();
	}

	[Fact]
	public void RaidersTakeWallsThenShieldsThenACitizenThenGold() {
		City city = NewCity(size: 3);
		human.gold = 100;
		city.SetStoredShields(11);
		city.AddBuilding(Walls);

		Assert.Equal(BarbarianInteractions.Loss.Walls, Raid(city).loss);
		Assert.False(city.HasWalls());
		Assert.Equal(11, city.shieldsStored);

		Assert.Equal(BarbarianInteractions.Loss.Production, Raid(city).loss);
		Assert.Equal(0, city.shieldsStored);
		Assert.Equal(3, city.residents.Count);

		city.SetStoredShields(10);
		Assert.Equal(BarbarianInteractions.Loss.Population, Raid(city).loss);
		Assert.Equal(2, city.residents.Count);
		Raid(city);
		Assert.Single(city.residents);
		Assert.Equal(100, human.gold);

		Assert.Equal(BarbarianInteractions.Loss.Gold, Raid(city).loss);
		Assert.Equal(75, human.gold);
		Assert.Equal(10, city.shieldsStored);

		human.gold = 0;
		Assert.Equal(BarbarianInteractions.Loss.Production, Raid(city).loss);
		Assert.Equal(0, city.shieldsStored);
	}

	[Fact]
	public void RaidersSpareForeignersAndTheWallsOfACity() {
		City city = NewCity(size: 8);
		human.gold = 100;
		city.AddBuilding(Walls);
		Civilization foreign = gameData.players.First(p => !p.isHuman && !p.isBarbarians).civilization;
		foreach (CityResident resident in city.residents.Skip(2)) resident.nationality = foreign;

		Assert.Equal(BarbarianInteractions.Loss.Population, Raid(city).loss);
		Assert.Equal(6, city.residents.Count(r => r.nationality == foreign));
		Assert.Contains(city.constructed_buildings, cb => cb.building == Walls);
		Assert.Equal(7, city.residents.Count);

		// The last compatriot stays, so the raiders turn to the gold.
		Assert.Equal(BarbarianInteractions.Loss.Gold, Raid(city).loss);
		Assert.Equal(7, city.residents.Count);
	}

	[Fact]
	public void ImportedCampsBecomeActive() {
		Tile camp = Camp();
		SaveGame save = SaveGame.FromGameData(gameData);
		save.Map.barbarianCamps.Clear(); // as the importer leaves it
		var loaded = save.ToGameData(fixture.behaviors);
		Assert.Equal(camp.Id, Assert.Single(loaded.map.barbarianCamps).Id);
		loaded = SaveGame.FromGameData(loaded).ToGameData(fixture.behaviors);
		Assert.Single(loaded.map.barbarianCamps);
	}

	[SkippableTheory]
	[InlineData("3 Fall of Rome.biq", BarbarianActivity.Roaming, 9, 18)]
	[InlineData("4 Middle Ages.biq", BarbarianActivity.Roaming, 7, 2)]
	[InlineData("9 WWII in the Pacific.biq", BarbarianActivity.None, 0, 0)]
	public void ScenarioCampsStartWithTwoMoreUnits(string file, BarbarianActivity activity, int camps, int placed) {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		string root = Civ3Location.GetCiv3Path(), path = Path.Combine(root, "Conquests/Conquests", file);
		Skip.If(!File.Exists(path), "Scenario not present in this Civ3 installation.");
		SaveGame save = ImportCiv3.ImportBiq(path, Path.Combine(root, "Conquests", "conquests.biq"),
			_ => Path.Combine(root, "Conquests", "Text", "PediaIcons.txt"),
			_ => Path.Combine(root, "Conquests", "Text", "Civilopedia.txt"));

		Assert.Equal(activity, save.BarbarianInfo.barbarianActivity);
		var marked = save.Map.tiles.Where(t => t.overlays.Contains(Tile.TileOverlays.BARBARIAN_CAMP)).ToList();
		Assert.Equal(camps, marked.Count);
		var units = save.Units.Where(u => u.owner == save.Players[0].id).ToList();
		Assert.Equal(placed + 2 * camps, units.Count);
		Assert.All(marked, t => Assert.True(units.Count(u => u.currentLocation.X == t.X && u.currentLocation.Y == t.Y
			&& u.prototype == save.BarbarianInfo.basicBarbarianUnit) >= 2));
	}
}
