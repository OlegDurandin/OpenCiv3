using System.Linq;
using System.Threading.Tasks;
using C7Engine;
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
