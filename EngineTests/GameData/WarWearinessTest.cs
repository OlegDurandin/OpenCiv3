using C7Engine;
using C7GameData;
using C7GameData.Save;
using Xunit;

namespace EngineTests.GameData;

public class WarWearinessTest {
	private readonly C7GameData.GameData gameData;
	private readonly Player us;
	private readonly Player them;

	public WarWearinessTest() {
		gameData = new C7GameData.GameData() {
			gameDifficulty = new Difficulty(),
			rules = new Rules() { DefaultDealDuration = 20 },
		};
		EngineStorage.InitializeGameDataForTests(gameData);
		us = MakePlayer("us", 1, warWeariness: 1);
		them = MakePlayer("them", 2, warWeariness: 0);
		gameData.players.Add(us);
		gameData.players.Add(them);
		us.EnsureRelationshipExists(them);
	}

	private static Player MakePlayer(string name, int number, int warWeariness) {
		return new Player() {
			id = ID.FromString($"Player-{number}"),
			civilization = new Civilization(name),
			government = new Government() { name = name, warWeariness = warWeariness },
		};
	}

	private void DeclareWar(Player aggressor, Player defender) {
		PlayerRelationship.DeclareWar(aggressor, defender, sneakAttack: false, currentTurn: 0, refuseContactUntilTurn: 0);
	}

	private PlayerRelationship OurRelationship => us.playerRelationships[them.id];

	private City MakeCity(int citizens, bool policeStation = false) {
		Tile tile = new(ID.None("tile"));
		City city = new(tile, us, "Weary Town", ID.None("city"));
		us.cities.Add(city);
		for (int i = 0; i < citizens; ++i) {
			city.residents.Add(new CityResident());
		}
		if (policeStation) {
			SaveBuilding save = new() { name = "Police Station" };
			save.flags.Add(SaveBuilding.Flag.ReducesWarWeariness);
			city.AddBuilding(new Building(save, gameData));
		}
		return city;
	}

	[Fact]
	public void QuietWarDoesNotGrowAndEachSideCountsOnlyItsOwnIncursion() {
		DeclareWar(us, them);
		WarWeariness.AccumulateTurn(us, gameData);
		Assert.Equal(0, OurRelationship.warWearinessPoints);
		var tile = new Tile(ID.None("tile")) { owningCity = new City { owner = them } };
		us.units.Add(new MapUnit(ID.FromString("unit-1")) { owner = us, location = tile });
		us.units.Add(new MapUnit(ID.FromString("unit-2")) { owner = us, location = tile });
		WarWeariness.AccumulateTurn(us, gameData);
		WarWeariness.AccumulateTurn(them, gameData);
		Assert.Equal(1, OurRelationship.warWearinessPoints);
		Assert.Equal(-30, them.playerRelationships[us.id].warWearinessPoints);
	}

	[Fact]
	public void DefendersPayForEveryBattleButAttackersOnlyForDefeat() {
		DeclareWar(us, them);
		WarWeariness.OnBattle(us, them, false);
		Assert.Equal(0, OurRelationship.warWearinessPoints);
		WarWeariness.OnBattle(us, them, true);
		Assert.Equal(2, OurRelationship.warWearinessPoints);
		Assert.Equal(-26, them.playerRelationships[us.id].warWearinessPoints);
	}

