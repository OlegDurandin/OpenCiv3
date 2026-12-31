using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.AIData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI.UnitAI;

// A known strip of land. The only possible route runs east from the town.
public class WorkerInfrastructureTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData game;
	private readonly SaveGameFixture fixture;
	private readonly Player player;
	private readonly City town;
	private readonly Tile[] strip = new Tile[5];
	private readonly Terraform road;
	private readonly Terraform irrigation;

	public WorkerInfrastructureTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		player = game.players.First(p => p.isHuman);
		player.civilization.traits.Clear();
		player.government = game.governments.First(g => g.hasTilePenalty && !g.transitionType);
		road = game.Terraforms.First(t => t.ProvidesRoad());
		irrigation = game.Terraforms.First(t => t.Improvement?.key == Tile.TileOverlays.IRRIGATION);
		strip[0] = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && t.YCoordinate > 8
			&& t.GetTilesWithinRankDistance(6).All(n => Tile.IsTileValid(n) && !n.HasCity() && !n.unitsOnTile.Any()));
		for (int i = 1; i < strip.Length; i++)
			strip[i] = strip[i - 1].neighbors[TileDirection.EAST];
		foreach (Tile t in strip.SelectMany(t => t.neighbors.Values).Distinct()) {
			t.baseTerrainType = t.overlayTerrainType = game.terrainTypes.First(x => x.Key == (strip.Contains(t) ? "plains" : "mountains"));
			t.continent = strip[0].continent;
			t.riverNortheast = t.riverNorthwest = t.riverSoutheast = t.riverSouthwest = false;
			t.riverNorth = t.riverSouth = t.riverEast = t.riverWest = false;
			t.Resource = Resource.NONE;
			t.overlays.Clear();
		}
		town = CityInteractions.BuildCity(strip[0], player, "Headwaters");
		RevealStrip();
	}

	private void RevealStrip() {
		player.tileKnowledge.knownTiles.Clear();
		player.tileKnowledge.knownTiles.UnionWith(strip);
		game.InvalidateCachedTradeNetwork();
	}

	private MapUnit Worker(Tile tile) {
		game.SpawnUnit(player, game.unitPrototypes.First(u => u.name == "Worker"), tile);
		RevealStrip();
		var worker = player.units.Last();
		worker.OnBeginTurn();
		return worker;
	}

	[Fact]
	public async Task RoadToTownWithTransportDoesNotBoardTheShip() {
		var worker = Worker(strip[1]);
		game.SpawnUnit(player, game.unitPrototypes.First(u => u.name == "Galley"), town.location);
		strip[1].overlays.Add(road.Improvement);
		worker.isAutomated = true;
		worker.automation = MapUnit.AutomationMode.RoadTo;
		worker.automationTarget = town.location;
		Assert.True(worker.CanEnterPeacefully(town.location, out var intent));
		Assert.Equal(MapUnit.Intent.Load, intent);
		await worker.PerformBusyAction();
		Assert.Same(town.location, worker.location);
		Assert.False(worker.IsLoaded());
		Assert.False(worker.isAutomated);
	}

	[Fact]
	public async Task ImportedRoadContinuesThroughTheJobAndStopsAtTheDestination() {
		var worker = Worker(strip[2]);
		var save = SaveGame.FromGameData(game);
		var record = save.Units.Single(u => u.id == worker.id);
		var target = strip[1];
		ImportCiv3.ImportUnitOrder(record, new QueryCiv3.Sav.UNIT {
			Order = QueryCiv3.Sav.UnitOrder.RoadTo, LoadedOnUnitId = -1, WorkerJob = -1,
			GoToX = target.XCoordinate, GoToY = target.YCoordinate
		});
		var loaded = save.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var builder = loaded.GetUnit(worker.id);
		await builder.PerformBusyAction();
		Assert.True(builder.WorkerJob?.ProvidesRoad());
		Assert.False(builder.isFortified);
		await builder.PerformEndOfTurnAction();
		float progress = builder.WorkerProgressTowardsJob;
		var resumed = SaveGame.FromGameData(loaded).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(resumed);
		builder = resumed.GetUnit(worker.id);
		Assert.Equal(progress, builder.WorkerProgressTowardsJob);
		var destination = resumed.map.tileAt(target.XCoordinate, target.YCoordinate);
		Assert.Same(destination, builder.automationTarget);
		for (int turn = 0; turn < 20 && builder.isAutomated; turn++) {
			builder.OnBeginTurn();
			await builder.PerformBusyAction();
			await builder.PerformEndOfTurnAction();
		}
		Assert.True(resumed.map.tileAt(strip[2].XCoordinate, strip[2].YCoordinate).HasRoad());
		Assert.True(destination.HasRoad());
		Assert.Same(destination, builder.location);
		Assert.Null(builder.WorkerJob);
		Assert.Null(builder.automationTarget);
		Assert.False(builder.isAutomated);
	}

	[Fact]
	public async Task AutomatedWorkerTravelsBeforeImprovingAndKeepsTheLastSquare() {
		var worker = Worker(strip[3]);
		worker.isAutomated = true;
		worker.automation = MapUnit.AutomationMode.Worker;
		worker.automationTarget = strip[1];
		await worker.PerformBusyAction();
		Assert.Same(strip[2], worker.location);
		Assert.Same(strip[1], worker.automationTarget);
		Assert.Null(worker.WorkerJob);
		worker.OnBeginTurn();
		await worker.PerformBusyAction();
		Assert.Same(strip[1], worker.location);
		Assert.False(worker.movementPoints.canMove);
		Assert.Null(worker.WorkerJob);
		var gameAfter = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameAfter);
		var loaded = gameAfter.GetUnit(worker.id);
		Assert.Same(loaded.location, loaded.automationTarget);
		loaded.OnBeginTurn();
		await loaded.PerformBusyAction();
		Assert.Null(loaded.automationTarget);
		Assert.NotNull(loaded.WorkerJob);
		Assert.Same(gameAfter.map.tileAt(strip[1].XCoordinate, strip[1].YCoordinate), loaded.location);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ImportedWorkerUsesOnlyPermittedTransit(bool passage) {
		var worker = Worker(strip[1]);
		player.isHuman = false;
		var host = game.players.First(p => p != player && !p.isBarbarians);
		player.EnsureRelationshipExists(host);
		if (passage)
			player.playerRelationships[host.id].multiTurnDeals.Add(
				new MultiTurnDeal(DealType.DiplomaticAgreement, DealSubType.RightOfPassage, DealDetails.Exchange));
		strip[2].owningCity = new City(strip[2], host, "Foreign", ID.None("city"));
		strip[3].owningCity = town;
		worker.isAutomated = true;
		worker.automationTarget = strip[3];
		Assert.Equal(passage, await worker.ContinueAutomationTarget());
		Assert.Same(passage ? strip[2] : strip[1], worker.location);
		Assert.Same(passage ? strip[3] : null, worker.automationTarget);
		Assert.Null(worker.WorkerJob);
	}

	[Fact]
	public async Task SavedWorkerDestinationCannotOverrideAJobOrChangedOwnership() {
		var worker = Worker(strip[2]);
		worker.isAutomated = true;
		worker.automationTarget = strip[1];
		strip[1].owningCity = null;
		Assert.False(await worker.ContinueAutomationTarget());
		Assert.Null(worker.automationTarget);
		Assert.Same(strip[2], worker.location);
		worker.automationTarget = strip[1];
		worker.WorkerJob = road;
		worker.WorkerProgressTowardsJob = 2;
		var save = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		var loaded = save.GetUnit(worker.id);
		Assert.Null(loaded.automationTarget);
		Assert.True(loaded.WorkerJob.ProvidesRoad());
		Assert.Equal(2, loaded.WorkerProgressTowardsJob);
	}

	[Fact]
	public void AirTradeDoesNotReplaceTheRoadbedToAnIndustrialCity() {
		player.isHuman = false;
		var east = CityInteractions.BuildCity(strip[4], player, "Industry");
		var airport = game.Buildings.First(b => b.allowsAirTrade);
		east.AddBuilding(airport);
		town.AddBuilding(airport);
		east.AddBuilding(new Building(new SaveBuilding { name = "Mill", productionBonus = 5 }, game));
		var rail = game.Terraforms.First(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD);
		player.knownTechs.Add(rail.RequiredTech);
		road.OnComplete(player, strip[1]);
		road.OnComplete(player, strip[3]);
		var worker = Worker(strip[0]);
		Assert.True(game.GetTradeNetwork().ConnectedToCity(town, east.location));
		Assert.NotEmpty(rail.RequiredResources);
		Assert.NotSame(strip[2], WorkerAI.MakeAiData(worker, player)?.destination);
		rail.RequiredResources.Clear();
		var job = WorkerAI.MakeAiData(worker, player);
		Assert.Same(strip[2], job.destination);
		Assert.Same(road, job.workerMove);
		road.OnComplete(player, strip[2]);
		Assert.Same(rail, WorkerAI.MakeAiData(worker, player).workerMove);
	}

	[Fact]
	public void RailCrewsFavorIndustryButFinishASingleGapFirst() {
		player.isHuman = false;
		var east = CityInteractions.BuildCity(strip[4], player, "Industry");
		var west = new Tile[4];
		west[0] = strip[0];
		for (int i = 1; i < west.Length; i++) {
			var t = west[i] = west[i - 1].neighbors[TileDirection.WEST];
			t.baseTerrainType = t.overlayTerrainType = strip[1].baseTerrainType;
			t.continent = strip[0].continent;
			t.Resource = Resource.NONE;
			t.overlays.Clear();
		}
		CityInteractions.BuildCity(west[3], player, "Market");
		var rail = game.Terraforms.First(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD);
		player.knownTechs.Add(rail.RequiredTech);
		rail.RequiredResources.Clear();
		foreach (var tile in new[] { strip[1], strip[2], strip[3], west[1], west[2] })
			road.OnComplete(player, tile);
		var worker = Worker(strip[0]);
		player.tileKnowledge.knownTiles.UnionWith(west);
		Assert.Same(west[1], WorkerAI.MakeAiData(worker, player).destination);
		east.AddBuilding(new Building(new SaveBuilding { name = "Mill", productionBonus = 5 }, game));
		var job = WorkerAI.MakeAiData(worker, player);
		Assert.Same(rail, job.workerMove);
		Assert.Same(strip[1], job.destination);
		rail.OnComplete(player, west[1]);
		Assert.Same(west[2], WorkerAI.MakeAiData(worker, player).destination);
	}

	[Fact]
	public async Task ShortageCanJustifyTwoWorkersCleaningTheSameFarm() {
		player.isHuman = false;
		DryFarm();
		var field = strip[1];
		field.Pollute();
		var first = Worker(field);
		var second = Worker(field);
		var clean = game.Terraforms.First(t => t.CleansPollution());
		clean.TurnsToComplete = 12;
		first.PerformTerraformAction(clean);
		int alone = first.TurnsToCompleteTerraform(clean);
		Assert.True(alone > 1);
		Assert.True(town.FoodGrowthPerTurn() < 0);
		town.foodStored = -alone * town.FoodGrowthPerTurn();
		Assert.NotSame(field, WorkerAI.MakeAiData(second, player)?.destination);
		town.foodStored = 1;
		Assert.NotSame(field, WorkerAI.MakeAiData(second, player)?.destination);
		first.WorkerProgressTowardsJob = clean.TurnsToComplete - first.workerSpeed() - second.workerSpeed();
		town.foodStored = 0;
		Assert.NotSame(field, WorkerAI.MakeAiData(second, player)?.destination);
		town.foodStored = 1;
		var spare = town.location.neighbors[TileDirection.NORTHEAST];
		var mountain = spare.overlayTerrainType;
		spare.baseTerrainType = spare.overlayTerrainType = strip[2].baseTerrainType;
		Assert.NotSame(field, WorkerAI.MakeAiData(second, player)?.destination);
		spare.baseTerrainType = spare.overlayTerrainType = mountain;
		var plan = WorkerAI.MakeAiData(second, player);
		Assert.Same(field, plan.destination);
		Assert.Same(clean, plan.workerMove);
		Assert.True(field.HasPollution());
		Assert.Null(second.WorkerJob);
		second.currentAI = new WorkerAI(plan);
		await second.currentAI.PlayTurn(player, second);
		Assert.False(field.HasPollution());
		Assert.Null(first.WorkerJob);
		Assert.Null(second.WorkerJob);
		town.HandleCityGrowth(game);
		Assert.Equal(2, town.residents.Count);
		Assert.Equal(0, town.foodStored);
	}

	[Fact]
	public async Task CleanupDoesNotRecruitWorkersWhoCannotSaveATurn() {
		player.isHuman = false;
		DryFarm();
		var field = strip[1];
		field.Pollute();
		var first = Worker(field);
		var second = Worker(strip[0]);
		var clean = game.Terraforms.First(t => t.CleansPollution());
		clean.TurnsToComplete = 12;
		first.PerformTerraformAction(clean);
		first.WorkerProgressTowardsJob = clean.TurnsToComplete - first.workerSpeed() - second.workerSpeed();
		town.foodStored = 1;
		Assert.NotSame(field, WorkerAI.MakeAiData(second, player)?.destination);
		road.OnComplete(player, field);
		var plan = WorkerAI.MakeAiData(second, player);
		Assert.Same(field, plan.destination);
		first.WorkerProgressTowardsJob = clean.TurnsToComplete - first.workerSpeed();
		Assert.Equal(1, first.TurnsToCompleteTerraform(clean));
		Assert.NotSame(field, WorkerAI.MakeAiData(second, player)?.destination);
		second.currentAI = new WorkerAI(plan);
		await second.currentAI.PlayTurn(player, second);
		Assert.Same(strip[0], second.location);
		Assert.Null(second.WorkerJob);
	}

	[Fact]
	public void IdleFieldDoesNotPromiseFoodBeforeAReassignment() {
		player.isHuman = false;
		DryFarm();
		var field = town.location.neighbors[TileDirection.NORTHEAST];
		field.baseTerrainType = field.overlayTerrainType = strip[2].baseTerrainType;
		Assert.Contains(field, town.GetWorkableTiles());
		field.Pollute();
		var first = Worker(field);
		var second = Worker(field);
		player.tileKnowledge.knownTiles.Add(field);
		var clean = game.Terraforms.First(t => t.CleansPollution());
		clean.TurnsToComplete = 12;
		first.PerformTerraformAction(clean);
		first.WorkerProgressTowardsJob = clean.TurnsToComplete - first.workerSpeed() - second.workerSpeed();
		Assert.NotSame(field, WorkerAI.MakeAiData(second, player)?.destination);
		Assert.Null(field.personWorkingTile);
		Assert.True(field.HasPollution());
		Assert.Equal(-1, town.FoodGrowthPerTurn());
	}

	[Fact]
	public async Task IrrigationCrewJoinsWhenTheLastStoredMealRunsOut() {
		DryFarm();
		var field = strip[1];
		field.riverNortheast = true;
		var first = Worker(field);
		var second = Worker(field);
		irrigation.TurnsToComplete = 12;
		first.PerformTerraformAction(irrigation);
		first.WorkerProgressTowardsJob = irrigation.TurnsToComplete - first.workerSpeed() * 3;
		Assert.Equal(3, first.TurnsToCompleteTerraform(irrigation));
		town.foodStored = 1;
		player.isHuman = false;
		Assert.NotSame(field, WorkerAI.MakeAiData(second, player)?.destination);
		await first.PerformEndOfTurnAction();
		town.HandleCityGrowth(game);
		Assert.Equal(0, town.foodStored);
		Assert.Equal(2, first.TurnsToCompleteTerraform(irrigation));
		player.isHuman = true;
		Assert.NotSame(field, WorkerAI.MakeAiData(second, player)?.destination);
		player.isHuman = false;
		Assert.NotSame(field, WorkerAI.MakeAiData(second, player, idle: null, recruitment: true)?.destination);
		var plan = WorkerAI.MakeAiData(second, player);
		Assert.Same(field, plan.destination);
		Assert.Same(irrigation, plan.workerMove);
		second.currentAI = new WorkerAI(plan);
		await second.currentAI.PlayTurn(player, second);
		town.HandleCityGrowth(game);
		Assert.Equal(2, town.residents.Count);
		Assert.Equal(0, town.foodStored);
		Assert.Equal(0, town.FoodGrowthPerTurn());
	}

	[Fact]
	public async Task RecoverAnIdleFieldButDoNotFollowAnObsoleteCleanupOrder() {
		player.isHuman = false;
		var end = CityInteractions.BuildCity(strip[4], player, "Terminus");
		var rail = game.Terraforms.Single(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD);
		player.knownTechs.Add(rail.RequiredTech);
		rail.RequiredResources.Clear();
		for (int i = 1; i < 4; i++) road.OnComplete(player, strip[i]);
		var worker = Worker(strip[0]);
		if (strip[3].personWorkingTile is { } resident) {
			resident.tileWorked = Tile.NONE;
			strip[3].personWorkingTile = null;
		}
		Assert.Same(end, strip[3].owningCity);
		strip[3].Pollute();
		var job = WorkerAI.MakeAiData(worker, player);
		Assert.Same(strip[3], job.destination);
		Assert.True(job.workerMove.CleansPollution());
		Assert.False(job.pollutionOnly);
		worker.currentAI = new WorkerAI(job);
		strip[3].CleanPollution();
		await worker.currentAI.PlayTurn(player, worker);
		Assert.Same(strip[0], worker.location);
		Assert.Null(worker.WorkerJob);
		Assert.Same(rail, WorkerAI.MakeAiData(worker, player).workerMove);
	}

	[Fact]
	public async Task CleanTheCityAndItsFieldsBeforeExtendingRail() {
		player.isHuman = false;
		CityInteractions.BuildCity(strip[4], player, "Terminus");
		var rail = game.Terraforms.Single(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD);
		player.knownTechs.Add(rail.RequiredTech);
		rail.RequiredResources.Clear();
		for (int i = 1; i < 4; i++) road.OnComplete(player, strip[i]);
		var first = Worker(strip[0]);
		var second = Worker(strip[1]);
		strip[0].Pollute();
		strip[1].Pollute();
		var home = WorkerAI.MakeAiData(first, player);
		Assert.Same(strip[0], home.destination);
		Assert.True(home.workerMove.CleansPollution());
		Assert.False(home.pollutionOnly);
		first.currentAI = new WorkerAI(home);
		var field = WorkerAI.MakeAiData(second, player);
		Assert.Same(strip[1], field.destination);
		Assert.True(field.workerMove.CleansPollution());
		second.currentAI = new WorkerAI(field);
		foreach (var crew in new[] { first, second }) {
			for (int turn = 0; turn < 20 && crew.location.HasPollution(); turn++) {
				crew.OnBeginTurn();
				await crew.currentAI.PlayTurn(player, crew);
				await crew.PerformEndOfTurnAction();
			}
			Assert.False(crew.location.HasPollution());
		}
		Assert.Same(rail, WorkerAI.MakeAiData(second, player).workerMove);
	}

	[Fact]
	public async Task UpgradeTheTownCorridorWithoutDuplicatingRailOrders() {
		player.isHuman = false;
		CityInteractions.BuildCity(strip[4], player, "Terminus");
		var rail = game.Terraforms.First(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD);
		player.knownTechs.Add(rail.RequiredTech);
		rail.RequiredResources.Clear();
		for (int i = 1; i < 4; i++) road.OnComplete(player, strip[i]);
		var first = Worker(strip[0]);
		var second = Worker(strip[0]);
		var near = WorkerAI.MakeAiData(first, player);
		Assert.True(near.connectingRoad);
		Assert.Same(rail, near.workerMove);
		Assert.Same(strip[1], near.destination);
		first.currentAI = new WorkerAI(near);
		var next = WorkerAI.MakeAiData(second, player);
		Assert.Same(rail, next.workerMove);
		Assert.Same(strip[2], next.destination);
		await CompleteJob(first, near);
		Assert.True(strip[1].HasRailroad());
	}

	[Fact]
	public void FirstLuxuryIsWorthMoreToSettlersThanAnExportCopy() {
		player.isHuman = false;
		var luxury = game.Resources.First(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null);
		strip[4].Resource = luxury;
		float Score() => SettlerLocationAI.GetScoredSettlerCandidates(strip[0], player)[strip[4]];
		float first = Score();
		strip[0].Resource = luxury;
		game.InvalidateCachedTradeNetwork();
		Assert.True(Score() < first);
	}

	[Theory]
	[InlineData(true, true, 2)]
	[InlineData(false, true, 1)]
	[InlineData(true, false, 1)]
	public void RoadCrewPrioritizesTheLastRailInput(bool technology, bool otherInput, int destination) {
		player.isHuman = false;
		town.perPlayerCulture[player] = 100;
		game.UpdateTileOwners();
		var rail = game.Terraforms.Single(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD);
		// Reveal the deposits independently of the rail technology.
		foreach (var r in rail.RequiredResources) r.Prerequisite = null;
		player.knownTechs.Remove(rail.RequiredTech);
		if (technology) player.knownTechs.Add(rail.RequiredTech);
		if (otherInput) strip[0].Resource = rail.RequiredResources[0];
		strip[1].Resource = game.Resources.First(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null);
		strip[2].Resource = rail.RequiredResources[1];
		var worker = Worker(strip[2]);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Same(road, plan.workerMove);
		Assert.Same(strip[destination], plan.destination);
	}

	[Fact]
	public void AiRoadCrewPrioritizesFirstAccessOverAnotherExport() {
		player.isHuman = false;
		town.perPlayerCulture[player] = 100;
		game.UpdateTileOwners();
		var goods = game.Resources.Where(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null).Take(2).ToList();
		strip[0].Resource = strip[1].Resource = goods[0];
		strip[2].Resource = goods[1];
		var worker = Worker(strip[2]);
		Assert.Contains(goods[0], town.GetAccessibleResources(game));
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.True(plan.connectingRoad);
		Assert.Same(strip[2], plan.destination);
	}

	[Fact]
	public void LocalRecruitmentUsesIdleWorkersBeforeTakingPopulation() {
		player.units.RemoveAll(u => u.unitType.isWorker);
		var worker = Worker(strip[0]);
		var other = CityInteractions.BuildCity(strip[2], player, "Twin");
		RevealStrip();
		Assert.False(WorkerAI.LocalDemand(town, worker.unitType).needed);

		// The existing worker cannot fill the gap while working elsewhere.
		worker.WorkerJob = road;
		Assert.Equal((true, true), WorkerAI.LocalDemand(town, worker.unitType));
		other.SetItemBeingProduced(worker.unitType);
		Assert.Equal((true, false), WorkerAI.LocalDemand(town, worker.unitType));
		worker.nationality = game.players.First(p => p.civilization != player.civilization).civilization;
		Assert.Equal((true, true), WorkerAI.LocalDemand(town, worker.unitType));
	}

	[Fact]
	public void FirstLocalWorkerIsIndependentOfTransportAndIslandOrders() {
		player.units.RemoveAll(u => u.unitType.isWorker);
		var aboard = Worker(strip[0]);
		aboard.loadedOnUnitId = ID.None("Boat");
		var other = CityInteractions.BuildCity(strip[3], player, "Island");
		other.location.continent = town.location.continent + 1;
		other.SetItemBeingProduced(aboard.unitType);
		town.SetItemBeingProduced(aboard.unitType);
		Assert.Equal((true, true), WorkerAI.LocalDemand(town, aboard.unitType));
	}

	[Fact]
	public void ElectricityAndReplaceablePartsAffectDryLandAndCaptives() {
		var worker = Worker(strip[2]);
		Assert.False(strip[2].CanBeIrrigated(irrigation.Improvement, player));
		float before = worker.workerSpeed();
		player.AcquireTechs(game, [game.techs.Single(t => t.EnablesIrrigationEverywhere),
			game.techs.Single(t => t.DoublesWorkerRate)]);
		Assert.True(strip[2].CanBeIrrigated(irrigation.Improvement, player));
		Assert.False(strip[0].CanBeIrrigated(irrigation.Improvement, player));
		Assert.Equal(before * 2, worker.workerSpeed());
		worker.nationality = game.players.First(p => p.civilization != player.civilization && !p.isBarbarians).civilization;
		float captive = worker.workerSpeed();
		player.knownTechs.Remove(game.techs.Single(t => t.DoublesWorkerRate).id);
		Assert.Equal(captive, 2 * worker.workerSpeed());
	}

	[Fact]
	public void ArmorNeedsAluminumForBothProductionAndUpgrades() {
		var armor = game.unitPrototypes.Single(u => u.civilopediaEntry == "PRTO_Modern_Armor");
		var tank = game.unitPrototypes.Single(u => u.name == "Tank");
		player.knownTechs.UnionWith(game.techs.Select(t => t.id));
		var resources = game.Resources.Where(r => r.Key is "Oil" or "Rubber").ToHashSet();
		Assert.False(armor.CanProduce(town, resources));
		Assert.Null(tank.GetProducibleUpgrade(town, resources));
		resources.Add(game.Resources.Single(r => r.Key == "Aluminum"));
		Assert.True(armor.CanProduce(town, resources));
		Assert.Same(armor, tank.GetProducibleUpgrade(town, resources));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void LosingAndRestoringTheAluminumRoadChangesProductionAndUpgradeOrders(bool human) {
		player.isHuman = human;
		player.gold = 1000;
		player.knownTechs.UnionWith(game.techs.Select(t => t.id));
		town.AddBuilding(game.Buildings.Single(b => b.name == "Barracks"));
		var armor = game.unitPrototypes.Single(u => u.civilopediaEntry == "PRTO_Modern_Armor");
		var tank = game.unitPrototypes.Single(u => u.name == "Tank");
		var unit = game.SpawnUnit(player, tank, town.location);
		int cost = UnitUpgrade.Cost(player, tank, armor);
		Assert.True(cost > 0);
		string[] keys = ["Oil", "Rubber", "Aluminum"];
		for (int i = 0; i < keys.Length; i++) {
			strip[i].owningCity = town;
			strip[i].Resource = game.Resources.Single(r => r.Key == keys[i]);
			if (i > 0) road.OnComplete(player, strip[i]);
		}
		bool Upgrade() => human ? UnitUpgrade.Upgrade(game, unit) : PlayerAI.MaybeUpgradeUnits(player, game) > 0;
		Assert.Contains(armor, town.ListProductionOptions(game));
		Assert.Same(armor, UnitUpgrade.Target(game, unit));

		strip[2].overlays.Remove(road.Improvement);
		Assert.DoesNotContain(armor, town.ListProductionOptions(game));
		Assert.Contains(tank, town.ListProductionOptions(game));
		Assert.False(Upgrade());
		Assert.Same(tank, unit.unitType);
		Assert.Equal(1000, player.gold);

		road.OnComplete(player, strip[2]);
		Assert.Contains(armor, town.ListProductionOptions(game));
		Assert.True(Upgrade());
		Assert.Same(armor, unit.unitType);
		Assert.Equal(1000 - cost, player.gold);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task MixedCrewKeepsEarnedProgressWhenReplaceablePartsArrive(bool captiveFirst) {
		var first = Worker(strip[1]);
		var second = Worker(strip[1]);
		var captive = captiveFirst ? first : second;
		captive.nationality = game.players.First(p => p != player && !p.isBarbarians).civilization;
		var tech = game.techs.Single(t => t.DoublesWorkerRate);
		Assert.Equal(6, road.TurnsToComplete);
		first.PerformTerraformAction(road);
		second.PerformTerraformAction(road);
		Assert.Equal(2, first.TurnsToCompleteTerraform(road));
		await first.PerformEndOfTurnAction();
		await second.PerformEndOfTurnAction();
		Assert.Equal(3f, first.WorkerProgressTowardsJob + second.WorkerProgressTowardsJob);
		player.AcquireTechs(game, [tech]);
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var builder = loaded.mapUnits.Single(u => u.id == first.id);
		var helper = loaded.mapUnits.Single(u => u.id == second.id);
		Assert.Equal(3f, builder.WorkerProgressTowardsJob + helper.WorkerProgressTowardsJob);
		Assert.Equal(6f, builder.workerSpeed() + helper.workerSpeed());
		Assert.Equal(1, builder.TurnsToCompleteTerraform(builder.WorkerJob));
		TurnHandling.OnEndTurn(builder.owner);
		Assert.True(builder.location.IsRoaded());
		Assert.Null(builder.WorkerJob);
		Assert.Null(helper.WorkerJob);
	}

	[Theory]
	[InlineData("grassland")]
	[InlineData("tundra")]
	[InlineData("plains")]
	public async Task EngineeringAllowsPlantingAndOnlyOneChopReward(string terrain) {
		var tile = strip[1];
		tile.baseTerrainType = tile.overlayTerrainType = game.terrainTypes.Single(t => t.Key == terrain);
		var worker = Worker(tile);
		var plant = worker.unitType.terraformActions.Single(t => t.UIAction == C7Action.UnitPlantForest);
		var clear = worker.unitType.terraformActions.Single(t => t.UIAction == C7Action.UnitClearForest);
		Assert.False(worker.CanPerformTerraformAction(plant));
		player.AcquireTechs(game, [game.techs.Single(t => t.CivilopediaEntry == "TECH_Engineering")]);
		Assert.True(worker.CanPerformTerraformAction(plant));
		Assert.False(worker.CanPerformTerraformAction(plant, town.location));
		Assert.False(worker.CanPerformTerraformAction(plant, tile.neighbors.Values.First(t => t.overlayTerrainType.Key == "mountains")));
		road.OnComplete(player, tile);
		var mine = game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.MINE);
		tile.overlays.Add(mine);
		Assert.Same(mine, tile.overlays.GetReplacementTarget(plant));
		var preview = plant.PreviewYields(player, tile).Value;
		Assert.True(preview.Terrain.isForest());
		Assert.True(tile.overlays.HasImprovement(mine));
		Assert.False(tile.HasForest());
		Assert.Equal(9, worker.TurnsToCompleteTerraform(plant));
		worker.PerformTerraformAction(plant);
		for (int turn = 0; turn < 9; turn++) await worker.PerformEndOfTurnAction();
		Assert.True(tile.HasForest());
		Assert.True(tile.HasRoad());
		Assert.False(tile.overlays.HasImprovement(mine));
		Assert.False(worker.CanPerformTerraformAction(plant));
		Assert.True(worker.CanPerformTerraformAction(clear));
		Assert.Equal(preview.After, clear.PreviewYields(player, tile).Value.Before);
		town.SetItemBeingProduced(game.unitPrototypes.Single(u => u.name == "Tank"));
		clear.OnComplete(player, tile);
		Assert.Equal(terrain, tile.overlayTerrainType.Key);
		Assert.Equal(game.rules.ForestValueInShields, town.shieldsStored);
		plant.OnComplete(player, tile);
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var grove = loaded.map.tileAt(tile.XCoordinate, tile.YCoordinate);
		Assert.True(grove.HasForest());
		Assert.True(grove.hasHadForestCleared);
		loaded.Terraforms.Single(t => t.UIAction == C7Action.UnitClearForest).OnComplete(grove.OwningPlayer(), grove);
		Assert.Equal(terrain, grove.overlayTerrainType.Key);
		Assert.Equal(game.rules.ForestValueInShields, grove.OwningPlayer().cities.Single().shieldsStored);
	}

	[Theory]
	[InlineData(0.5f, 6)]
	[InlineData(1f, 3)]
	[InlineData(2f, 2)]
	public async Task CustomWorkerStrengthSurvivesJsonAndMatchesRoadEstimate(float strength, int turns) {
		var worker = Worker(strip[1]);
		worker.unitType.workerStrength = strength;
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var builder = loaded.mapUnits.Single(u => u.id == worker.id);
		var job = loaded.Terraforms.Single(t => t.ProvidesRoad());
		Assert.Equal(turns, builder.TurnsToCompleteTerraform(job));
		builder.PerformTerraformAction(job);
		for (int i = 0; i < turns; i++) {
			Assert.False(builder.location.IsRoaded());
			await builder.PerformEndOfTurnAction();
		}
		Assert.True(builder.location.IsRoaded());
	}

	[Fact]
	public void QueuedJobCannotFollowAMovedWorkerOrReplaceAnUnconfirmedImprovement() {
		var worker = Worker(strip[1]);
		var order = new MsgStartWorkerJob(worker, road);
		worker.location = strip[2];
		order.process();
		Assert.Null(worker.WorkerJob);
		worker.location = strip[1];
		var mine = game.Terraforms.First(t => t.Improvement?.key == Tile.TileOverlays.MINE);
		var dig = new MsgStartWorkerJob(worker, mine);
		strip[1].overlays.Add(irrigation.Improvement);
		dig.process();
		Assert.Null(worker.WorkerJob);
		Assert.True(worker.movementPoints.canMove);
		new MsgStartWorkerJob(worker, mine, irrigation.Improvement).process();
		Assert.Same(mine, worker.WorkerJob);
		order.process();
		Assert.Same(mine, worker.WorkerJob);
	}

	[Fact]
	public void FoundingRequiresTheOriginalSettlerOnTheChosenSite() {
		var settler = game.SpawnUnit(player, game.unitPrototypes.First(u => u.isSettler), strip[3]);
		settler.OnBeginTurn();
		var source = new UnitOrderSource(settler);
		Assert.True(settler.canBuildCity());
		settler.location = strip[4];
		new MsgBuildCity(source, "Wrong site").process();
		Assert.False(strip[4].HasCity());
		settler.location = strip[3];
		game.mapUnits.Remove(settler);
		new MsgBuildCity(source, "Missing settler").process();
		Assert.False(strip[3].HasCity());
	}

	[Fact]
	public void ZeroStrengthCannotStartAnEndlessJob() {
		var builder = Worker(strip[1]);
		builder.unitType.workerStrength = 0;
		Assert.False(builder.CanPerformTerraformAction(road));
		Assert.Equal(0, builder.TurnsToCompleteTerraform(road));
		Assert.Null(WorkerAI.GetTileImprovement(strip[1], builder, false, false));
	}

	[Fact]
	public void MixedCrewCanFinishImmediatelyWhenItExceedsTheRemainingWork() {
		var helper = Worker(strip[1]);
		var builder = Worker(strip[1]);
		helper.nationality = game.players.First(p => p != player && !p.isBarbarians).civilization;
		helper.WorkerJob = road;
		helper.WorkerProgressTowardsJob = 4;
		Assert.Equal(1, builder.TurnsToCompleteTerraform(road));
		builder.PerformTerraformAction(road);
		Assert.True(strip[1].IsRoaded());
		Assert.Null(builder.WorkerJob);
		Assert.Null(helper.WorkerJob);
	}

	private void DryFarm() {
		var farmer = town.residents.Single();
		if (farmer.tileWorked != Tile.NONE)
			farmer.tileWorked.personWorkingTile = null;
		farmer.tileWorked = strip[1];
		strip[1].personWorkingTile = farmer;
		town.AddDefaultCitizen(game);
		var other = town.residents.Last();
		if (other.tileWorked != Tile.NONE)
			other.tileWorked.personWorkingTile = null;
		other.tileWorked = town.location.neighbors[TileDirection.WEST];
		other.tileWorked.personWorkingTile = other;
		strip[2].owningCity = strip[3].owningCity = town;
		strip[2].baseTerrainType = strip[2].overlayTerrainType = game.terrainTypes.First(t => t.Key == "grassland");
		Assert.Equal(-1, town.FoodGrowthPerTurn());
		Assert.False(strip[1].CanBeIrrigated(irrigation.Improvement, player));
	}

	private async Task CompleteJob(MapUnit worker, WorkerAIData plan) {
		worker.currentAI = new WorkerAI(plan);
		for (int turn = 0; turn < 20; turn++) {
			worker.OnBeginTurn();
			await worker.currentAI.PlayTurn(player, worker);
			await worker.PerformEndOfTurnAction();
			if (plan.destination.overlays.HasImprovement(plan.workerMove.Improvement))
				return;
		}
		Assert.Fail($"Worker never completed {plan}");
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public async Task CarriesWaterAcrossAZeroGainSquareFromRiverOrLake(bool lake, bool replaceMine) {
		DryFarm();
		if (replaceMine) {
			player.isHuman = false;
			strip[1].overlays.Add(game.terrainImprovements.First(i => i.key == Tile.TileOverlays.MINE));
		}
		if (lake) {
			strip[4].baseTerrainType = strip[4].overlayTerrainType = game.terrainTypes.First(t => t.isWater());
			strip[4].isFreshWater = true;
		} else {
			strip[3].riverNortheast = true;
		}
		var worker = Worker(strip[0]);
		Assert.Equal(0, irrigation.CalculateAIScore(player, strip[2]));
		for (int i = 3; i >= 1; i--) {
			var plan = WorkerAI.MakeAiData(worker, player);
			Assert.Same(strip[i], plan.destination);
			Assert.Same(irrigation, plan.workerMove);
			await CompleteJob(worker, plan);
		}
		Assert.Equal(0, town.FoodGrowthPerTurn());
	}

	[Fact]
	public void DoesNotDigThroughAnExistingMine() {
		DryFarm();
		strip[3].riverNortheast = true;
		strip[2].overlays.Add(game.terrainImprovements.First(i => i.key == Tile.TileOverlays.MINE));
		var plan = WorkerAI.MakeAiData(Worker(strip[0]), player);
		Assert.Null(plan?.irrigationChain);
	}

	private Tile AddResourceSpur(Resource good) {
		var spur = strip[0].neighbors[TileDirection.WEST];
		spur.baseTerrainType = spur.overlayTerrainType = strip[1].baseTerrainType;
		spur.Resource = good;
		spur.owningCity = town;
		player.tileKnowledge.knownTiles.Add(spur);
		game.InvalidateCachedTradeNetwork();
		return spur;
	}

	[Theory]
	[InlineData(0, true, false, false, true)]
	[InlineData(10, true, false, false, true)]
	[InlineData(11, true, false, false, false)]
	[InlineData(1, false, false, false, false)]
	[InlineData(1, true, true, false, false)]
	[InlineData(1, true, false, true, false)]
	[InlineData(1, true, false, false, false, 0)]
	public async Task RestoreLuxuryLinkAcrossAnInteriorGapBeforeStartingAnExport(
			int age, bool luxury, bool reserved, bool firstSource, bool repair, int start = 1) {
		player.isHuman = false;
		var other = CityInteractions.BuildCity(strip[4], player, "Terminus");
		game.turn = 30;
		other.lastConquestTurn = game.turn - age;
		Resistance.StartResisting(other.residents.Single());
		road.OnComplete(player, strip[1]);
		road.OnComplete(player, strip[3]);
		var good = game.Resources.First(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null);
		if (luxury) strip[0].Resource = good;
		if (reserved)
			Worker(strip[1]).currentAI = new WorkerAI(new WorkerAIData { destination = strip[2], workerMove = road });
		var worker = Worker(strip[start]);
		var spur = AddResourceSpur(firstSource ? game.Resources.First(r => r.Category == ResourceCategory.LUXURY
			&& r.Prerequisite == null && r != good) : good);
		Assert.DoesNotContain(good, other.GetAccessibleResources(game));
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.True(plan.connectingRoad);
		Assert.Same(repair ? strip[2] : spur, plan.destination);
		if (repair) {
			await CompleteJob(worker, plan);
			Assert.Contains(good, other.GetAccessibleResources(game));
		}
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(1, true)]
	public async Task RoadRestoresTheHarvestOnlyWithANewLuxury(int gaps, bool delayedPair = false) {
		player.isHuman = false;
		player.luxuryRate = 0;
		player.PersonalDifficulty(game).NumberOfCitizensBornContent = 1;
		var other = CityInteractions.BuildCity(strip[4], player, "Border");
		other.lastConquestTurn = game.turn;
		var fields = other.GetWorkableTiles();
		foreach (var tile in fields) {
			tile.baseTerrainType = tile.overlayTerrainType = game.terrainTypes.First(t => t.Key == "plains");
			tile.Resource = Resource.NONE;
			tile.overlays.Clear();
		}
		var farmer = other.residents.Single();
		if (farmer.tileWorked != Tile.NONE) farmer.tileWorked.personWorkingTile = null;
		farmer.tileWorked = strip[3];
		strip[3].personWorkingTile = farmer;
		other.AddCitizen(new CityResident { city = other, nationality = player.civilization,
			citizenType = player.GetKnownSpecialists(game).MaxBy(t => t.Luxuries) });
		if (gaps < 3) road.OnComplete(player, strip[1]);
		if (gaps < 2) road.OnComplete(player, strip[3]);
		var good = game.Resources.First(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null);
		strip[0].Resource = good;
		var worker = Worker(strip[1]);
		Assert.Equal(-1, other.FoodGrowthPerTurn());
		Assert.False(CityTileAssignmentAI.RescueHarvest(other, game));
		Assert.Null(WorkerAI.RestoreHarvestLink(worker, [other], [strip[1], strip[2], strip[3]]));
		strip[4].Resource = good;
		game.InvalidateCachedTradeNetwork();
		Assert.Null(WorkerAI.RestoreHarvestLink(worker, [other], []));
		strip[4].Resource = Resource.NONE;
		game.InvalidateCachedTradeNetwork();
		if (delayedPair) {
			game.turn += 2;
			var helper = Worker(strip[1]);
			WorkerAI.CoordinateRoads(player, []);
			Assert.Same(road, Assert.IsType<WorkerAI>(worker.currentAI).PlannedJob);
			Assert.Same(road, Assert.IsType<WorkerAI>(helper.currentAI).PlannedJob);
			return;
		}
		for (int left = gaps; left > 1; --left) {
			var section = WorkerAI.MakeAiData(worker, player);
			Assert.Same(other, section.harvestTarget);
			if (left == 3) {
				// The other crew can work ahead without claiming the same gap.
				var second = Worker(strip[3]);
				var parallel = WorkerAI.RestoreHarvestLink(second, [other], [section.destination]);
				Assert.Same(strip[3], parallel.destination);
				Assert.Same(other, parallel.harvestTarget);
			}
			Assert.Same(strip[4 - left], section.destination);
			Assert.DoesNotContain(good, other.GetLuxuries(game).Keys);
			await CompleteJob(worker, section);
		}
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Same(strip[gaps == 1 ? 2 : 3], plan.destination);
		Assert.NotNull(plan.supplyLink);
		await CompleteJob(worker, plan);
		Assert.Contains(good, other.GetLuxuries(game).Keys);
		Assert.True(CityTileAssignmentAI.RescueHarvest(other, game));
		Assert.Equal(0, other.FoodGrowthPerTurn());
		Assert.Equal(City.Mood.Happy, other.RecalculateCitizenMoods(game));
	}

	private City OccupiedRoadGap() {
		player.isHuman = false;
		var city = CityInteractions.BuildCity(strip[4], player, "Occupation");
		city.lastConquestTurn = game.turn;
		while (city.residents.Count < 6)
			city.AddCitizen(new CityResident { city = city, nationality = player.civilization,
				citizenType = game.citizenTypes.First(t => t.IsDefaultCitizen), tileWorked = Tile.NONE });
		foreach (var resident in city.residents.Take(2))
			Resistance.StartResisting(resident);
		var goods = game.Resources.Where(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null).Take(2).ToList();
		strip[0].Resource = goods[0];
		strip[1].Resource = goods[1];
		strip[1].owningCity = town;
		road.OnComplete(player, strip[1]);
		road.OnComplete(player, strip[3]);
		RevealStrip();
		return city;
	}

	[Fact]
	public async Task TwoWorkersFinishCaptureLinkWithoutCampaign() {
		var city = OccupiedRoadGap();
		var first = Worker(strip[1]);
		var second = Worker(strip[1]);
		var third = Worker(strip[1]);
		Assert.Null(player.campaign);
		Assert.Empty(city.GetLuxuries(game));
		WorkerAI.CoordinateRoads(player, []);
		Assert.Same(road, Assert.IsType<WorkerAI>(first.currentAI).PlannedJob);
		Assert.Same(road, Assert.IsType<WorkerAI>(second.currentAI).PlannedJob);
		Assert.Null(third.currentAI);
		for (int i = 0; i < 3 && !strip[2].IsRoaded(); i++) {
			foreach (var worker in new[] { first, second }) {
				worker.OnBeginTurn();
				await worker.currentAI.PlayTurn(player, worker);
			}
			TurnHandling.OnEndTurn(player);
			game.turn++;
		}
		Assert.True(strip[2].IsRoaded());
		Assert.Equal(2, city.GetLuxuries(game).Count);
	}

	[Theory]
	[InlineData("human")]
	[InlineData("assigned")]
	[InlineData("stockpile")]
	[InlineData("duplicate")]
	[InlineData("urgent")]
	[InlineData("late")]
	[InlineData("finished")]
	[InlineData("threat")]
	public void CapturePairNeedsTwoAvailableWorkersAndAnEarlierFinish(string reason) {
		var city = OccupiedRoadGap();
		var first = Worker(strip[1]);
		var second = Worker(strip[1]);
		switch (reason) {
			case "human": player.isHuman = true; break;
			case "stockpile": city.foodStored = 20; break;
			case "duplicate": strip[1].Resource = strip[0].Resource; game.InvalidateCachedTradeNetwork(); break;
			case "urgent":
				second.currentAI = new WorkerAI(new WorkerAIData { destination = strip[1], workerMove = irrigation, relieveShortage = true });
				break;
			case "late": game.turn++; break;
			case "finished": road.TurnsToComplete = 1; break;
			case "threat":
				var enemy = game.players.First(p => p != player && !p.isBarbarians);
				player.EnsureRelationshipExists(enemy);
				player.DeclareWarOn(enemy, game.turn);
				game.SpawnUnit(enemy, game.unitPrototypes.First(p => p.name == "Warrior"), strip[3]);
				player.tileKnowledge.activeTiles.Add(strip[3]);
				break;
		}
		var prior = second.currentAI;
		WorkerAI.CoordinateRoads(player, reason == "assigned" ? [second] : []);
		Assert.Null(first.currentAI);
		Assert.Same(prior, second.currentAI);
	}

	[Fact]
	public async Task CrewRechecksThreatBeforeMoving() {
		OccupiedRoadGap();
		var worker = Worker(strip[1]);
		Worker(strip[1]);
		WorkerAI.CoordinateRoads(player, []);
		Assert.NotNull(worker.currentAI);
		var enemy = game.players.First(p => p != player && !p.isBarbarians);
		player.EnsureRelationshipExists(enemy);
		player.DeclareWarOn(enemy, game.turn);
		game.SpawnUnit(enemy, game.unitPrototypes.First(p => p.name == "Warrior"), strip[3]);
		player.tileKnowledge.activeTiles.Add(strip[3]);
		Assert.Equal(C7GameData.UnitAI.Result.Done, await worker.currentAI.PlayTurn(player, worker));
		Assert.Same(strip[1], worker.location);
		Assert.Null(worker.WorkerJob);
	}

	[Theory]
	[InlineData(true, true)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	public void IdleCrewFollowsVisibleLandOffensiveWithoutCampaign(bool visible, bool troops) {
		var worker = PrepareFront();
		var partner = Worker(strip[0]);
		player.campaign = null;
		var goods = game.Resources.Where(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null).Take(3).ToList();
		strip[0].Resource = goods[0];
		var spur = AddResourceSpur(goods[1]);
		road.OnComplete(player, spur);
		var other = strip[0].neighbors[TileDirection.NORTH];
		other.owningCity = town;
		other.Resource = goods[2];
		road.OnComplete(player, other);
		road.OnComplete(player, strip[3]);
		strip[1].owningCity = strip[2].owningCity = null;
		if (troops)
			for (int i = 0; i < 4; i++)
				game.SpawnUnit(player, game.unitPrototypes.First(p => p.name == "Warrior"), strip[0]);
		RevealStrip();
		player.tileKnowledge.activeTiles.Clear();
		player.tileKnowledge.activeTiles.UnionWith(strip.Take(visible ? 5 : 3));
		Assert.Equal(3, town.GetLuxuries(game).Count);
		WorkerAI.CoordinateRoads(player, []);
		Assert.Equal(visible && troops, worker.currentAI is WorkerAI);
		Assert.Equal(visible && troops, partner.currentAI is WorkerAI);
	}

	private MapUnit PrepareFront() {
		var enemy = game.players.First(p => !p.isHuman && !p.isBarbarians);
		player.isHuman = false;
		var target = CityInteractions.BuildCity(strip[4], enemy, "Objective");
		player.EnsureRelationshipExists(enemy);
		player.DeclareWarOn(enemy, game.turn);
		player.campaign = new CampaignPlan(enemy.id, target.id, town.id, game.turn, false, true);
		strip[1].owningCity = strip[2].owningCity = town;
		strip[3].owningCity = target;
		strip[0].Resource = game.Resources.First(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null);
		return Worker(strip[0]);
	}

	[Fact]
	public async Task CampaignRoadStopsAtOurBorder() {
		var worker = PrepareFront();
		for (int i = 1; i <= 2; ++i) {
			var section = WorkerAI.PrepareApproach(worker, []);
			Assert.NotNull(section);
			Assert.Same(strip[i], section.destination);
			Assert.Same(strip[4].cityAtTile, section.advanceTarget);
			await CompleteJob(worker, section);
		}
		Assert.Null(WorkerAI.PrepareApproach(worker, []));
		Assert.False(strip[3].IsRoaded());
	}

	[Theory]
	[InlineData("cancel")]
	[InlineData("hidden")]
	[InlineData("neutral")]
	[InlineData("threat")]
	[InlineData("overseas")]
	[InlineData("no goods")]
	[InlineData("human")]
	public async Task RecheckCampaignBeforeSendingWorker(string change) {
		var worker = PrepareFront();
		var plan = WorkerAI.PrepareApproach(worker, []);
		Assert.NotNull(plan);
		Assert.Null(WorkerAI.PrepareApproach(worker, [strip[1], strip[2]]));
		switch (change) {
			case "cancel": player.campaign = null; break;
			case "hidden": player.tileKnowledge.knownTiles.Remove(strip[4]); break;
			case "neutral": strip[1].owningCity = null; break;
			case "threat":
				game.SpawnUnit(strip[4].cityAtTile.owner, game.unitPrototypes.First(p => p.name == "Warrior"), strip[3]);
				player.tileKnowledge.activeTiles.Add(strip[3]);
				break;
			case "overseas": player.campaign = player.campaign with { Overseas = true }; break;
			case "no goods": strip[0].Resource = Resource.NONE; game.InvalidateCachedTradeNetwork(); break;
			case "human": player.isHuman = true; break;
		}
		Assert.Null(WorkerAI.PrepareApproach(worker, []));
		C7GameData.UnitAI ai = new WorkerAI(plan);
		Assert.Equal(C7GameData.UnitAI.Result.Done, await ai.PlayTurn(player, worker));
		Assert.Same(strip[0], worker.location);
		Assert.Null(worker.WorkerJob);
	}

	[Fact]
	public async Task AbandonSupplyRepairWhenAnotherRoadSectionIsLost() {
		player.isHuman = false;
		var other = CityInteractions.BuildCity(strip[4], player, "Terminus");
		other.lastConquestTurn = game.turn;
		Resistance.StartResisting(other.residents.Single());
		road.OnComplete(player, strip[1]);
		road.OnComplete(player, strip[3]);
		strip[0].Resource = game.Resources.First(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null);
		var worker = Worker(strip[1]);
		AddResourceSpur(strip[0].Resource);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Same(strip[2], plan.destination);
		Assert.NotNull(plan.supplyLink);
		strip[3].overlays.Clear();
		game.InvalidateCachedTradeNetwork();
		C7GameData.UnitAI ai = new WorkerAI(plan);
		Assert.Equal(C7GameData.UnitAI.Result.Done, await ai.PlayTurn(player, worker));
		Assert.Same(strip[1], worker.location);
		Assert.Null(worker.WorkerJob);
	}

	[Fact]
	public void FinishTownLinkRequiresOneAccessibleUnreservedGap() {
		var other = CityInteractions.BuildCity(strip[4], player, "Terminus");
		var worker = Worker(strip[0]);
		WorkerAIData Plan(params Tile[] reserved) =>
			WorkerAI.FinishTownLink(worker, road, town, [other.location], reserved.ToHashSet());
		Assert.Null(Plan());
		road.OnComplete(player, strip[1]);
		road.OnComplete(player, strip[2]);
		RevealStrip();
		Assert.Same(strip[3], Plan().destination);
		Assert.Null(Plan(strip[3]));
		player.tileKnowledge.knownTiles.Remove(strip[3]);
		Assert.Null(Plan());
	}

	[Fact]
	public async Task WorkersSplitRoadGapsAndJoinTheTwoTowns() {
		var other = CityInteractions.BuildCity(strip[4], player, "Terminus");
		strip[2].overlays.Add(road.Improvement);
		Assert.False(game.GetTradeNetwork().ConnectedToCapital(player, other));
		var first = Worker(strip[0]);
		var second = Worker(strip[0]);
		var near = WorkerAI.MakeAiData(first, player);
		Assert.True(near.connectingRoad);
		Assert.Same(strip[1], near.destination);
		first.currentAI = new WorkerAI(near);
		var far = WorkerAI.MakeAiData(second, player);
		Assert.True(far.connectingRoad);
		Assert.Same(strip[3], far.destination);
		await CompleteJob(first, near);
		await CompleteJob(second, far);
		Assert.True(game.GetTradeNetwork().ConnectedToCapital(player, other));
	}

	[Fact]
	public void CancellingAnOrderReleasesTheGapForAnotherWorker() {
		CityInteractions.BuildCity(strip[2], player, "Twin");
		var first = Worker(strip[1]);
		var second = Worker(strip[0]);
		first.Automate();
		Assert.Same(road, first.WorkerJob);
		Assert.False(WorkerAI.MakeAiData(second, player)?.connectingRoad ?? false);
		new MsgDoStopWorkerAction(first).process();
		Assert.Equal(MapUnit.AutomationMode.None, first.automation);
		Assert.Null(first.automationTarget);
		Assert.True(WorkerAI.MakeAiData(second, player).connectingRoad);
	}

	[Fact]
	public void BuildingTheSharedRoadConnectsBothCityCentres() {
		var other = CityInteractions.BuildCity(strip[2], player, "Twin");
		road.OnComplete(player, strip[1]);
		Assert.True(town.location.IsRoaded());
		Assert.True(other.location.IsRoaded());
		Assert.True(game.GetTradeNetwork().ConnectedToCapital(player, other));
	}

	[Theory]
	[InlineData(ResourceCategory.LUXURY)]
	[InlineData(ResourceCategory.STRATEGIC)]
	public async Task FillsGapToARoadedResource(ResourceCategory category) {
		town.perPlayerCulture[player] = 100;
		game.UpdateTileOwners();
		var resource = game.Resources.First(r => r.Category == category);
		if (resource.Prerequisite != null)
			player.knownTechs.Add(resource.Prerequisite);
		strip[2].Resource = resource;
		strip[2].overlays.Add(road.Improvement);
		var worker = Worker(strip[0]);
		Assert.DoesNotContain(resource, town.GetAccessibleResources(game));
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.True(plan.connectingRoad);
		Assert.Same(strip[1], plan.destination);
		await CompleteJob(worker, plan);
		Assert.Contains(resource, town.GetAccessibleResources(game));
	}

	[Fact]
	public async Task FinishesWorkInProgressAfterReloadBeforePlanningARoute() {
		CityInteractions.BuildCity(strip[4], player, "Terminus");
		var worker = Worker(strip[1]);
		var mine = game.Terraforms.First(t => t.Improvement?.key == Tile.TileOverlays.MINE);
		worker.PerformTerraformAction(mine);
		await worker.PerformEndOfTurnAction();
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var builder = loaded.GetUnit(worker.id);
		Assert.Null(builder.currentAI);
		Assert.True(builder.WorkerProgressTowardsJob > 0);
		var plan = WorkerAI.MakeAiData(builder, builder.owner);
		Assert.Same(builder.location, plan.destination);
		Assert.Equal(mine.Id, plan.workerMove.Id);
		await CompleteJob(builder, plan);
		Assert.True(WorkerAI.MakeAiData(builder, builder.owner).connectingRoad);
	}

	[Fact]
	public async Task RepairsMissingRoadToAnExistingColony() {
		var resource = game.Resources.First(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null);
		strip[2].Resource = resource;
		strip[2].overlays.Add(road.Improvement);
		Assert.True(Colonies.BuildColony(Worker(strip[2])));
		var worker = Worker(strip[0]);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.True(plan.connectingRoad);
		Assert.Same(strip[1], plan.destination);
		await CompleteJob(worker, plan);
		Assert.Contains(resource, town.GetAccessibleResources(game));
	}

	[Fact]
	public void DoesNotPlanAcrossUnknownOrForeignLand() {
		CityInteractions.BuildCity(strip[4], player, "Terminus");
		var worker = Worker(strip[0]);
		player.tileKnowledge.knownTiles.Remove(strip[2]);
		Assert.False(WorkerAI.MakeAiData(worker, player)?.connectingRoad ?? false);
		player.tileKnowledge.knownTiles.Add(strip[2]);
		strip[2].owningCity = CityInteractions.BuildCity(strip[2], game.players.First(p => !p.isHuman && !p.isBarbarians), "Foreign");
		RevealStrip();
		Assert.False(WorkerAI.MakeAiData(worker, player)?.connectingRoad ?? false);
	}
}
