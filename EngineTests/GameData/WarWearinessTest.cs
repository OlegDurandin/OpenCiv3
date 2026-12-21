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
	public void AggressorAccumulatesPointsEachTurn() {
		DeclareWar(us, them);

		WarWeariness.AccumulateTurn(us, gameData);
		WarWeariness.AccumulateTurn(them, gameData);

		Assert.Equal(WarWeariness.POINTS_PER_TURN_AS_AGGRESSOR, OurRelationship.warWearinessPoints);
		Assert.Equal(0, them.playerRelationships[us.id].warWearinessPoints);
	}

	[Fact]
	public void BattlesAddPointsToBothSides() {
		DeclareWar(us, them);

		WarWeariness.OnBattle(us, them);

		Assert.Equal(WarWeariness.POINTS_PER_BATTLE, OurRelationship.warWearinessPoints);
		Assert.Equal(WarWeariness.POINTS_PER_BATTLE, them.playerRelationships[us.id].warWearinessPoints);
	}

	[Fact]
	public void BeingDeclaredOnHalvesPoints() {
		DeclareWar(us, them);
		them.playerRelationships[us.id].warWearinessPoints = 10;
		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);
		them.playerRelationships[us.id].warWearinessPoints = 10;

		DeclareWar(us, them);

		Assert.Equal(5, them.playerRelationships[us.id].warWearinessPoints);
	}

	[Fact]
	public void PeaceEndsWarWeariness() {
		DeclareWar(us, them);
		OurRelationship.warWearinessPoints = 50;

		PlayerRelationship.SignPeaceAfterWar(us, them, gameData);

		Assert.Equal(0, OurRelationship.warWearinessPoints);
		Assert.Equal(0, WarWeariness.UnhappyPercent(us));
	}

	[Fact]
	public void PointsAboveToleranceMakeCitizensUnhappy() {
		DeclareWar(us, them);
		OurRelationship.warWearinessPoints = WarWeariness.TOLERATED_POINTS + 30;

		Assert.Equal(30, WarWeariness.UnhappyPercent(us));
		Assert.Equal(3, WarWeariness.UnhappyCitizens(MakeCity(citizens: 10)));
	}

	[Fact]
	public void HighWarWearinessGovernmentDoublesTheEffect() {
		DeclareWar(us, them);
		us.government.warWeariness = 2;
		OurRelationship.warWearinessPoints = WarWeariness.TOLERATED_POINTS + 30;

		Assert.Equal(60, WarWeariness.UnhappyPercent(us));
	}

	[Fact]
	public void GovernmentWithoutWarWearinessIsUnaffected() {
		DeclareWar(us, them);
		us.government.warWeariness = 0;
		OurRelationship.warWearinessPoints = 1000;

		Assert.Equal(0, WarWeariness.UnhappyPercent(us));
	}

	[Fact]
	public void PoliceStationHalvesWarWeariness() {
		DeclareWar(us, them);
		OurRelationship.warWearinessPoints = WarWeariness.TOLERATED_POINTS + 40;

		Assert.Equal(2, WarWeariness.UnhappyCitizens(MakeCity(citizens: 10, policeStation: true)));
	}
}
