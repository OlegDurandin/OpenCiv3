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

	[Fact]
	public void TheRulesComeFromTheBiq() {
		Assert.Equal(3, gameData.rules.UpgradeCost);
		Assert.Contains(UnitAction.Upgrade, Proto("Archer").actions);
		Assert.DoesNotContain(UnitAction.Upgrade, Proto("Worker").actions);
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
