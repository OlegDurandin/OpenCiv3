using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// The space race in a real generated game with the Civ3 ruleset.
public class SpaceRaceTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player racer;
	private readonly Player rival;
	private readonly City capital;
	private readonly City factory;

	public SpaceRaceTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		SaveGame save = fixture.saveGame.Clone();
		save.VictoryConditions = new VictoryConditions { AllowSpaceRaceVictory = true };
		gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();

		racer = gameData.players.First(p => p.isHuman);
		rival = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		capital = Found(racer, "Launch Pad");
		factory = Found(racer, "Factory Town");
		Found(rival, "Rival Town");
		factory.AddBuilding(Apollo);
		// Every civ knows every tech, so only the space race rules matter.
		foreach (Player player in new[] { racer, rival }) {
			foreach (Tech tech in gameData.techs) {
				player.knownTechs.Add(tech.id);
			}
		}
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private City Found(Player owner, string name) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 4));
		return CityInteractions.BuildCity(site, owner, name);
	}

	private Building Apollo => gameData.Buildings.Find(b => b.HasWonderFlag(SaveBuilding.WonderFlag.BuildSpaceshipParts));
	private List<Building> Parts => SpaceRace.Parts(gameData);

	private bool CanBuild(City city, Building part) => part.CanProduce(city, gameData.Resources.ToHashSet());

	private void Produce(City city, Building building) {
		city.itemBeingProduced = building;
		city.SetStoredShields(city.owner.ShieldCost(building));
		city.HandleCityProduction(gameData);
	}

	[Fact]
	public void AiSplitsARepeatedComponentBetweenFactories() {
		racer.isHuman = false;
		gameData.rules.SpaceshipPartRequirements = [2];
		Building part = Assert.Single(Parts);
		// Even the corrupt town can finish this scenario's inexpensive part.
		part.shieldCost = 10;
		foreach (var city in racer.cities) {
			city.location.Resource = gameData.Resources.Single(r => r.Key == "Aluminum");
			city.AddUnit(gameData.unitPrototypes.Single(t => t.name == "Infantry"), gameData);
			city.SetItemBeingProduced(gameData.Inflows.First());
		}
		gameData.InvalidateCachedTradeNetwork();
		Assert.True(VictoryPlan.CanFinishPart(factory, part, gameData));
		Assert.True(part.CanProduce(factory, factory.GetAccessibleResources(gameData)));
		VictoryPlan.Evaluate(racer, gameData).ScheduleLaunch(racer, gameData);
		Assert.Same(part, capital.itemBeingProduced);
		Assert.Same(part, factory.itemBeingProduced);
	}

	[Fact]
	public void PartialShipAndScenarioSurviveNativeAndDesktopSerialization() {
		gameData.rules.SpaceshipPartRequirements = [3, 0];
		Building part = Parts.Single();
		racer.spaceshipParts.AddRange([part.name, part.name]);
		SaveGame save = SaveGame.FromGameData(gameData);
		var options = SaveJsonContext.CreateOptions();
		var json = System.Text.Json.JsonSerializer.SerializeToNode(save, options);
		var native = System.Text.Json.JsonSerializer.Deserialize<SaveGame>(json, options);
		var loaded = native.Clone().ToGameData(fixture.behaviors);
		var player = loaded.GetFirstHumanPlayer();

		Assert.Equal(3, SpaceRace.PartsNeeded(loaded));
		Assert.Equal(2, SpaceRace.PartsBuilt(player, loaded));
		Assert.False(SpaceRace.IsComplete(player, loaded));
	}


	[Fact]
	public void ScenarioCountsReserveSlotsAndLaunchOnlyAfterTheLastCopy() {
		Building repeated = Parts[0], omitted = Parts[1];
		gameData.rules.SpaceshipPartRequirements = [2, 0];
		Assert.Same(repeated, Assert.Single(Parts));
		Assert.False(CanBuild(factory, omitted));
		Assert.True(CanBuild(factory, repeated));
		factory.itemBeingProduced = repeated;
		Assert.True(CanBuild(capital, repeated));
		capital.itemBeingProduced = repeated;
		Assert.False(SpaceRace.CanStartPart(racer, repeated));
		Assert.True(CanBuild(factory, repeated));

		Produce(factory, repeated);

		Assert.False(gameData.gameOver);
		Assert.False(SpaceRace.HasPart(racer, repeated));
		Assert.False(CanBuild(factory, repeated));
		Assert.True(CanBuild(capital, repeated));
		var status = new SpaceRaceVictory().Evaluate(racer, gameData);
		Assert.Equal(1, status.SpaceshipParts);
		Assert.Equal(2, status.SpaceshipPartsNeeded);

		Produce(capital, repeated);

		Assert.True(gameData.gameOver);
		Assert.Equal(racer, gameData.winner);
		Assert.True(SpaceRace.HasPart(racer, repeated));
		Assert.Equal(2, racer.spaceshipParts.Count);
		Assert.Equal(2, new SavePlayer(racer).spaceshipParts.Count);
	}

	[Fact]
	public void CapitalLossDestroysEvenAPartialSetOfComponents() {
		gameData.rules.SpaceshipPartRequirements = [3];
		Produce(factory, Parts.Single());
		CityInteractions.CaptureCity(rival, capital);
		Assert.Empty(racer.spaceshipParts);
		Assert.False(SpaceRace.IsComplete(racer, gameData));
	}

	[Fact]
	public void NoShipCannotLaunchOrBecomeAnAiObjective() {
		gameData.rules.SpaceshipPartRequirements = [0];
		racer.isHuman = false;
		Assert.Empty(Parts);
		Assert.False(SpaceRace.IsComplete(racer, gameData));
		Assert.NotEqual(VictoryAim.Space, VictoryPlan.Evaluate(racer, gameData).Aim);
		var victory = new SpaceRaceVictory();
		Assert.False(victory.HasVictory(victory.Evaluate(racer, gameData)));
	}

	[Fact]
	public void SavCountsUsePartIndicesAndAreLimitedByTheScenario() {
		SaveGame save = new();
		save.Rules.SpaceshipPartRequirements = [2, 0, 3, 1, 1];
		save.Buildings = [
			new() { name = "Capsule", spaceshipPart = 2 },
			new() { name = "Dock" },
			new() { name = "Thruster", spaceshipPart = 0 },
			new() { name = "Unused", spaceshipPart = 1 },
			new() { name = "Missing", spaceshipPart = 4 },
			new() { name = "Invalid", spaceshipPart = 3 }
		];
		SavePlayer player = new();
		ImportCiv3.RestoreSpaceshipParts(save, player, [8, 1, 1, -1]);
		Assert.Equal(["Capsule", "Thruster", "Thruster"], player.spaceshipParts);
	}


	[Fact]
	public void TheAiResearchesAnIndirectPrerequisiteOfItsLastPart() {
		racer.isHuman = false;
		racer.eraCivilopediaName = EraUtils.MODERN_ERA_CVLPD;
		var part = Parts.Single(p => p.requiredTech.Name == "Robotics");
		racer.spaceshipParts.AddRange(Parts.Where(p => p != part).Select(p => p.name));
		var prerequisite = part.requiredTech.Prerequisites.First();
		var unrelated = gameData.techs.Single(t => t.Name == "Free Artistry");
		racer.knownTechs.Remove(part.requiredTech.id);
		racer.knownTechs.Remove(prerequisite.id);
		racer.knownTechs.Remove(unrelated.id);
		var plan = VictoryPlan.Evaluate(racer, gameData);
		Assert.Equal(VictoryAim.Space, plan.Aim);
		Assert.True(plan.ProtectLead);
		Assert.Contains(prerequisite, plan.ResearchPath(racer, gameData));
		Assert.DoesNotContain(unrelated, plan.ResearchPath(racer, gameData));
		Assert.Same(prerequisite, DomesticAI.ChooseResearch(racer, gameData, [unrelated, prerequisite]));
		gameData.victoryConditions.AllowSpaceRaceVictory = false;
		Assert.Equal(VictoryAim.Balanced, VictoryPlan.Evaluate(racer, gameData).Aim);
	}

	[Fact]
	public void TradePrioritiesFollowUnfinishedComponentsAndIgnoreHumanOrders() {
		var last = Parts.Single(p => p.name == "SS Exterior Casing");
		racer.spaceshipParts.AddRange(Parts.Where(p => p != last).Select(p => p.name));
		Assert.Equal(VictoryAim.Balanced, VictoryPlan.Evaluate(racer, gameData).Aim);
		racer.isHuman = false;
		var plan = VictoryPlan.Evaluate(racer, gameData);
		Assert.True(plan.PriorityResources(racer, gameData).SetEquals(last.requiredResources));
		racer.spaceshipParts.Add(last.name);
		Assert.Empty(plan.PriorityResources(racer, gameData));
	}

	[Fact]
	public void ParallelConstructionRespectsOrdersAndDoesNotDuplicateParts() {
		racer.isHuman = false;
		racer.gold = 1000;
		var aluminum = gameData.Resources.Single(r => r.Key == "Aluminum");
		foreach (var city in racer.cities) {
			city.location.Resource = aluminum;
			city.AddUnit(gameData.unitPrototypes.Single(t => t.name == "Infantry"), gameData);
			city.SetItemBeingProduced(gameData.Inflows.First());
		}
		gameData.InvalidateCachedTradeNetwork();
		capital.SetStoredShields(5);
		var plan = VictoryPlan.Evaluate(racer, gameData);
		plan.ScheduleLaunch(racer, gameData);
		Assert.IsType<Inflow>(capital.itemBeingProduced);
		Assert.NotNull(Assert.IsType<Building>(factory.itemBeingProduced).spaceshipPart);
		capital.SetStoredShields(0);
		plan.ScheduleLaunch(racer, gameData);
		Assert.NotNull(Assert.IsType<Building>(capital.itemBeingProduced).spaceshipPart);
		Assert.NotSame(factory.itemBeingProduced, capital.itemBeingProduced);
	}

	[Fact]
	public void FinalTurnRushRequiresTheFullEmptyBoxPriceAndKeepsTheReserve() {
		racer.isHuman = false;
		racer.government = gameData.governments.Single(g => g.name == "Republic");
		var part = Parts.First();
		racer.spaceshipParts.AddRange(Parts.Skip(1).Select(p => p.name));
		capital.SetItemBeingProduced(gameData.Inflows.First());
		capital.AddUnit(gameData.unitPrototypes.Single(t => t.name == "Infantry"), gameData);
		capital.location.Resource = Assert.Single(part.requiredResources);
		gameData.InvalidateCachedTradeNetwork();
		gameData.turn = gameData.timeOptions.turnLimit - 1;
		int price = 2 * racer.ShieldCost(part) * gameData.rules.ShieldValueInGold;
		racer.gold = price - 1;
		var plan = VictoryPlan.Evaluate(racer, gameData);
		plan.ScheduleLaunch(racer, gameData);
		Assert.IsType<Inflow>(capital.itemBeingProduced);
		racer.gold = price + 500;
		plan.ScheduleLaunch(racer, gameData);
		Assert.Same(part, capital.itemBeingProduced);
		Assert.Equal(500, racer.gold);
		capital.HandleCityProduction(gameData);
		Assert.Same(racer, gameData.winner);
	}

	[Fact]
	public void SlowTownLeavesApolloForAnAvailableFactoryWithAluminum() {
		racer.isHuman = false;
		factory.RemoveBuilding(factory.constructed_buildings.Single(b => b.building == Apollo));
		var industry = gameData.Buildings.Single(b => b.name == "Factory");
		industry.productionBonus = 5;
		factory.AddBuilding(industry);
		factory.AddUnit(gameData.unitPrototypes.Single(t => t.name == "Infantry"), gameData);
		factory.SetItemBeingProduced(gameData.Inflows.First());
		factory.location.Resource = Assert.Single(Apollo.requiredResources);
		gameData.InvalidateCachedTradeNetwork();
		Assert.True(VictoryPlan.TimelyProject(factory, Apollo, gameData));
		Assert.False(VictoryPlan.TimelyProject(capital, Apollo, gameData));
		factory.isInCivilDisorder = true;
		Assert.True(VictoryPlan.TimelyProject(capital, Apollo, gameData));
	}

	[Fact]
	public void ApolloRequiresEnoughTimeToFinishWithoutBuyingAWonder() {
		racer.isHuman = false;
		racer.gold = 10000;
		var turns = capital.TurnsToProduce(Apollo);
		Assert.True(turns > 1);
		gameData.turn = gameData.timeOptions.turnLimit - turns;
		Assert.True(VictoryPlan.TimelyProject(capital, Apollo, gameData));
		gameData.turn++;
		Assert.False(VictoryPlan.TimelyProject(capital, Apollo, gameData));
	}

	[Fact]
	public void AiPaysForTheLastLegalComponentAndLaunches() {
		racer.isHuman = false;
		racer.government = gameData.governments.Single(g => g.name == "Republic");
		racer.gold = 5000;
		var part = Parts.First();
		racer.spaceshipParts.AddRange(Parts.Skip(1).Select(p => p.name));
		capital.SetItemBeingProduced(part);
		capital.SetStoredShields(10);
		capital.location.Resource = Assert.Single(part.requiredResources);
		gameData.InvalidateCachedTradeNetwork();
		int price = capital.GetHurryProductionDetails().goldCost;
		Assert.True(price > 0);
		VictoryPlan.Evaluate(racer, gameData).ScheduleLaunch(racer, gameData);
		Assert.Equal(5000 - price, racer.gold);
		capital.HandleCityProduction(gameData);
		Assert.Same(racer, gameData.winner);
	}

	[Fact]
	public void TheCiv3ShipHasTenParts() {
		Assert.Equal(10, Parts.Count);
		Assert.Equal(Enumerable.Range(0, 10), Parts.Select(p => p.spaceshipPart.Value));
		Assert.NotNull(Apollo);
		Assert.Contains(gameData.victories, v => v is SpaceRaceVictory);
	}

	[Fact]
	public void PartsNeedTheApolloProgramAndTheSpaceRace() {
		Building thrusters = Parts[0];
		Assert.True(CanBuild(factory, thrusters));

		gameData.victoryConditions.AllowSpaceRaceVictory = false;
		Assert.False(CanBuild(factory, thrusters));

		gameData.victoryConditions.AllowSpaceRaceVictory = true;
		City rivalTown = rival.cities[0];
		Assert.False(CanBuild(rivalTown, thrusters));
	}

	[Fact]
	public void AFinishedPartGoesToTheLaunchPad() {
		Building thrusters = Parts[0];

		Produce(factory, thrusters);

		Assert.Contains(thrusters.name, racer.spaceshipParts);
		Assert.DoesNotContain(factory.constructed_buildings, cb => cb.building == thrusters);
		Assert.False(CanBuild(factory, thrusters));
		Assert.False(CanBuild(capital, thrusters));
		Assert.True(CanBuild(factory, Parts[1]));
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgSpaceshipPartBuilt b && b.builder == racer && b.part == thrusters);
	}

	[Fact]
	public void TheLastPartLaunchesTheShipAndWinsTheGame() {
		foreach (Building part in Parts.Skip(1)) {
			racer.spaceshipParts.Add(part.name);
		}
		Assert.False(gameData.gameOver);

		Produce(factory, Parts[0]);

		Assert.True(gameData.gameOver);
		Assert.Equal(racer, gameData.winner);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgVictory v && v.victory is SpaceRaceVictory);
	}

	[Fact]
	public void CapturingTheCapitalDestroysTheShip() {
		racer.spaceshipParts.AddRange(Parts.Take(4).Select(p => p.name));

		CityInteractions.CaptureCity(rival, capital);

		Assert.Empty(racer.spaceshipParts);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgSpaceshipDestroyed d && d.victim == racer && d.conqueror == rival);
		// A new ship can be started.
		Assert.True(CanBuild(factory, Parts[0]));
	}

	[Fact]
	public void LosingAnotherCityKeepsTheShip() {
		racer.spaceshipParts.AddRange(Parts.Take(4).Select(p => p.name));

		CityInteractions.CaptureCity(rival, factory);

		Assert.Equal(4, racer.spaceshipParts.Count);
		Assert.DoesNotContain(EngineStorage.messagesToUI, m => m is MsgSpaceshipDestroyed);
	}

	[Fact]
	public void RazingTheCapitalDestroysTheShip() {
		racer.spaceshipParts.Add(Parts[0].name);

		CityInteractions.RazeCity(rival, capital);

		Assert.Empty(racer.spaceshipParts);
	}

	[Fact]
	public void TheVictoryStatusCountsTheParts() {
		racer.spaceshipParts.AddRange(Parts.Take(3).Select(p => p.name));
		rival.spaceshipParts.Add(Parts[0].name);
		SpaceRaceVictory victory = new();

		VictoryStatus status = victory.Evaluate(racer, gameData);
		List<string[]> rows = victory.GenerateStatusRows(status, [victory.Evaluate(rival, gameData)]).ToList();

		Assert.Equal(3, status.SpaceshipParts);
		Assert.Equal(10, status.SpaceshipPartsNeeded);
		Assert.False(victory.HasVictory(status));
		Assert.Equal(["Spaceship parts:", "10", "Your parts:", "3", rival.civilization.name, "1"], rows.Single());
	}

	[Fact]
	public void TheShipIsSaved() {
		racer.spaceshipParts.AddRange(Parts.Take(2).Select(p => p.name));

		Player loaded = new SavePlayer(racer).ToPlayer(gameData.map, gameData.players.Select(p => p.civilization).ToList(),
			gameData.governments, gameData.techs, gameData.rules, new HashSet<Alliance>());

		Assert.Equal(racer.spaceshipParts, loaded.spaceshipParts);
	}

	[Fact]
	public void TheAIWantsTheApolloProgramAndThePartsOnlyInASpaceRace() {
		Assert.True(ChooseProducible.SpaceRaceScore(racer, Apollo) > 0);
		float first = ChooseProducible.SpaceRaceScore(racer, Parts[0]);
		racer.spaceshipParts.Add(Parts[1].name);
		Assert.True(ChooseProducible.SpaceRaceScore(racer, Parts[0]) > first);

		gameData.victoryConditions.AllowSpaceRaceVictory = false;
		Assert.Equal(0, ChooseProducible.SpaceRaceScore(racer, Parts[0]));
		Assert.Equal(0, ChooseProducible.SpaceRaceScore(racer, Apollo));
	}
}
