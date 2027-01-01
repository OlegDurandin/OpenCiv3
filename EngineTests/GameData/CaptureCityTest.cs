using System.Linq;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// End to end: capturing or razing a city in a real generated game hands it over
// (or removes it) cleanly for both the attacker and the previous owner.
public class CaptureCityTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player attacker;
	private readonly Player victim;
	private readonly System.Random savedRng = C7GameData.GameData.rng;

	public CaptureCityTest(SaveGameFixture fixture) {
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		// Engine message queue is static; parallelization is disabled repo-wide (XunitSettings.cs)
		EngineStorage.messagesToUI.Clear();
		attacker = gameData.players.First(p => p.isHuman);
		victim = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
	}

	public void Dispose() {
		C7GameData.GameData.rng = savedRng;
		EngineStorage.messagesToUI.Clear();
	}

	// Founds a city on an empty land tile at least minDistance from the attacker's start.
	private City Found(Player owner, string name, int minDistance = 0) {
		Tile start = attacker.units[0].location;
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.cityAtTile == null && t.DistanceTo(start) >= minDistance)
			.Where(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 3))
			.OrderBy(t => t.DistanceTo(start))
			.First();
		return CityInteractions.BuildCity(site, owner, name);
	}

	private void GrowTo(City city, int size) {
		while (city.residents.Count < size) {
			CityResident resident = new CityResident {
				city = city,
				nationality = city.owner.civilization,
				citizenType = gameData.citizenTypes.Find(x => x.IsDefaultCitizen)
			};
			city.AddCitizen(resident);
			CityTileAssignmentAI.AssignNewCitizenToTile(gameData, resident);
		}
	}

	[Fact]
	public void TiedBorderUsesCityEvenBeforeItsCenterIsReclaimed() {
		var disputed = gameData.map.tiles.First(t => t.IsLand()
			&& t.neighbors.TryGetValue(TileDirection.NORTH, out var n) && n.IsLand() && n.IsAllowCities()
			&& t.neighbors.TryGetValue(TileDirection.SOUTH, out var s) && s.IsLand() && s.IsAllowCities());
		var south = CityInteractions.BuildCity(disputed.neighbors[TileDirection.SOUTH], attacker, "South");
		var north = CityInteractions.BuildCity(disputed.neighbors[TileDirection.NORTH], victim, "North");
		WithoutCulture(south);
		WithoutCulture(north);
		// The southern city is visited first. The northern city wins the
		// ring tie even though its central tile was cleared during transfer.
		disputed.owningCity = north;
		north.location.owningCity = null;
		gameData.UpdateTileOwners(popGoodyHuts: false);
		Assert.Same(north, disputed.owningCity);
	}

	[Theory]
	[InlineData("conquest")]
	[InlineData("trade")]
	[InlineData("flip")]
	public void TransferReleasesOuterRingsAndReassignsWorkersAfterTheBorderShrinks(string method) {
		Found(victim, "Capital", 12);
		Found(attacker, "Home");
		var city = Found(victim, "Cultural center", 6);
		city.perPlayerCulture[victim] = 1000;
		gameData.UpdateTileOwners();
		var outer = city.GetTilesWithinBorders().First(t => t.owningCity == city
			&& t.RankDistanceTo(city.location) >= 3 && t.IsLand()
			&& victim.cities.All(c => c == city || t.RankDistanceTo(c.location) > 2));
		var worker = city.residents.Single();
		var field = city.GetWorkableTiles().First(t => t.RankDistanceTo(city.location) == 2 && t.IsLand());
		worker.tileWorked.personWorkingTile = null;
		worker.tileWorked = field;
		field.personWorkingTile = worker;

		switch (method) {
			case "trade": CityInteractions.TradeCity(city, attacker); break;
			case "flip": CityInteractions.FlipCity(city, attacker); break;
			case "conquest": CityInteractions.CaptureCity(attacker, city); break;
		}

		Assert.Same(attacker, city.owner);
		Assert.NotSame(city, outer.owningCity);
		Assert.NotSame(city, field.owningCity);
		Assert.Null(field.personWorkingTile);
		Assert.Contains(worker.tileWorked, city.GetWorkableTiles());
		Assert.Same(worker, worker.tileWorked.personWorkingTile);
		Assert.Same(victim.civilization, worker.nationality);
		Assert.Equal(1000, city.GetCultureFor(victim));
	}

	private static void WithoutCulture(City city) {
		foreach (Player player in city.perPlayerCulture.Keys.ToList()) {
			city.perPlayerCulture[player] = 0;
		}
	}

	private Building Palace => gameData.Buildings.Find(b => b.isCenterOfEmpire);

	// The victim's capital plus a second city, so the victim survives losing either.
	private (City capital, City other) VictimWithTwoCities(int capitalSize = 4, int otherSize = 3) {
		City capital = Found(victim, "Capital");
		City other = Found(victim, "Other", 3);
		GrowTo(capital, capitalSize);
		GrowTo(other, otherSize);
		Assert.True(capital.IsCapital());
		return (capital, other);
	}

	[Fact]
	public void ConquestDestroysCulturalImprovementsAndSmallWondersButKeepsGreatWonderEffects() {
		Found(attacker, "Home");
		var (_, town) = VictimWithTwoCities();
		foreach (string name in new[] { "Temple", "Heroic Epic", "The Pyramids" }) {
			town.AddBuilding(gameData.Buildings.Single(b => b.name == name));
		}
		town.perPlayerCulture[victim] = 15;
		CityInteractions.CaptureCity(attacker, town);

		CityBuilding pyramids = Assert.Single(town.constructed_buildings);
		Assert.Equal("The Pyramids", pyramids.building.name);
		var granary = town.GetPerBuildingYields().Single(y => y.building.name == "Granary");
		Assert.Equal(0, granary.commerce);
		Assert.Equal(0, town.GetPerBuildingYields().Sum(y => y.culture));
		town.UpdateCultureAndCheckForExpansion();
		Assert.Equal(0, town.GetCulture());
		Assert.Equal(0, pyramids.totalCulture);

		CityInteractions.CaptureCity(victim, town);
		town.UpdateCultureAndCheckForExpansion();
		Assert.Equal(15 + pyramids.building.culturePerTurn, town.GetCulture());
		Assert.Equal(pyramids.building.culturePerTurn, pyramids.totalCulture);
	}

	[Theory]
	[InlineData(0f, true)]
	[InlineData(1f, false)]
	public void OrdinaryBuildingsUseTheScenarioLossChanceOnConquest(float chance, bool survives) {
		Found(attacker, "Home");
		var (_, town) = VictimWithTwoCities();
		gameData.rules.CaptureBuildingLossChance = chance;
		Building granary = gameData.Buildings.Single(b => b.name == "Granary");
		town.AddBuilding(granary);
		town.AddBuilding(gameData.Buildings.Single(b => b.name == "Temple"));
		CityInteractions.CaptureCity(attacker, town);
		Assert.Equal(survives, town.constructed_buildings.Any(cb => cb.building == granary));
		Assert.DoesNotContain(town.constructed_buildings, cb => cb.building.name == "Temple");
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void PeacefulTransfersCostOnlyCultureBuildingsAndStores(bool trade) {
		Found(attacker, "Home");
		var (_, town) = VictimWithTwoCities();
		town.AddBuilding(gameData.Buildings.Single(b => b.name == "Temple"));
		town.AddBuilding(gameData.Buildings.Single(b => b.name == "Granary"));
		town.AddBuilding(gameData.Buildings.Single(b => b.name == "Heroic Epic"));
		gameData.rules.CaptureBuildingLossChance = 1;
		town.foodStored = 10;
		town.SetStoredShields(20);
		if (trade) {
			CityInteractions.TradeCity(town, attacker);
		} else {
			CityInteractions.FlipCity(town, attacker);
		}
		Assert.Equal(["Granary"], town.constructed_buildings.Select(b => b.building.name));
		Assert.Equal(0, town.foodStored);
		Assert.Equal(0, town.shieldsStored);
		Assert.Equal(0, town.GetCulturePerTurn());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void CompatriotsOfTheConquerorKeepItsBuildingsStanding(bool compatriot) {
		Found(attacker, "Home");
		var (_, town) = VictimWithTwoCities();
		gameData.rules.CaptureBuildingLossChance = 1;
		town.AddBuilding(gameData.Buildings.Single(b => b.name == "Granary"));
		town.AddBuilding(gameData.Buildings.Single(b => b.name == "Temple"));
		if (compatriot) town.residents[0].nationality = attacker.civilization;
		CityInteractions.CaptureCity(attacker, town);
		Assert.Equal(compatriot ? ["Granary"] : [], town.constructed_buildings.Select(b => b.building.name));
	}

	[Theory]
	[InlineData(false, false, 2)]
	[InlineData(true, false, 3)]
	[InlineData(false, true, 3)]
	public void AStrangerCostsACapturedCityOneCitizen(bool compatriot, bool culture, int left) {
		var (_, other) = VictimWithTwoCities();
		if (compatriot) other.residents[0].nationality = attacker.civilization;
		if (culture) other.perPlayerCulture[attacker] = 1;
		attacker.DeclareWarOn(victim, gameData.turn);

		CityInteractions.CaptureCity(attacker, other);

		Assert.Equal(left, other.residents.Count);
		Assert.Equal(left == 2 ? 17 : 16, victim.playerRelationships[attacker.id].warDamage);
	}

	[Theory]
	[InlineData(false, 2)]
	[InlineData(true, 5)]
	public void ConquestHalvesAngerUnlessBothOwnersAreHuman(bool bothHuman, int left) {
		var (_, other) = VictimWithTwoCities();
		attacker.isHuman = victim.isHuman = bothHuman;
		other.turnsOfUnhappinessDueToPopRushing = other.turnsOfUnhappinessDueToDrafting = 5;
		CityInteractions.CaptureCity(attacker, other);
		Assert.Equal(left, other.turnsOfUnhappinessDueToPopRushing);
		Assert.Equal(left, other.turnsOfUnhappinessDueToDrafting);
	}

	[Fact]
	public void CapturedCityChangesHands() {
		var (_, other) = VictimWithTwoCities();

		CityInteractions.CaptureCity(attacker, other);

		Assert.Same(attacker, other.owner);
		Assert.Contains(other, attacker.cities);
		Assert.DoesNotContain(other, victim.cities);
		Assert.Contains(other, gameData.cities);
		Assert.Same(other, other.location.cityAtTile);
		Assert.Same(other, other.location.owningCity);
		// Culture is keyed by owner, so the new owner needs an entry.
		Assert.Equal(0, other.GetCulture());
	}

	[Fact]
	public void CapturingResetsStores() {
		var (_, other) = VictimWithTwoCities();
		GrowTo(other, 3);
		other.foodStored = 10;
		other.SetStoredShields(20);

		CityInteractions.CaptureCity(attacker, other);

		Assert.Equal(0, other.foodStored);
		Assert.Equal(0, other.shieldsStored);
		Assert.NotNull(other.itemBeingProduced);
	}

	[Fact]
	public void CapturingTheCapitalDestroysItsPalaceAndMovesTheVictimsCapital() {
		var (capital, other) = VictimWithTwoCities();

		CityInteractions.CaptureCity(attacker, capital);

		Assert.False(capital.IsCapital());
		Assert.DoesNotContain(capital.constructed_buildings, b => b.building == Palace);
		Assert.True(other.IsCapital());
		Assert.Contains(other.constructed_buildings, b => b.building == Palace);
		Assert.Single(victim.cities, c => c.IsCapital());
	}

	[Fact]
	public void CapturingAnotherCityLeavesTheVictimsCapitalAlone() {
		var (capital, other) = VictimWithTwoCities();

		CityInteractions.CaptureCity(attacker, other);

		Assert.True(capital.IsCapital());
		Assert.Single(victim.cities, c => c.IsCapital());
	}

	[Fact]
	public void CaptureTransfersTheGoldTheCityRepresents() {
		var (_, other) = VictimWithTwoCities();
		GrowTo(other, 3);
		victim.gold = 100;
		attacker.gold = 10;
		int expected = other.goldOnDestruction;
		Assert.InRange(expected, 1, 100);

		CityInteractions.CaptureCity(attacker, other);

		Assert.Equal(100 - expected, victim.gold);
		Assert.Equal(10 + expected, attacker.gold);
	}

	[Fact]
	public void ASizeOneCityWithItsFirstBordersIsDestroyedOnCapture() {
		var (_, other) = VictimWithTwoCities(otherSize: 1);
		other.perPlayerCulture[victim] = 9;

		Assert.True(CityInteractions.IsDestroyedOnCapture(other, attacker));
	}

	[Fact]
	public void WiderBordersAStrangerOrTheConquerorsCultureSaveASizeOneCity() {
		var (_, other) = VictimWithTwoCities(otherSize: 1);
		other.perPlayerCulture[victim] = 10;
		Assert.False(CityInteractions.IsDestroyedOnCapture(other, attacker));

		WithoutCulture(other);
		other.perPlayerCulture[attacker] = 1;
		Assert.False(CityInteractions.IsDestroyedOnCapture(other, attacker));

		WithoutCulture(other);
		other.residents[0].nationality = gameData.players.First(p => p != attacker && p != victim && !p.isBarbarians).civilization;
		Assert.False(CityInteractions.IsDestroyedOnCapture(other, attacker));
	}

	[Fact]
	public void TakingBackYourOwnTownKeepsIt() {
		var (_, other) = VictimWithTwoCities(otherSize: 1);
		WithoutCulture(other);
		other.residents[0].nationality = attacker.civilization;

		Assert.False(CityInteractions.IsDestroyedOnCapture(other, attacker));
	}

	[Fact]
	public void LargerCitiesAreNeverDestroyedOnCapture() {
		var (_, other) = VictimWithTwoCities(otherSize: 2);
		WithoutCulture(other);

		Assert.False(CityInteractions.IsDestroyedOnCapture(other, attacker));
	}

	[Fact]
	public async System.Threading.Tasks.Task MarchingIntoACityWithoutCultureDestroysIt() {
		var (_, other) = VictimWithTwoCities(otherSize: 1);
		WithoutCulture(other);
		other.location.unitsOnTile.Where(u => u.owner == victim).ToList().ForEach(u => gameData.RemoveUnit(u));
		victim.gold = 100;
		attacker.DeclareWarOn(victim, 0);
		Tile location = other.location;
		Tile next = location.neighbors.Values.First(t => t.IsLand() && t.cityAtTile == null);
		MapUnit warrior = gameData.SpawnUnit(attacker, gameData.unitPrototypes.Find(p => p.name == "Warrior"), next);
		warrior.OnBeginTurn();

		await warrior.Move(next.DirectionTo(location));

		Assert.DoesNotContain(other, gameData.cities);
		Assert.Null(location.cityAtTile);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgCityRaised { controllerWon: true });
	}

	[Fact]
	public void CapturingASizeOneCityWithCultureKeepsIt() {
		var (_, other) = VictimWithTwoCities(otherSize: 1);
		other.perPlayerCulture[victim] = 10;
		Assert.Single(other.residents);
		Tile location = other.location;

		attacker.DeclareWarOn(victim, gameData.turn);
		CityInteractions.CaptureCity(attacker, other);
		Assert.Equal(16, victim.playerRelationships[attacker.id].warDamage);

		Assert.Contains(other, gameData.cities);
		Assert.Contains(other, attacker.cities);
		Assert.DoesNotContain(other, victim.cities);
		Assert.Equal(other, location.cityAtTile);
		Assert.Single(other.residents);
	}

	[Fact]
	public void CapturingTheVictimsLastCityLeavesThemWithNone() {
		City only = Found(victim, "Only");
		GrowTo(only, 3);

		CityInteractions.CaptureCity(attacker, only);

		Assert.Empty(victim.cities);
		Assert.Contains(only, attacker.cities);
		Assert.Same(attacker, only.owner);
		Assert.False(only.IsCapital());
	}

	[Fact]
	public void CapturingYourOwnCityChangesNothing() {
		City city = Found(attacker, "Mine");
		GrowTo(city, 3);
		int citizens = city.residents.Count;

		CityInteractions.CaptureCity(attacker, city);

		Assert.Same(attacker, city.owner);
		Assert.Equal(citizens, city.residents.Count);
		Assert.Single(attacker.cities, c => c == city);
	}

	[Fact]
	public void RazingDestroysTheCityAndTransfersGold() {
		var (_, other) = VictimWithTwoCities();
		GrowTo(other, 3);
		victim.gold = 100;
		attacker.gold = 10;
		int expected = other.goldOnDestruction;
		Assert.InRange(expected, 1, 100);
		Tile location = other.location;

		attacker.DeclareWarOn(victim, gameData.turn);
		CityInteractions.RazeCity(attacker, other);
		Assert.Equal(17, victim.playerRelationships[attacker.id].warDamage);

		Assert.DoesNotContain(other, gameData.cities);
		Assert.DoesNotContain(other, victim.cities);
		Assert.Null(location.cityAtTile);
		Assert.Equal(100 - expected, victim.gold);
		Assert.Equal(10 + expected, attacker.gold);
	}

	// A citizen is lost to the assault, and half of the rest is led away.
	[Theory]
	[InlineData(2, false, 0)]
	[InlineData(6, false, 2)]
	[InlineData(6, true, 3)]
	public void RazingTurnsHalfTheCitizensIntoCaptiveWorkers(int size, bool culture, int captives) {
		var (_, other) = VictimWithTwoCities(otherSize: size);
		if (culture) other.perPlayerCulture[attacker] = 1;
		Tile location = other.location;
		location.unitsOnTile.ToList().ForEach(u => gameData.RemoveUnit(u));

		CityInteractions.RazeCity(attacker, other);

		Assert.Equal(captives, location.unitsOnTile.Count);
		Assert.All(location.unitsOnTile, u => {
			Assert.Equal(gameData.rules.SlaveUnit, u.unitType.name);
			Assert.Equal(attacker, u.owner);
			Assert.Equal(victim.civilization, u.nationality);
		});
	}

	[Fact]
	public void WhoeverSeesTheCityFallNoticesItsRuinsAtOnce() {
		var (_, other) = VictimWithTwoCities();
		Tile location = other.location;
		location.unitsOnTile.ToList().ForEach(u => gameData.RemoveUnit(u));
		gameData.SpawnUnit(attacker, gameData.unitPrototypes.Find(p => p.name == "Warrior"), location);
		attacker.tileKnowledge.AddTileToKnown(location, recomputeActiveTiles: true);
		Player stranger = gameData.players.First(p => p != attacker && p != victim && !p.isBarbarians);

		CityInteractions.RazeCity(attacker, other);

		string ruins = gameData.terrainImprovements.Single(i => i.layer == TerrainImprovement.Layer.Ruins).key;
		Assert.True(location.HasRuins());
		Assert.True(attacker.tileKnowledge.KnowsAboutOverlay(location, ruins));
		Assert.True(victim.tileKnowledge.KnowsAboutOverlay(location, ruins));
		Assert.False(stranger.tileKnowledge.KnowsAboutOverlay(location, ruins));
	}

	// An AI that holds twice its optimal number of cities, about to take a
	// city that it has no use for.
	private City Burden() {
		Found(attacker, "Home").perPlayerCulture[attacker] = 1000;
		Found(attacker, "Second", 3);
		var (_, other) = VictimWithTwoCities();
		WithoutCulture(other);
		foreach (Tile tile in other.location.GetTilesWithinRankDistance(2)) tile.Resource = Resource.NONE;
		foreach (City city in gameData.cities) city.location.continent = other.location.continent;
		gameData.map.optimalNumberOfCities = 1;
		while (attacker.cities.Count < 2 * attacker.GetAdjustedOptimalCityNumber(gameData)) Found(attacker, "More");
		return other;
	}

	private bool Razes(City city) => C7Engine.AI.CaptureAI.Razes(attacker, city, gameData);

	[Fact]
	public void AnOverstretchedAIRazesWhatItHasNoUseFor() {
		City other = Burden();
		Assert.True(Razes(other));
		City spare = attacker.cities.Last();
		attacker.cities.Remove(spare);
		Assert.False(Razes(other));
	}

	[Fact]
	public void TheAISparesTheLastCityOfItsOwnerAndTheOnlyOneOnItsLandmass() {
		City other = Burden();
		int continent = other.location.continent;
		other.location.continent = continent + 1;
		Assert.False(Razes(other));
		other.location.continent = continent;
		Assert.True(Razes(other));
		victim.cities.RemoveAll(c => c != other);
		Assert.False(Razes(other));
	}

	[Fact]
	public void TheAISparesItsOwnPeople() {
		City other = Burden();
		other.residents[0].nationality = attacker.civilization;
		Assert.True(Razes(other));
		other.residents[1].nationality = attacker.civilization;
		Assert.False(Razes(other));
	}

	[Fact]
	public void TheAISparesAResourceItLacks() {
		City other = Burden();
		Tile field = other.location.GetTilesWithinRankDistance(2).First(t => t != other.location);
		field.Resource = gameData.Resources.First(r => r.Category == ResourceCategory.BONUS);
		Assert.True(Razes(other));
		field.Resource = gameData.Resources.First(r => r.Category == ResourceCategory.LUXURY);
		Assert.False(Razes(other));
	}

	[Fact]
	public void TheAISparesUsefulWondersAndRazesUselessOnes() {
		City other = Burden();
		attacker.cities.RemoveAt(attacker.cities.Count - 1);
		Assert.False(Razes(other));
		Building wonder = gameData.Buildings.First(b => b.IsGreatWonder() && b.renderedObsoleteBy != null);
		other.AddBuilding(wonder);
		Assert.False(Razes(other));
		attacker.knownTechs.Add(wonder.renderedObsoleteBy.id);
		Assert.True(Razes(other));
		other.constructed_buildings.Single(b => b.building == wonder).builtByPlayer = attacker;
		Assert.False(Razes(other));
	}

	[Theory]
	[InlineData(2001, true)]
	[InlineData(2000, false)]
	public void TheAIRazesAHostileCityOfAMuchGreaterCulture(int culture, bool razes) {
		City other = Burden();
		attacker.cities.RemoveAt(attacker.cities.Count - 1);
		foreach (City city in victim.cities.Concat(attacker.cities)) WithoutCulture(city);
		attacker.cities[0].perPlayerCulture[attacker] = 1000;
		other.perPlayerCulture[victim] = culture;
		C7GameData.GameData.rng = new HighRolls();
		Assert.Equal(razes, Razes(other));
	}

	private class HighRolls : System.Random {
		public override int Next(int maxValue) => maxValue - 1;
	}

	[Fact]
	public async System.Threading.Tasks.Task AnAIThatMarchesInMayRazeTheCity() {
		EngineStorage.animationsEnabled = false;
		City other = Burden();
		attacker.isHuman = false;
		Tile location = other.location;
		location.unitsOnTile.ToList().ForEach(u => gameData.RemoveUnit(u));
		attacker.DeclareWarOn(victim, 0);
		Tile next = location.neighbors.Values.First(t => t.IsLand() && t.cityAtTile == null && t.unitsOnTile.Count == 0);
		MapUnit warrior = gameData.SpawnUnit(attacker, gameData.unitPrototypes.Find(p => p.name == "Warrior"), next);
		warrior.OnBeginTurn();

		await warrior.Move(next.DirectionTo(location));

		Assert.DoesNotContain(other, gameData.cities);
		// Three citizens, less the one lost to the assault, give one captive.
		Assert.Single(location.unitsOnTile, u => u.nationality == victim.civilization && u.owner == attacker);
	}

	// The workers and artillery in a city surrender to whoever takes it, as
	// they do in the open; what can't defend it on land and can't be taken,
	// the ships and planes in port, is lost with it.
	[Fact]
	public async System.Threading.Tasks.Task TheUnitsInATakenCityAreCapturedOrLost() {
		EngineStorage.animationsEnabled = false;
		var (_, other) = VictimWithTwoCities();
		Tile location = other.location;
		location.unitsOnTile.Where(u => u.owner == victim).ToList().ForEach(u => gameData.RemoveUnit(u));
		UnitPrototype Proto(string name) => gameData.unitPrototypes.Find(p => p.name == name);
		MapUnit guard = gameData.SpawnUnit(victim, Proto("Warrior"), location);
		guard.hitPointsRemaining = 1;
		MapUnit worker = gameData.SpawnUnit(victim, Proto("Worker"), location);
		MapUnit catapult = gameData.SpawnUnit(victim, Proto("Catapult"), location);
		MapUnit plane = gameData.SpawnUnit(victim, Proto("Fighter"), location);
		attacker.knownTechs.Add(Proto("Catapult").requiredTech.id);
		attacker.DeclareWarOn(victim, 0);
		Tile next = location.neighbors.Values.First(t => t.IsLand() && t.cityAtTile == null);
		MapUnit warrior = gameData.SpawnUnit(attacker, Proto("Warrior"), next);
		warrior.OnBeginTurn();
		// BeginTurn clamps health. Give the attacker the test advantage afterwards.
		warrior.hitPointsRemaining = 1000;

		await warrior.Move(next.DirectionTo(location));
		Assert.Equal(location, warrior.location);
		CityInteractions.CaptureCity(attacker, other);

		Assert.Equal(attacker, other.owner);
		Assert.DoesNotContain(guard, gameData.mapUnits);
		Assert.Equal(attacker, worker.owner);
		Assert.Contains(worker, location.unitsOnTile);
		Assert.Equal(attacker, catapult.owner);
		Assert.DoesNotContain(plane, gameData.mapUnits);
		Assert.All(location.unitsOnTile, u => Assert.Equal(attacker, u.owner));
	}

	// An undefended city next to a unit of ours, as in Conquests' check of an
	// order to move (Civ3Conquests.exe 0x5b59e0).
	private (City city, MapUnit unit) NextToAnEmptyCity(string unitName, bool war = true) {
		EngineStorage.animationsEnabled = false;
		var (_, other) = VictimWithTwoCities();
		Tile location = other.location;
		location.unitsOnTile.ToList().ForEach(u => gameData.RemoveUnit(u));
		if (war) attacker.DeclareWarOn(victim, 0);
		Tile next = location.neighbors.Values.First(t => t.IsLand() && t.cityAtTile == null && t.unitsOnTile.Count == 0);
		MapUnit unit = gameData.SpawnUnit(attacker, gameData.unitPrototypes.Find(p => p.name == unitName), next);
		attacker.tileKnowledge.AddTileToKnown(next, recomputeActiveTiles: true);
		unit.OnBeginTurn();
		return (other, unit);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async System.Threading.Tasks.Task ADefenseValueAloneDoesNotTakeAnEmptyCity(bool war) {
		var (city, unit) = NextToAnEmptyCity("Warrior", war);
		Tile from = unit.location;
		unit.unitType.attack = 0;
		Assert.True(unit.IsCombatUnit());

		Assert.False(unit.CanEnterForcefully(city.location, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.NoticeCity, intent);
		await unit.Move(from.DirectionTo(city.location));
		Assert.Equal(from, unit.location);
		Assert.Equal(victim, city.owner);

		// With any attack value it can, or may declare war to do it.
		unit.unitType.attack = 1;
		Assert.True(unit.CanEnterForcefully(city.location, out intent));
		Assert.Equal(war ? MapUnit.Intent.Fight : MapUnit.Intent.WarDeclaration, intent);
	}

	[Fact]
	public void AUnitWithoutAnAttackValueCannotEnterASquareWithForeignUnits() {
		var (city, unit) = NextToAnEmptyCity("Warrior");
		Tile target = unit.location.neighbors.Values.First(t => t.IsLand() && t.cityAtTile == null && t.unitsOnTile.Count == 0);
		gameData.SpawnUnit(victim, gameData.unitPrototypes.Find(p => p.name == "Worker"), target);
		unit.unitType.attack = 0;
		Assert.False(unit.CanEnterForcefully(target, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.NoticeUnit, intent);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async System.Threading.Tasks.Task AfterAnAttackOnlyBlitzTakesAnEmptyCity(bool blitz) {
		var (city, unit) = NextToAnEmptyCity("Horseman");
		Tile from = unit.location;
		TileDirection direction = from.DirectionTo(city.location);
		unit.unitType.blitz = blitz;
		unit.hasAttackedThisTurn = true;
		float moves = unit.movementPoints.remaining;

		Assert.True(await unit.Move(direction));
		if (blitz) {
			Assert.Equal(city.location, unit.location);
			return;
		}
		Assert.Equal(from, unit.location);
		Assert.Equal(moves, unit.movementPoints.remaining);

		unit.OnBeginTurn();
		await unit.Move(direction);
		Assert.Equal(city.location, unit.location);
	}

	// The limit is on taking a city, not on moving after a fight.
	[Fact]
	public async System.Threading.Tasks.Task AfterAnAttackAUnitStillEntersOurOwnCity() {
		var (city, unit) = NextToAnEmptyCity("Horseman");
		CityInteractions.CaptureCity(attacker, city);
		unit.hasAttackedThisTurn = true;
		await unit.Move(unit.location.DirectionTo(city.location));
		Assert.Equal(city.location, unit.location);
	}
}
