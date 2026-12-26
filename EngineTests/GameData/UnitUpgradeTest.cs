using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's unit upgrade: in a city with a Barracks (Harbor for ships, Airport
// for planes) that can build the new unit, for (new shields - old shields) x
// RULE "Upgrade Cost" (3) gold, halved by Leonardo's Workshop.
public class UnitUpgradeTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly City city;

	public UnitUpgradeTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		Tile site = gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.neighbors.Values.All(n => !n.HasCity()));
		city = CityInteractions.BuildCity(site, human, "Armoury");
		human.gold = 1000;
	}

	private UnitPrototype Proto(string name) => gameData.unitPrototypes.Find(u => u.name == name);
	private Building BuildingNamed(string name) => gameData.Buildings.Find(b => b.name == name);

	private void Learn(params string[] techs) {
		foreach (string t in techs) {
			human.knownTechs.Add(gameData.techs.Find(x => x.Name == t).id);
		}
	}

	private MapUnit Spawn(string unitName) {
		gameData.SpawnUnit(human, Proto(unitName), city.location);
		MapUnit unit = human.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void SpearmanFollowsRussianUpgradesRegardlessOfSaveOrder(bool reverse) {
		human.civilization = gameData.civilizations.Single(c => c.name == "Russia");
		var spear = Proto("Spearman");
		if (reverse)
			spear.upgradesTo.Reverse();
		var iron = gameData.Resources.Single(r => r.Key == "Iron");
		var saltpeter = gameData.Resources.Single(r => r.Key == "Saltpeter");

		Learn("Bronze Working", "Feudalism");
		Assert.Null(spear.GetProducibleUpgrade(city, []));
		Assert.Equal(Proto("Pikeman"), spear.GetProducibleUpgrade(city, [iron]));
		Assert.False(spear.CanProduce(city, [iron]));

		Learn("Gunpowder");
		Assert.Equal(Proto("Pikeman"), spear.GetProducibleUpgrade(city, [iron]));
		Assert.Equal(Proto("Musketman"), spear.GetProducibleUpgrade(city, [saltpeter]));
		Assert.Equal(Proto("Musketman"), spear.GetProducibleUpgrade(city, [iron, saltpeter]));

		Learn("Nationalism");
		Assert.Equal(Proto("Rifleman"), spear.GetProducibleUpgrade(city, [iron]));
		Assert.Equal(Proto("Rifleman"), spear.GetProducibleUpgrade(city, []));
	}

	[Theory]
	[InlineData("Netherlands", "Spearman", "Feudalism", "Iron", "Swiss Mercenary")]
	[InlineData("Korea", "Trebuchet", "Metallurgy", "Saltpeter", "Hwach'a")]
	[InlineData("Hittites", "Horseman", "The Wheel", "Horses", "Three-Man Chariot")]
	public void SkipsMissingIntermediateResourcesForUniqueUnits(string nation, string source,
			string technology, string resource, string target) {
		human.civilization = gameData.civilizations.Single(c => c.name == nation);
		Learn(technology);
		var available = gameData.Resources.Single(r => r.Key == resource);
		Assert.Equal(Proto(target), Proto(source).GetProducibleUpgrade(city, [available]));
	}

	[Fact]
	public void CyclicScenarioCannotUpgradeAUnitToItself() {
		human.civilization = gameData.civilizations.Single(c => c.name == "Russia");
		var warrior = Proto("Warrior");
		var sword = Proto("Swordsman");
		warrior.upgradesTo = [sword];
		sword.upgradesTo = [warrior];
		Learn("Iron Working");

		Assert.Null(warrior.GetProducibleUpgrade(city, []));
		Assert.Equal(sword, warrior.GetProducibleUpgrade(city, [gameData.Resources.Single(r => r.Key == "Iron")]));
	}

	[Fact]
	public void UnitsSharingALaterUpgradeDoNotReplaceEachOther() {
		human.civilization = gameData.civilizations.Single(c => c.name == "Russia");
		Learn("Invention", "Iron Working", "Feudalism");
		var iron = gameData.Resources.Single(r => r.Key == "Iron");
		Assert.Null(Proto("Swordsman").GetProducibleUpgrade(city, []));
		Assert.Equal(Proto("Longbowman"), Proto("Archer").GetProducibleUpgrade(city, [iron]));
		Assert.Equal(Proto("Medieval Infantry"), Proto("Swordsman").GetProducibleUpgrade(city, [iron]));
	}

	[Fact]
	public void IndividualAndMassUpgradesSkipArmyMembers() {
		Learn("Invention");
		city.AddBuilding(BuildingNamed("Barracks"));
		MapUnit member = Spawn("Archer");
		MapUnit army = Spawn("Army");
		MapUnit independent = Spawn("Archer");
		int gold = human.gold;
		int cost = UnitUpgrade.Cost(human, Proto("Archer"), Proto("Longbowman"));
		Assert.Same(Proto("Longbowman"), UnitUpgrade.Target(gameData, member));
		member.BoardTransport(army);

		Assert.Null(UnitUpgrade.Target(gameData, member));
		Assert.False(UnitUpgrade.Upgrade(gameData, member));
		Assert.Equal(1, UnitUpgrade.UpgradeAllOfType(gameData, independent));
		Assert.Same(Proto("Archer"), army.ArmyMembers().Single().unitType);
		Assert.Same(Proto("Longbowman"), independent.unitType);
		Assert.Equal(gold - cost, human.gold);
	}

	[Fact]
	public void TheRulesComeFromTheBiq() {
		Assert.Equal(3, gameData.rules.UpgradeCost);
		Assert.Contains(UnitAction.Upgrade, Proto("Archer").actions);
		Assert.DoesNotContain(UnitAction.Upgrade, Proto("Worker").actions);
	}

	[Fact]
	public void TouchUpgradeRespectsBudgetAndKeepsStandingOrders() {
		Learn("Invention");
		var archers = Enumerable.Range(0, 3).Select(_ => Spawn("Archer")).ToArray();
		archers[0].isFortified = true;
		Assert.Equal(TouchForces.Block.Training, TouchForces.Offer(gameData, archers[0]).Reason);
		city.AddBuilding(BuildingNamed("Barracks"));
		human.gold = 125;
		var offers = archers.Select(u => TouchForces.Offer(gameData, u)).ToArray();
		var orders = TouchForces.Affordable(offers, human.gold).ToArray();
		Assert.Equal(2, orders.Length);
		Assert.False(TouchForces.Upgrade(gameData, human, gameData.turn, offers));
		Assert.Equal(125, human.gold);
		Assert.True(TouchForces.Upgrade(gameData, human, gameData.turn, orders));
		Assert.Equal(5, human.gold);
		Assert.True(archers[0].isFortified);
		Assert.All(archers.Take(2), u => Assert.Same(Proto("Longbowman"), u.unitType));
		Assert.Same(Proto("Archer"), archers[2].unitType);
	}

	[Fact]
	public void TouchUpgradeRejectsStalePricesDuplicatesAndUnavailableMembersBeforeSpending() {
		Learn("Invention");
		city.AddBuilding(BuildingNamed("Barracks"));
		var first = TouchForces.Offer(gameData, Spawn("Archer"));
		var last = TouchForces.Offer(gameData, Spawn("Archer"));
		int turn = gameData.turn;
		Assert.False(TouchForces.Upgrade(gameData, human, turn, [first, first]));
		Assert.False(TouchForces.Upgrade(gameData, human, turn - 1, [first]));
		var army = Spawn("Army");
		last.Unit.BoardTransport(army);
		Assert.False(TouchForces.Upgrade(gameData, human, turn, [first, last]));
		city.AddBuilding(BuildingNamed("Leonardo's Workshop"));
		Assert.False(TouchForces.Upgrade(gameData, human, turn, [first]));
		Assert.Equal(1000, human.gold);
		Assert.Same(Proto("Archer"), first.Unit.unitType);
		Assert.Same(Proto("Archer"), last.Unit.unitType);
	}

	[Fact]
	public void NeedsABarracks() {
		Learn("Invention");
		MapUnit archer = Spawn("Archer");
		Assert.Null(UnitUpgrade.Target(gameData, archer));
		Assert.DoesNotContain(UnitAction.Upgrade, archer.GetAvailableActions());

		city.AddBuilding(BuildingNamed("Barracks"));

		Assert.Equal(Proto("Longbowman"), UnitUpgrade.Target(gameData, archer));
		Assert.Contains(UnitAction.Upgrade, archer.GetAvailableActions());
	}

	[Fact]
	public void ShipsNeedAHarbor() {
		MapUnit galley = Spawn("Galley");
		city.AddBuilding(BuildingNamed("Barracks"));
		Assert.False(UnitUpgrade.HasUpgradeBuilding(city, galley));

		city.AddBuilding(BuildingNamed("Harbor"));

		Assert.True(UnitUpgrade.HasUpgradeBuilding(city, galley));
	}

	[Fact]
	public void BecomesTheBestUnitTheCityCanBuild() {
		city.AddBuilding(BuildingNamed("Barracks"));
		Learn("Invention", "Replaceable Parts");

		Assert.Equal(Proto("Guerilla"), UnitUpgrade.Target(gameData, Spawn("Archer")));
	}

	[Fact]
	public void CostsThreeGoldPerShieldOfDifference() {
		Assert.Equal((40 - 20) * 3, UnitUpgrade.Cost(human, Proto("Archer"), Proto("Longbowman")));
		Assert.Equal(0, UnitUpgrade.Cost(human, Proto("Chasqui Scout"), Proto("Explorer")));
	}

	[Fact]
	public void LeonardosWorkshopHalvesTheCost() {
		city.AddBuilding(BuildingNamed("Leonardo's Workshop"));

		Assert.Equal((40 - 20) * 3 / 2, UnitUpgrade.Cost(human, Proto("Archer"), Proto("Longbowman")));
	}

	[Fact]
	public void TheUnitKeepsItsExperienceAndDamageAndPays() {
		city.AddBuilding(BuildingNamed("Barracks"));
		Learn("Invention");
		MapUnit archer = Spawn("Archer");
		archer.experienceLevel = gameData.GetExperienceLevelAfter(archer.experienceLevel);
		archer.experienceLevelKey = archer.experienceLevel.key;
		ExperienceLevel veteran = archer.experienceLevel;
		archer.hitPointsRemaining = archer.maxHitPoints - 1;
		ID id = archer.id;

		Assert.True(UnitUpgrade.Upgrade(gameData, archer));

		Assert.Equal(Proto("Longbowman"), archer.unitType);
		Assert.Equal(id, archer.id);
		Assert.Equal(veteran, archer.experienceLevel);
		Assert.Equal(archer.maxHitPoints - 1, archer.hitPointsRemaining);
		Assert.Equal(1000 - 60, human.gold);
	}

	[Fact]
	public void UpgradedEliteCanEarnAnotherLeaderAfterPromotion() {
		city.AddBuilding(BuildingNamed("Barracks"));
		Learn("Invention");
		MapUnit archer = Spawn("Archer");
		archer.experienceLevel = gameData.experienceLevels[^1];
		archer.experienceLevelKey = archer.experienceLevel.key;
		archer.hasProducedLeader = true;
		archer.name = "Royal Guard";
		archer.hitPointsRemaining = archer.maxHitPoints - 1;
		Assert.True(UnitUpgrade.Upgrade(gameData, archer));
		Assert.Equal("Royal Guard", archer.name);
		Assert.Same(gameData.experienceLevels[^2], archer.experienceLevel);
		Assert.Equal(archer.experienceLevel.key, archer.experienceLevelKey);
		Assert.False(archer.hasProducedLeader);
		Assert.Equal(archer.maxHitPoints - 1, archer.hitPointsRemaining);
		Assert.True(archer.Promote());
		Assert.Same(gameData.experienceLevels[^1], archer.experienceLevel);
	}

	[Fact]
	public void NotWithoutTheGold() {
		city.AddBuilding(BuildingNamed("Barracks"));
		Learn("Invention");
		MapUnit archer = Spawn("Archer");
		human.gold = 59;

		Assert.False(UnitUpgrade.Upgrade(gameData, archer));
		Assert.Equal(Proto("Archer"), archer.unitType);
		Assert.Equal(59, human.gold);
		Assert.NotNull(UnitUpgrade.WhyNot(gameData, archer));
	}

	[Fact]
	public void ShiftUUpgradesEveryUnitOfTheTypeThatCanBePaidFor() {
		city.AddBuilding(BuildingNamed("Barracks"));
		Learn("Invention");
		MapUnit[] archers = [Spawn("Archer"), Spawn("Archer"), Spawn("Archer")];
		MapUnit spearman = Spawn("Spearman");
		human.gold = 130;

		Assert.Equal(2, UnitUpgrade.UpgradeAllOfType(gameData, archers[0]));

		Assert.Equal(2, archers.Count(a => a.unitType == Proto("Longbowman")));
		Assert.Equal(Proto("Spearman"), spearman.unitType);
		Assert.Equal(10, human.gold);
	}

	[Fact]
	public void TheAiSpendsAtMostHalfItsTreasuryOnEachUnit() {
		city.AddBuilding(BuildingNamed("Barracks"));
		Learn("Invention");
		MapUnit archer = Spawn("Archer");
		human.gold = 100;
		Assert.Equal(0, PlayerAI.MaybeUpgradeUnits(human, gameData));

		human.gold = 120;
		Assert.Equal(1, PlayerAI.MaybeUpgradeUnits(human, gameData));
		Assert.Equal(Proto("Longbowman"), archer.unitType);
	}
}
