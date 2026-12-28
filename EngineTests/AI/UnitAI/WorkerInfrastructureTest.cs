using System.Linq;
using System.Threading.Tasks;
using C7Engine;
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
