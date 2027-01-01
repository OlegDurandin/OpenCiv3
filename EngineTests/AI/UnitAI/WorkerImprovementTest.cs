using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI.UnitAI;

public class WorkerImprovementTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData game;
	private readonly Player player;
	private readonly City city;
	private readonly Tile field;
	private readonly Tile mountain;
	private readonly Terraform mine;
	private readonly Terraform irrigation;

	public WorkerImprovementTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		player = game.players.First(p => p.isHuman);
		player.civilization.traits.Clear();
		player.government = new Government { hasTilePenalty = true };
		mine = game.Terraforms.First(t => t.Improvement?.key == Tile.TileOverlays.MINE);
		irrigation = game.Terraforms.First(t => t.Improvement?.key == Tile.TileOverlays.IRRIGATION);

		var site = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.HasCity() && !t.unitsOnTile.Any()
			&& t.neighbors.Values.All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity() && !n.unitsOnTile.Any()));
		city = CityInteractions.BuildCity(site, player, "Riverside");
		field = site.neighbors.Values.First();
		mountain = site.neighbors.Values.First(t => t != field && t.neighbors.Values.Contains(field));
		foreach (var tile in site.neighbors.Values) {
			tile.Resource = Resource.NONE;
			tile.overlays.Clear();
		}
		SetTerrain(field, "plains");
		SetTerrain(mountain, "mountains");
		field.riverNortheast = true;
		Work(city.residents.Single(), field);
	}

	private void SetTerrain(Tile tile, string key) {
		tile.baseTerrainType = tile.overlayTerrainType = game.terrainTypes.First(t => t.Key == key);
	}

	private void Work(CityResident resident, Tile tile) {
		if (resident.tileWorked != Tile.NONE)
			resident.tileWorked.personWorkingTile = null;
		resident.tileWorked = tile;
		tile.personWorkingTile = resident;
	}

	private void CreateShortage() {
		city.AddDefaultCitizen(game);
		Work(city.residents.Last(), mountain);
		Assert.Equal(-1, city.FoodGrowthPerTurn());
	}

	private MapUnit Worker(Tile tile) {
		game.SpawnUnit(player, game.unitPrototypes.First(u => u.name == "Worker"), tile);
		var worker = player.units.Last();
		worker.OnBeginTurn();
		return worker;
	}

	[Fact]
	public void WorkersSupportWonderProductionUnlessTheTownGoesHungry() {
		player.government = new Government();
		player.isHuman = false;
		city.SetItemBeingProduced(game.Buildings.First(b => b.IsGreatWonder()));
		Assert.True(mine.CalculateAIScore(player, field) > irrigation.CalculateAIScore(player, field));
		CreateShortage();
		Assert.True(irrigation.CalculateAIScore(player, field) > mine.CalculateAIScore(player, field));
		Assert.Equal(GovernorFocus.Manual, city.Governor);
	}

	[Fact]
	public void IpadJobSearchPreservesDistanceYieldAndStableTies() {
		var worker = Worker(field);
		var candidates = city.location.neighbors.Values.ToList();
		var idle = new WorkerAI.IdleWorkers();
		foreach (bool shortage in new[] { false, true }) {
			var expected = candidates.OrderBy(t => t.DistanceTo(field))
				.ThenByDescending(t => CityTileAssignmentAI.CalculateTileYieldScore(t, 2, player))
				.Select(t => (t, WorkerAI.GetTileImprovement(t, worker, false, shortage)))
				.Where(pair => pair.Item2 != null).ToList();
			if (!shortage) Assert.True(expected.Count > 1);
			Assert.Equal(expected, WorkerAI.RankedJobs(worker, candidates, shortage).ToList());
			Assert.Equal(expected, WorkerAI.RankedJobs(worker, candidates, shortage, idle).ToList());
			Assert.Equal(expected, WorkerAI.RankedJobs(Worker(field), candidates, shortage, idle).ToList());
		}
	}

	[Fact]
	public void IpadWorkerRankingMatchesOrdinarySelection() {
		var worker = Worker(field);
		// Human automation always uses the ordinary ranking on both platforms.
		void Compare() {
			foreach (var tile in city.location.neighbors.Values)
				foreach (bool shortage in new[] { false, true })
					Assert.Same(WorkerAI.GetTileImprovement(tile, worker, false, shortage),
						WorkerAI.BestAiImprovement(tile, worker, shortage));
		}
		Compare();
		CreateShortage();
		field.overlays.Add(mine.Improvement);
		Compare();
	}

	[Fact]
	public void WorkerForecastUsesNetYieldsAndLeavesExistingDevelopmentIntact() {
		SetTerrain(field, "grassland");
		var plain = irrigation.PreviewYields(player, field).Value;
		Assert.Equal(plain.Before, plain.After);
		field.overlays.Add(game.terrainImprovements.First(i => i.key == Tile.TileOverlays.RAILROAD));
		field.overlays.Add(mine.Improvement);
		var change = irrigation.PreviewYields(player, field).Value;
		Assert.True(change.After.Food > change.Before.Food);
		Assert.True(change.After.Shields < change.Before.Shields);
		Assert.True(field.HasRailroad());
		Assert.Same(mine.Improvement, field.overlays.GetReplacementTarget(irrigation));
		Assert.Equal(field.ProductionYield(city).yield, change.Before.Shields);
		irrigation.OnComplete(player, field);
		Assert.Equal(field.FoodYield(city).yield, change.After.Food);
		Assert.Equal(field.ProductionYield(city).yield, change.After.Shields);
		Assert.Equal(field.CommerceYield(city).yield, change.After.Commerce);
	}

	[Fact]
	public void PreviewClearingAndCleanupNeverApplyTheRealEffects() {
		field.overlayTerrainType = game.terrainTypes.First(t => t.Key == "forest");
		field.hasHadForestCleared = false;
		var chop = game.Terraforms.First(t => t.UIAction == C7Action.UnitClearForest);
		int stored = city.shieldsStored;
		var forecast = chop.PreviewYields(player, field).Value;
		Assert.Same(field.baseTerrainType, forecast.Terrain);
		Assert.Equal("forest", field.overlayTerrainType.Key);
		Assert.False(field.hasHadForestCleared);
		Assert.Equal(stored, city.shieldsStored);

		field.Pollute();
		var clean = game.Terraforms.First(t => t.CleansPollution()).PreviewYields(player, field).Value;
		Assert.True(field.HasPollution());
		Assert.Equal(0, clean.Before.Food);
		Assert.Equal(forecast.Before, clean.After);
	}

	[Fact]
	public void ForecastAccountsForFractionalProgressOfOtherWorkers() {
		var helper = Worker(field);
		var worker = Worker(field);
		helper.WorkerJob = mine;
		helper.WorkerProgressTowardsJob = field.overlayTerrainType.movementCost * mine.TurnsToComplete - 4.5f;
		player.civilization.traits.Add(Civilization.Trait.Industrious);
		helper.nationality = new Civilization("Foreign");
		Assert.Equal(4.5f, helper.workerSpeed() + worker.workerSpeed());
		Assert.Equal(1, worker.TurnsToCompleteTerraform(mine));
	}

	[Fact]
	public void DespotismUsesActualYieldAndPreviewLeavesLayersAlone() {
		SetTerrain(field, "grassland");
		Assert.Equal(0, irrigation.CalculateAIScore(player, field));
		Assert.True(mine.CalculateAIScore(player, field) > 0);
		field.overlays.Add(game.terrainImprovements.First(i => i.key == Tile.TileOverlays.RAILROAD));
		Assert.True(irrigation.CalculateAIScore(player, field) > 0);
		Assert.True(field.HasRailroad());
		Assert.False(field.HasIrrigation());
		Assert.Equal(2, field.FoodYield(city).yield);
	}

	[Fact]
	public void ChoosesMineWithSpareFoodOrProductionFocus() {
		player.government = new Government();
		Assert.True(irrigation.CalculateAIScore(player, field) > mine.CalculateAIScore(player, field));
		city.Governor = GovernorFocus.Production;
		Assert.True(mine.CalculateAIScore(player, field) > irrigation.CalculateAIScore(player, field));
		city.Governor = GovernorFocus.Balanced;
		SetTerrain(field, "grassland");
		Assert.True(mine.CalculateAIScore(player, field) > irrigation.CalculateAIScore(player, field));
	}

	[Fact]
	public void OnlyHungryAiCanReplaceMineAndDoesNotUndoIrrigation() {
		field.overlays.Add(mine.Improvement);
		CreateShortage();
		Assert.Equal(0, irrigation.CalculateAIScore(player, field));
		player.isHuman = false;
		Assert.True(irrigation.CalculateAIScore(player, field) > 0);
		Assert.Same(mine.Improvement, field.overlays.ImprovementAtLayer(mine.Improvement.layer));
		irrigation.OnComplete(player, field);
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Equal(0, mine.CalculateAIScore(player, field));
		Assert.NotSame(mine, WorkerAI.MakeAiData(Worker(field), player)?.workerMove);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task IrrigatesAnUnusedFieldOnlyWhileTheTownNeedsIt(bool recovered) {
		player.isHuman = false;
		CreateShortage();
		var forest = city.location.neighbors.Values.First(t => t != field && t != mountain);
		SetTerrain(forest, "forest");
		Work(city.residents.First(), forest);
		Assert.Equal(-1, city.FoodGrowthPerTurn());
		var worker = Worker(field);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Same(city, plan.farmFor);
		Assert.Same(field, plan.destination);
		Assert.Same(irrigation, plan.workerMove);
		if (recovered)
			SetTerrain(mountain, "grassland");
		C7GameData.UnitAI ai = new WorkerAI(plan);
		await ai.PlayTurn(player, worker);
		Assert.Same(recovered ? null : irrigation, worker.WorkerJob);
		Assert.Null(field.personWorkingTile);
	}

	[Theory]
	[InlineData(0, true)]
	[InlineData(1, false)]
	public void CapturedTownCanPrepareASpareFarmWhileAllWorkedFieldsAreReserved(int stored, bool urgent) {
		player.isHuman = false;
		CreateShortage();
		city.lastConquestTurn = game.turn;
		city.foodStored = stored;
		var forest = city.location.neighbors.Values.First(t => t != field && t != mountain);
		SetTerrain(forest, "forest");
		Work(city.residents.First(), forest);
		foreach (var resident in city.residents)
			Worker(city.location).currentAI = new WorkerAI(new C7GameData.AIData.WorkerAIData { destination = resident.tileWorked });
		var worker = Worker(field);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Equal(urgent, plan?.farmFor == city);
		if (urgent) {
			Assert.Same(field, plan.destination);
			Assert.Same(irrigation, plan.workerMove);
			Assert.True(plan.relieveShortage);
		}
	}

	[Theory]
	[InlineData(4, false, true)]
	[InlineData(5, false, false)]
	[InlineData(1, true, false)]
	public void ForecastIncludesTheFieldAThirdCitizenCouldWork(int turns, bool spare, bool prepare) {
		player.isHuman = false;
		foreach (var tile in city.GetWorkableTiles()) SetTerrain(tile, "mountains");
		SetTerrain(field, "plains");
		CreateShortage();
		SetTerrain(mountain, "grassland");
		if (spare) SetTerrain(city.GetWorkableTiles().First(t => t != field && t != mountain), "plains");
		Assert.Equal(1, city.FoodGrowthPerTurn());
		city.foodStored = city.FoodNeededToGrow() - turns;
		Assert.Equal(turns, city.TurnsUntilGrowth());
		var plan = WorkerAI.MakeAiData(Worker(field), player);
		Assert.Equal(prepare, plan?.growthFarmFor == city);
		if (!prepare) return;
		Assert.Same(field, plan.destination);
		Assert.Same(irrigation, plan.workerMove);
		Assert.Equal(2, city.residents.Count);
		Assert.Equal(turns, city.TurnsUntilGrowth());
	}

	[Fact]
	public async Task VacantFieldCanFeedTheFirstResidentReturningToWork() {
		var returning = PrepareOccupiedTown();
		var worker = Worker(field);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Same(city, plan?.farmFor);
		Assert.Same(field, plan.destination);
		Assert.Same(irrigation, plan.workerMove);
		Assert.True(plan.relieveShortage);
		Assert.Null(field.personWorkingTile);
		Assert.True(returning.isResisting);
		// A fast crew completes the job before resistance is resolved.
		irrigation.TurnsToComplete = 2;
		C7GameData.UnitAI ai = new WorkerAI(plan);
		await ai.PlayTurn(player, worker);
		await worker.PerformEndOfTurnAction();
		Assert.True(field.HasIrrigation());
		Assert.Null(field.personWorkingTile);
		Resistance.QuellResisters(city, game);
		Assert.False(returning.isResisting);
		Assert.Same(returning, field.personWorkingTile);
		Assert.Equal(0, city.FoodGrowthPerTurn());
		city.HandleCityGrowth(game);
		Assert.Equal(2, city.residents.Count);
	}

	[Theory]
	[InlineData(4, true)]
	[InlineData(6, false)]
	public async Task HelpOnVacantFieldMustFinishBeforeQuelling(int cost, bool help) {
		var returning = PrepareOccupiedTown();
		irrigation.TurnsToComplete = cost;
		var lead = Worker(field);
		lead.currentAI = new WorkerAI(WorkerAI.MakeAiData(lead, player));
		await lead.currentAI.PlayTurn(player, lead);
		Assert.Same(irrigation, lead.WorkerJob);
		var second = Worker(field);
		var plan = WorkerAI.MakeAiData(second, player);
		Assert.Equal(help, plan?.harvestHelper == true);
		if (!help) return;
		Assert.Same(field, plan.destination);
		Assert.Same(irrigation, plan.workerMove);
		second.currentAI = new WorkerAI(plan);
		await second.currentAI.PlayTurn(player, second);
		Assert.True(field.HasIrrigation());
		Assert.Null(lead.WorkerJob);
		Assert.Null(second.WorkerJob);
		Resistance.QuellResisters(city, game);
		Assert.Same(returning, field.personWorkingTile);
		Assert.Equal(0, city.FoodGrowthPerTurn());
	}

	[Fact]
	public async Task VacantFarmOrderExpiresWhenTheGarrisonLeaves() {
		PrepareOccupiedTown();
		var worker = Worker(field);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Same(city, plan?.farmFor);
		city.location.unitsOnTile.Single(u => u.unitType.name == "Warrior").RemoveFromPlay();
		C7GameData.UnitAI ai = new WorkerAI(plan);
		Assert.Equal(C7GameData.UnitAI.Result.Done, await ai.PlayTurn(player, worker));
		Assert.Null(worker.WorkerJob);
		Assert.False(field.HasIrrigation());
	}

	private CityResident PrepareOccupiedTown() {
		player.isHuman = false;
		player.PersonalDifficulty(game).MilitaryLaw = 1;
		city.lastConquestTurn = game.turn;
		foreach (var tile in city.GetWorkableTiles()) SetTerrain(tile, "mountains");
		SetTerrain(field, "plains");
		CreateShortage();
		var returning = city.residents.First();
		Resistance.StartResisting(returning);
		game.SpawnUnit(player, game.unitPrototypes.First(t => t.name == "Warrior"), city.location);
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Equal(0, city.foodStored);
		return returning;
	}

	[Theory]
	[InlineData("no garrison")]
	[InlineData("enough food")]
	[InlineData("reserved")]
	[InlineData("mine")]
	[InlineData("recruit")]
	[InlineData("human")]
	[InlineData("expired")]
	public void ReserveFarmIsLimitedToAnUnmetNeedInANewlyOccupiedAiTown(string reason) {
		PrepareOccupiedTown();
		if (reason == "no garrison") player.PersonalDifficulty(game).MilitaryLaw = 0;
		if (reason == "enough food") SetTerrain(mountain, "grassland");
		if (reason == "reserved") Worker(city.location).currentAI = new WorkerAI(new C7GameData.AIData.WorkerAIData { destination = field });
		if (reason == "mine") field.overlays.Add(mine.Improvement);
		if (reason == "human") player.isHuman = true;
		if (reason == "expired") city.lastConquestTurn = game.turn - 11;
		var plan = WorkerAI.MakeAiData(Worker(field), player, idle: null, recruitment: reason == "recruit");
		Assert.Null(plan?.farmFor);
		Assert.Null(field.personWorkingTile);
	}

	[Fact]
	public async Task GarrisonTriggersIrrigationBeforeResidentsStartEatingAgain() {
		player.isHuman = false;
		player.PersonalDifficulty(game).MilitaryLaw = 1;
		foreach (var tile in city.GetWorkableTiles()) SetTerrain(tile, "mountains");
		SetTerrain(field, "plains");
		CreateShortage();
		var returning = city.residents.Last();
		Resistance.StartResisting(returning);
		Assert.Equal(1, city.FoodGrowthPerTurn());
		var worker = Worker(field);
		Assert.Null(WorkerAI.MakeAiData(worker, player)?.growthFarmFor);
		game.SpawnUnit(player, game.unitPrototypes.First(t => t.name == "Warrior"), city.location);
		Assert.Null(WorkerAI.MakeAiData(worker, player, idle: null, recruitment: true)?.growthFarmFor);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Same(city, plan?.growthFarmFor);
		Assert.True(returning.isResisting);
		Assert.Equal(0, city.foodStored);
		C7GameData.UnitAI ai = new WorkerAI(plan);
		await ai.PlayTurn(player, worker);
		Assert.Same(irrigation, worker.WorkerJob);
		for (int i = 0; i < 20 && worker.WorkerJob != null; ++i)
			await worker.PerformEndOfTurnAction();
		Assert.True(field.HasIrrigation());
		Assert.Equal(2, city.FoodGrowthPerTurn());
		Assert.True(returning.isResisting);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task GrowthFarmRechecksFoodAndExistingImprovements(bool mined) {
		player.isHuman = false;
		foreach (var tile in city.GetWorkableTiles()) SetTerrain(tile, "mountains");
		SetTerrain(field, "plains");
		city.foodStored = city.FoodNeededToGrow() - 2;
		var worker = Worker(field);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Same(city, plan?.growthFarmFor);
		if (mined) field.overlays.Add(mine.Improvement);
		else SetTerrain(mountain, "grassland");
		C7GameData.UnitAI ai = new WorkerAI(plan);
		Assert.Equal(C7GameData.UnitAI.Result.Done, await ai.PlayTurn(player, worker));
		Assert.Null(worker.WorkerJob);
		Assert.False(field.HasIrrigation());
		if (mined) Assert.Same(mine.Improvement, field.overlays.ImprovementAtLayer(mine.Improvement.layer));
	}

	[Fact]
	public async Task MovesToHungryFieldBeforeMiningTheCurrentMountain() {
		CreateShortage();
		var worker = Worker(mountain);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Same(field, plan.destination);
		Assert.Same(irrigation, plan.workerMove);
		C7GameData.UnitAI ai = new WorkerAI(plan);
		await ai.PlayTurn(player, worker);
		Assert.Same(field, worker.location);
		worker.OnBeginTurn();
		await ai.PlayTurn(player, worker);
		Assert.Same(irrigation, worker.WorkerJob);
	}

	[Fact]
	public void RoadsOnWorkedGrasslandPrecedeMinesAndDoNotPreventMiningLater() {
		SetTerrain(field, "grassland");
		var worker = Worker(field);
		var road = WorkerAI.MakeAiData(worker, player);
		Assert.Same(field, road.destination);
		Assert.True(road.workerMove.ProvidesRoad());
		road.workerMove.OnComplete(player, field);
		Assert.Same(mine, WorkerAI.MakeAiData(worker, player).workerMove);
	}

	[Fact]
	public async Task RechecksAnEmergencyReplacementWhenTheCityRecovers() {
		CreateShortage();
		field.overlays.Add(mine.Improvement);
		player.isHuman = false;
		var worker = Worker(field);
		var plan = WorkerAI.MakeAiData(worker, player);
		Assert.Same(irrigation, plan.workerMove);
		SetTerrain(mountain, "grassland");
		Assert.True(city.FoodGrowthPerTurn() > 0);
		C7GameData.UnitAI ai = new WorkerAI(plan);
		Assert.Equal(C7GameData.UnitAI.Result.Done, await ai.PlayTurn(player, worker));
		Assert.Null(worker.WorkerJob);
		Assert.Same(mine.Improvement, field.overlays.ImprovementAtLayer(mine.Improvement.layer));
	}

	[Fact]
	public void SkipsUnreachablePollutionOnAnotherIsland() {
		var worker = Worker(city.location);
		field.Pollute();
		field.continent = city.location.continent + 1;
		Assert.Null(WorkerAI.MakeAiData(worker, player, pollutionOnly: true));
	}
}
