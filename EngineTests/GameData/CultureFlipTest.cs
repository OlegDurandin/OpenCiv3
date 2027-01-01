using System;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's cultural conversion: a city can defect to a civilization of greater
// culture. The rules are those of Conquests (Civ3Conquests.exe, 0x4b2960 and
// 0x5633c0), see CultureFlip.
public class CultureFlipTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player us;
	private readonly Player them;
	private readonly City ourCapital;
	private readonly City theirCapital;
	// Their city near our capital, the one that may come over to us.
	private readonly City border;
	private readonly Random originalRng = C7GameData.GameData.rng;

	private class FixedRandom(double value) : Random {
		public override double NextDouble() => value;
		public override int Next(int maxValue) => Math.Min(maxValue - 1, (int)(value * maxValue));
	}

	public CultureFlipTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		// Engine message queue is static; parallelization is disabled repo-wide (XunitSettings.cs)
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		us = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		them = gameData.players.First(p => p != us && !p.isHuman && !p.isBarbarians);

		ourCapital = Found(us, _ => true);
		// The first city a player founds is its capital.
		theirCapital = Found(them, t => t.DistanceTo(ourCapital.location) >= 16);
		border = Found(them, t => t.DistanceTo(ourCapital.location) == 4 && t.DistanceTo(theirCapital.location) >= 12);
		Assert.True(ourCapital.IsCapital());
		Assert.False(border.IsCapital());
		Assert.True(theirCapital.IsCapital());
		// Cultures are equal and the border city is out of our borders, so that
		// each test adds only what it is about.
		SetCulture(ours: 99, theirs: 99);
		foreach (City city in gameData.cities) city.turnsSafeFromFlips = 0;
		foreach (Tile tile in Radius(border)) tile.owningCity = border;
	}

	private static Tile[] Radius(City city) => city.location
		.GetTilesWithinRankDistance(city.owner.rules.MaxRankOfWorkableTiles).Where(t => t != city.location).ToArray();

	private void SetCulture(int ours, int theirs) {
		ourCapital.perPlayerCulture[us] = ours;
		theirCapital.perPlayerCulture[them] = theirs;
		border.perPlayerCulture[them] = 0;
	}

	// The chance is a whole number of points over the divisor.
	private int Divisor => Math.Clamp(2000 * border.location.RankDistanceTo(ourCapital.location)
		/ border.location.RankDistanceTo(theirCapital.location), 500, 8000);
	private void AssertPoints(int expected) => Assert.Equal((double)expected / Divisor, Chance(), 9);

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
		EngineStorage.messagesToUI.Clear();
	}

	private City Found(Player owner, Func<Tile, bool> where) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.unitsOnTile.Count == 0 && t.cityAtTile == null)
			.Where(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 3))
			.First(where);
		return CityInteractions.BuildCity(site, owner, $"City {gameData.cities.Count}");
	}

	private void AddForeigners(City city, Player nationality, int count) {
		for (int i = 0; i < count; ++i) {
			city.AddCitizen(new CityResident {
				nationality = nationality.civilization,
				city = city,
				citizenType = gameData.citizenTypes.Find(x => x.IsDefaultCitizen),
			});
		}
	}

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		MapUnit unit = gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(u => u.name == unitName), tile);
		unit.OnBeginTurn();
		return unit;
	}

	private double Chance() => CultureFlip.Chance(border, us);

	[Theory]
	[InlineData(0, 0, 0)]
	[InlineData(0, 2, 0)]
	[InlineData(0, 3, 1)]
	[InlineData(3, 2, 3)]
	[InlineData(3, 6, 7)]
	[InlineData(3, 12, 10)]
	[InlineData(15, 0, 10)]
	public void CitizensAndSquaresBeyondTwoAddUpToTen(int citizens, int squares, int points) {
		AddForeigners(border, us, citizens);
		foreach (Tile tile in Radius(border).Take(squares)) tile.owningCity = ourCapital;
		AssertPoints(points);
	}

	[Theory]
	[InlineData(99, 99, 3)]
	[InlineData(199, 99, 6)]
	[InlineData(149, 99, 4)] // 4.5
	[InlineData(0, 99, 0)]
	[InlineData(399, 99, 12)]
	[InlineData(100_000, 99, 12)]
	[InlineData(0, 0, 3)]
	public void TheCultureRatioIsCappedAtFour(int ours, int theirs, int points) {
		AddForeigners(border, us, 3);
		SetCulture(ours, theirs);
		AssertPoints(points);
	}

	[Fact]
	public void DisorderDoublesThePointsAndWeLoveTheKingDayHalvesThem() {
		AddForeigners(border, us, 3);
		border.isInCivilDisorder = true;
		AssertPoints(6);

		border.isInCivilDisorder = false;
		border.celebratingWeLoveTheKingDay = true;
		AssertPoints(1);
	}

	[Fact]
	public void MoreCultureInTheCityDoublesThePoints() {
		AddForeigners(border, us, 2);
		border.perPlayerCulture[us] = 0;
		AssertPoints(2);
		border.perPlayerCulture[us] = 1;
		AssertPoints(4);
	}

	[Theory]
	[InlineData("Spearman", 1)]
	[InlineData("Worker", 0)]
	[InlineData("Catapult", 0)]
	[InlineData("Galley", 0)]
	public void LandUnitsThatFightTakeAwayAPointEach(string unit, int taken) {
		AddForeigners(border, us, 5);
		Spawn(them, unit, border.location);
		AssertPoints(5 - taken);
		Spawn(them, unit, border.location);
		AssertPoints(5 - 2 * taken);
	}

	[Fact]
	public void TheGarrisonCountsByTheOwnersDifficulty() {
		AddForeigners(border, us, 7);
		Spawn(them, "Spearman", border.location);
		them.PersonalDifficulty(gameData).MilitaryLaw = 3;
		AssertPoints(4);
		Spawn(them, "Spearman", border.location);
		Spawn(them, "Spearman", border.location);
		Assert.Equal(0, Chance());
	}

	[Fact]
	public void AnArmyCountsBesideItsUnits() {
		UnitPrototype prototype = gameData.unitPrototypes.First(u => u.name == "Army");
		MapUnit army = gameData.SpawnUnit(them, prototype, border.location);
		Assert.Equal(0, CultureFlip.Garrison(border));
		for (int i = 0; i < 2; ++i) Spawn(them, "Spearman", border.location).loadedOnUnitId = army.id;
		Assert.Equal(3, CultureFlip.Garrison(border));
	}

	[Fact]
	public void TheLossOfTheCapitalAddsFortyPercentForOneTurn() {
		AddForeigners(border, us, 3);
		Player third = gameData.players.First(p => p != us && p != them && !p.isBarbarians);
		// The palace moves to the only city left, so found another.
		City heart = Found(them, t => t.DistanceTo(theirCapital.location) <= 6);
		heart.residents.Clear();
		AddForeigners(heart, them, 12);
		CityInteractions.CaptureCity(third, theirCapital);
		Assert.True(them.justLostCapital);
		Assert.True(heart.IsCapital());

		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);
		Assert.True(loaded.players.Single(p => p.id == them.id).justLostCapital);

		border.turnsSafeFromFlips = 0;
		SetCulture(99, 99);
		heart.perPlayerCulture[them] = 99;
		double divisor = Math.Clamp(2000 * border.location.RankDistanceTo(ourCapital.location)
			/ border.location.RankDistanceTo(heart.location), 500, 8000);
		Assert.Equal(4 / divisor, Chance(), 9); // 3 * 1.4 = 4.2
		C7GameData.GameData.rng = new FixedRandom(.999);
		CultureFlip.CheckAllCities(gameData).Wait();
		Assert.False(them.justLostCapital);
		Assert.Equal(3 / divisor, Chance(), 9);
	}

	[Fact]
	public void WithoutACapitalOnEitherSideTheDistanceDoesNotMatter() {
		AddForeigners(border, us, 4);
		Assert.NotEqual(2000, Divisor);
		ourCapital.capital = false;
		ourCapital.constructed_buildings.RemoveAll(b => b.building.isCenterOfEmpire);
		Assert.False(ourCapital.IsCapital());
		Assert.Equal(4 / 2000d, Chance(), 9);
	}

	[Fact]
	public void ReturningCitizensResumeWorkWithoutAGarrison() {
		AddForeigners(border, us, 1);
		CityResident returning = border.residents.Last();
		CityResident foreign = border.residents.First();
		Resistance.StartResisting(returning);
		Resistance.StartResisting(foreign);

		CityInteractions.FlipCity(border, us);

		Assert.False(returning.isResisting);
		Assert.Same(returning, returning.tileWorked.personWorkingTile);
		Assert.True(foreign.isResisting);
		Assert.Equal(0, CultureFlip.Garrison(border));
	}

	[Fact]
	public void ACapitalNeverFlips() {
		AddForeigners(theirCapital, us, 10);
		Assert.Equal(0, CultureFlip.Chance(theirCapital, us));
	}

	[Fact]
	public void BarbariansNeverTakeACity() {
		Player barbarians = gameData.players.First(p => p.isBarbarians);
		AddForeigners(border, barbarians, 5);
		Assert.Equal(0, CultureFlip.Chance(border, barbarians));
	}

	[Fact]
	public async Task AFlippedCityChangesHandsAndItsGarrisonIsLost() {
		AddForeigners(border, us, 4);
		MapUnit spearman = Spawn(them, "Spearman", border.location);
		Building granary = gameData.Buildings.Find(b => b.name == "Granary");
		border.AddBuilding(granary);
		int size = border.residents.Count;

		C7GameData.GameData.rng = new FixedRandom(0);
		await CultureFlip.CheckAllCities(gameData);

		Assert.Equal(us, border.owner);
		Assert.Contains(border, us.cities);
		Assert.DoesNotContain(border, them.cities);
		Assert.DoesNotContain(spearman, gameData.mapUnits);
		Assert.Contains(border.constructed_buildings, cb => cb.building == granary);
		Assert.Equal(size, border.residents.Count);
		Assert.Equal(them, theirCapital.owner);
		Assert.Equal(us, ourCapital.owner);
	}

	[Fact]
	public async Task NothingFlipsWhenTheRollFails() {
		AddForeigners(border, us, 4);
		Assert.Equal(4d / Divisor, Chance(), 9);

		C7GameData.GameData.rng = new FixedRandom((4 + .5) / Divisor);
		await CultureFlip.CheckAllCities(gameData);
		Assert.Equal(them, border.owner);
	}

	[Fact]
	public async Task ConversionsCanBeTurnedOff() {
		AddForeigners(border, us, 4);
		gameData.rules.AllowCulturalConversions = false;
		Assert.Equal(0, Chance());
		C7GameData.GameData.rng = new FixedRandom(0);
		await CultureFlip.CheckAllCities(gameData);
		Assert.Equal(them, border.owner);
	}

	[Fact]
	public void TheHumanHearsAboutAGainedAndALostCity() {
		Player human = gameData.players.First(p => p.isHuman);
		Found(human, t => t.DistanceTo(ourCapital.location) >= 6);
		City humanCity = Found(human, t => t.DistanceTo(ourCapital.location) >= 6);
		humanCity.perPlayerCulture[human] = border.perPlayerCulture[them] = 10;
		CityInteractions.FlipCity(humanCity, us);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgCityFlipped f && f.controllerId == human.id && !f.gained && f.cityName == humanCity.name);

		CityInteractions.FlipCity(border, human);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgCityFlipped f && f.controllerId == human.id && f.gained && f.cityName == border.name);
	}

	private Player Third => gameData.players.First(p => p != us && p != them && !p.isHuman && !p.isBarbarians);

	// Rolls a given number of points, whatever the divisor.
	private class Dice(params int[] rolls) : Random {
		private int next;
		public override int Next(int maxValue) => next < rolls.Length ? rolls[next++] : maxValue - 1;
		public override double NextDouble() => .999;
	}

	[Fact]
	public async Task EveryCivilizationRollsOnItsOwn() {
		Player third = Third;
		Found(third, t => t.DistanceTo(border.location) >= 6);
		border.turnsSafeFromFlips = 0;
		AddForeigners(border, us, 4);
		AddForeigners(border, third, 2);
		third.cities[0].perPlayerCulture[third] = 99;
		Player[] order = gameData.players.Where(p => p == us || p == third).ToArray();

		// The first misses by one point, the second, however unlikely, wins.
		C7GameData.GameData.rng = new Dice(order[0] == us ? 4 : 2, 0);
		await CultureFlip.CheckAllCities(gameData);
		Assert.Equal(order[1], border.owner);
	}

	[Fact]
	public async Task ACityThatChangedHandsIsSafeForAWhileAndSoAreItsNeighbors() {
		City neighbor = Found(them, t => t.RankDistanceTo(border.location) is 3 or 4);
		City far = Found(them, t => t.DistanceTo(border.location) > 8);
		City ours = Found(us, t => t.RankDistanceTo(border.location) is 3 or 4);
		Assert.Equal(10, far.turnsSafeFromFlips); // Just founded.
		foreach (City city in gameData.cities) city.turnsSafeFromFlips = 0;
		border.perPlayerCulture[them] = 10;
		CityInteractions.FlipCity(border, us);
		Assert.Equal(10, border.turnsSafeFromFlips);
		Assert.Equal(10, neighbor.turnsSafeFromFlips);
		Assert.Equal(0, far.turnsSafeFromFlips);
		Assert.Equal(0, ours.turnsSafeFromFlips);

		// Conquest protects the city for one turn, its neighbors keep the longer term.
		CityInteractions.CaptureCity(them, border);
		Assert.Equal(1, border.turnsSafeFromFlips);
		Assert.Equal(10, neighbor.turnsSafeFromFlips);
		Assert.Equal(1, ours.turnsSafeFromFlips);

		AddForeigners(border, us, 5);
		C7GameData.GameData.rng = new FixedRandom(0);
		await CultureFlip.CheckAllCities(gameData);
		Assert.Equal(them, border.owner);
		await CultureFlip.CheckAllCities(gameData);
		Assert.Equal(us, border.owner);

		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);
		Assert.Equal(10, loaded.cities.Single(c => c.id == border.id).turnsSafeFromFlips);
	}

	[Fact]
	public void AFlippedCityLosesItsStoresAndCultureBuildingsAndBringsGold() {
		AddForeigners(border, us, 2);
		Building temple = gameData.Buildings.Find(b => b.name == "Temple");
		Building barracks = gameData.Buildings.Find(b => b.name == "Barracks");
		Building wonder = gameData.Buildings.First(b => b.IsGreatWonder());
		foreach (Building building in new[] { temple, barracks, wonder }) border.AddBuilding(building);
		border.foodStored = 7;
		border.SetStoredShields(9);
		border.turnsOfUnhappinessDueToPopRushing = 15;
		border.turnsOfUnhappinessDueToDrafting = 7;
		them.gold = 100;
		us.gold = 10;
		int size = border.residents.Count;

		CityInteractions.FlipCity(border, us);

		Assert.Equal(new[] { barracks, wonder }, border.constructed_buildings.Select(b => b.building)
			.Where(b => b == temple || b == barracks || b == wonder));
		Assert.Equal((0, 0), (border.foodStored, border.shieldsStored));
		Assert.Equal((7, 3), (border.turnsOfUnhappinessDueToPopRushing, border.turnsOfUnhappinessDueToDrafting));
		// Half of an equal share of two cities.
		Assert.Equal((75, 35), (them.gold, us.gold));
		Assert.Equal(size, border.residents.Count);
	}

	[Theory]
	[InlineData(false, false, 2)]
	[InlineData(true, false, 3)]
	[InlineData(false, true, 3)]
	public void ACitizenLeavesACityWithNothingInCommonWithItsNewOwner(bool citizen, bool culture, int left) {
		border.residents.Clear();
		AddForeigners(border, them, citizen ? 2 : 3);
		if (citizen) AddForeigners(border, us, 1);
		if (culture) border.perPlayerCulture[us] = 1;
		CityInteractions.FlipCity(border, us);
		Assert.Equal(left, border.residents.Count);
	}

	// A town too small to outlive a conquest doesn't outlive this either.
	[Theory]
	[InlineData(9, false)]
	[InlineData(10, true)]
	public void ATownOfOneWithoutWiderBordersIsLostWhenItDefects(int culture, bool survives) {
		border.residents.Clear();
		AddForeigners(border, them, 1);
		border.perPlayerCulture[them] = culture;
		CityInteractions.FlipCity(border, us);
		Assert.Equal(survives, gameData.cities.Contains(border));
		Assert.Equal(survives, us.cities.Contains(border));
		Assert.DoesNotContain(border, them.cities);
	}

	[Theory]
	[InlineData(1, 1, 100)]
	[InlineData(6, 4, 12)]
	[InlineData(7, 4, 18)]
	[InlineData(13, 4, 25)]
	public void ACityBringsAnEqualShareOfTheGoldBySize(int size, int cities, int gold) {
		while (them.cities.Count < cities) Found(them, _ => true);
		them.cities.RemoveAll(c => them.cities.IndexOf(c) >= cities && c != border);
		if (cities == 1) them.cities.RemoveAll(c => c != border);
		border.residents.Clear();
		AddForeigners(border, them, size);
		them.gold = 100;
		Assert.Equal(cities, them.cities.Count);
		Assert.Equal(gold, border.goldOnDestruction);
	}

	[Fact]
	public void AnOverstretchedAIWantsOnlyItsOwnPeopleAndUsefulWonders() {
		PlayerRelationship.TryGetRelationship(us, them, out PlayerRelationship relationship);
		gameData.map.optimalNumberOfCities = 1;
		while (us.cities.Count < 2 * us.GetAdjustedOptimalCityNumber(gameData)) Found(us, _ => true);
		if (!PlayerRelationship.AtWar(us, them)) {
			Assert.False(CultureFlip.AIAccepts(border, us, gameData));
			AddForeigners(border, us, 1);
			Assert.True(CultureFlip.AIAccepts(border, us, gameData));
			border.residents.RemoveAll(r => r.nationality == us.civilization);

			Building wonder = gameData.Buildings.First(b => b.IsGreatWonder() && b.renderedObsoleteBy != null);
			border.AddBuilding(wonder);
			Assert.True(CultureFlip.AIAccepts(border, us, gameData));
			us.knownTechs.Add(wonder.renderedObsoleteBy.id);
			Assert.False(CultureFlip.AIAccepts(border, us, gameData));
			border.constructed_buildings.Single(b => b.building == wonder).builtByPlayer = us;
			Assert.True(CultureFlip.AIAccepts(border, us, gameData));
			border.RemoveBuilding(border.constructed_buildings.Single(b => b.building == wonder));
		}
		us.cities.RemoveAt(us.cities.Count - 1);
		Assert.True(CultureFlip.AIAccepts(border, us, gameData));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task TheHumanDecidesWhetherToTakeTheCity(bool accept) {
		Player human = gameData.players.First(p => p.isHuman);
		Found(human, t => t.DistanceTo(border.location) >= 6).perPlayerCulture[human] = 99;
		border.turnsSafeFromFlips = 0;
		AddForeigners(border, human, 4);
		C7GameData.GameData.rng = new Dice(0);

		Task check = CultureFlip.CheckAllCities(gameData);
		Assert.False(check.IsCompleted);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgCityWantsToJoin w && w.humanPlayer == human && w.cityName == border.name);
		new MsgCityWantsToJoinAnswer(accept).send();
		EngineStorage.ProcessNextMessageToEngine();
		await check.WaitAsync(TimeSpan.FromSeconds(10));

		Assert.Equal(accept ? human : them, border.owner);
		// The question has already told the news.
		Assert.DoesNotContain(EngineStorage.messagesToUI, m => m is MsgCityFlipped);
	}
}