	[Fact]
	public void ADeclarationBoostsMoraleEvenUnderDespotismUnlessProvoked() {
		var city = MakeCity(9);
		us.government.warWeariness = 0;
		DeclareWar(them, us);
		Assert.Equal(2, WarWeariness.HappyCitizens(city));
		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);
		Assert.Equal(0, WarWeariness.HappyCitizens(city));
		PlayerRelationship.DeclareWar(them, us, false, 1, 5, provoked: true);
		Assert.Equal(0, WarWeariness.HappyCitizens(city));
	}

	[Fact]
	public void PeaceStopsUnrestButAWarResumedTooSoonRestoresIt() {
		DeclareWar(us, them);
		OurRelationship.warWearinessPoints = 121;
		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);
		Assert.Equal(0, WarWeariness.UnhappyPercent(us));
		WarWeariness.AccumulateTurn(us, gameData);
		Assert.Equal(113, OurRelationship.warWearinessPoints);
		DeclareWar(them, us);
		Assert.Equal(83, OurRelationship.warWearinessPoints);
		Assert.Equal(50, WarWeariness.UnhappyPercent(us));
	}

	[Theory]
	[InlineData(0, 130, 0)]
	[InlineData(1, 30, 0)]
	[InlineData(1, 31, 25)]
	[InlineData(1, 60, 25)]
	[InlineData(1, 61, 50)]
	[InlineData(1, 91, 50)]
	[InlineData(1, 120, 50)]
	[InlineData(1, 121, 100)]
	[InlineData(2, 31, 50)]
	[InlineData(2, 61, 100)]
	public void GovernmentThresholds(int level, int points, int percent) {
		DeclareWar(us, them);
		us.government.warWeariness = level;
		OurRelationship.warWearinessPoints = points;
		Assert.Equal(percent, WarWeariness.UnhappyPercent(us));
		Assert.Equal(10 * percent / 100, WarWeariness.UnhappyCitizens(MakeCity(10)));
	}

	[Fact]
	public void SeparateFrontsRoundBeforeTheyAreAdded() {
		var third = MakePlayer("third", 3, 0);
		gameData.players.Add(third);
		us.EnsureRelationshipExists(third);
		DeclareWar(us, them);
		DeclareWar(us, third);
		OurRelationship.warWearinessPoints = us.playerRelationships[third.id].warWearinessPoints = 30;
		var city = MakeCity(7);
		Assert.Equal(0, WarWeariness.UnhappyCitizens(city));
		WarWeariness.OnLoss(us, third);
		WarWeariness.OnLoss(us, them);
		Assert.Equal(2, WarWeariness.UnhappyCitizens(city));
		Assert.Equal(25, WarWeariness.UnhappyPercent(us, OurRelationship));
	}

	[Fact]
	public void PoliceStationRelievesAQuarterOfTheCity() {
		DeclareWar(us, them);
		OurRelationship.warWearinessPoints = 121;
		Assert.Equal(6, WarWeariness.UnhappyCitizens(MakeCity(8, policeStation: true)));
	}

	[Fact]
	public void LargeCityLossCrossesTheFirstThresholdOnePointSooner() {
		DeclareWar(us, them);
		WarWeariness.OnCityLost(MakeCity(1), them);
		Assert.Equal(16, OurRelationship.warWearinessPoints);
		WarWeariness.OnCityLost(MakeCity(2), them);
		Assert.Equal(33, OurRelationship.warWearinessPoints);
	}

	[Fact]
	public void HighWearinessCanForceAnarchyOncePerTransition() {
		DeclareWar(us, them);
		gameData.map = new GameMap { optimalNumberOfCities = 20 };
		MakeCity(0).location.map = gameData.map;
		us.civilization.traits.Add(Civilization.Trait.Religious);
		us.government.warWeariness = 2;
		var anarchy = new Government { name = "Anarchy", transitionType = true };
		gameData.governments.Add(anarchy);
		OurRelationship.warWearinessPoints = 90;
		Assert.False(WarWeariness.WouldRevolt(us, us.government, gameData));
		// This turn's points come too late for a collapse.
		WarWeariness.DoTurn(us, gameData);
		Assert.NotSame(anarchy, us.government);
		OurRelationship.warWearinessPoints = 92;
		WarWeariness.DoTurn(us, gameData);
		Assert.Same(anarchy, us.government);
		// The cities have had their turn, so both turns of anarchy are to come.
		int end = gameData.turn + 2;
		Assert.Equal(end, us.inAnarchyUntilTurn);
		++gameData.turn;
		WarWeariness.DoTurn(us, gameData);
		Assert.Equal(end, us.inAnarchyUntilTurn);
	}

	// Conquests averages the wars over everyone we know (0x500850).
	[Theory]
	[InlineData(91, 0, 0, true)]
	[InlineData(181, 1, 0, false)]
	[InlineData(182, 1, 0, true)]
	[InlineData(181, 0, 1, true)]
	public void AGovernmentFallsToTheAverageWearinessOverEveryoneWeKnow(int points, int friends, int dead, bool falls) {
		us.government.warWeariness = 2;
		DeclareWar(us, them);
		OurRelationship.warWearinessPoints = points;
		for (int i = 0; i < friends + dead; i++) {
			Player other = MakePlayer("other", 3 + i, warWeariness: 0);
			gameData.players.Add(other);
			us.EnsureRelationshipExists(other);
			// Old grudges don't count in peace.
			us.playerRelationships[other.id].warWearinessPoints = 500;
			other.defeated = i >= friends;
		}
		// Someone we never met.
		gameData.players.Add(MakePlayer("stranger", 9, warWeariness: 0));
		Assert.Equal(falls, WarWeariness.WouldRevolt(us, us.government, gameData));
		us.government.warWeariness = 1;
		Assert.False(WarWeariness.WouldRevolt(us, us.government, gameData));
	}
}
