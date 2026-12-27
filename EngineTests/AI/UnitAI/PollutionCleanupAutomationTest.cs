using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.AIData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI.UnitAI;

// Civ3's "Automate Worker (Pollution Only)", Shift-D ("Устранить все
// загрязнение" in the Civilopedia's hotkeys): the worker goes from one
// polluted square of ours to the next and does nothing else.
public class PollutionCleanupAutomationTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly City city;
	private readonly MapUnit worker;

	public PollutionCleanupAutomationTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);

		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
				&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity() && n.unitsOnTile.Count == 0))
			.First();
		city = CityInteractions.BuildCity(site, human, "Smogville");
		worker = Spawn("Worker", site);
	}

	private MapUnit Spawn(string unitName, Tile tile) {
		gameData.SpawnUnit(human, gameData.unitPrototypes.Find(u => u.name == unitName), tile);
		MapUnit unit = human.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	private Tile OurNeighbor(int skip = 0) {
		return city.location.neighbors.Values.Where(t => t.OwningPlayer() == human).Skip(skip).First();
	}

	[Fact]
	public void WorkersThatClearDamageGetTheOrder() {
		Assert.Contains(UnitAction.AutomatePollution, worker.GetAvailableActions());
		Assert.DoesNotContain(UnitAction.AutomatePollution, Spawn("Warrior", city.location).GetAvailableActions());
		Assert.Equal(C7Action.UnitAutomatePollution, C7Action.ToActionString(UnitAction.AutomatePollution));
	}

	[Fact]
	public void HeadsForTheNearestPollution() {
		Tile near = OurNeighbor();
		near.Pollute();

		WorkerAIData plan = WorkerAI.MakeAiData(worker, human, pollutionOnly: true);

		Assert.NotNull(plan);
		Assert.Equal(near, plan.destination);
		Assert.True(plan.workerMove.CleansPollution());
		Assert.True(plan.pollutionOnly);
	}

	[Fact]
	public async Task CrewsDoNotDuplicateOrPursueALostCleanupTarget() {
		var field = OurNeighbor();
		field.Pollute();
		var plan = WorkerAI.MakeAiData(worker, human, pollutionOnly: true);
		Assert.Same(field, plan.destination);
		worker.currentAI = new WorkerAI(plan);
		var second = Spawn("Worker", city.location);
		Assert.Null(WorkerAI.MakeAiData(second, human, pollutionOnly: true));
		field.owningCity = null;
		Assert.NotSame(human, field.OwningPlayer());
		await worker.currentAI.PlayTurn(human, worker);
		Assert.Same(city.location, worker.location);
		Assert.True(field.HasPollution());
		Assert.Null(worker.WorkerJob);
	}

	[Fact]
	public void IgnoresPollutionOutsideOurBorders() {
		Tile abroad = gameData.map.tiles.First(t => t.IsLand() && t.OwningPlayer() != human && t.DistanceTo(city.location) > 3);
		abroad.Pollute();

		Assert.Null(WorkerAI.MakeAiData(worker, human, pollutionOnly: true));
	}

	[Fact]
	public void WithNothingToCleanTheWorkerStaysUnderOrders() {
		worker.AutomatePollutionCleanup();

		Assert.False(worker.isAutomated);
		Assert.Null(worker.WorkerJob);
	}

	[Fact]
	public void CleansThePollutionItStandsOn() {
		Tile polluted = OurNeighbor();
		polluted.Pollute();
		MapUnit cleaner = Spawn("Worker", polluted);

		cleaner.AutomatePollutionCleanup();

		Assert.True(cleaner.isAutomated);
		Assert.True(cleaner.WorkerJob?.CleansPollution());
		Assert.True(cleaner.currentAI is WorkerAI { PollutionOnly: true });
	}

	// Pollution can fall on the city's own square, where no other work
	// is done.
	[Fact]
	public void CleansACitysOwnSquare() {
		city.location.Pollute();
		Assert.DoesNotContain(worker.GetAvailableTerraforms(), t => !t.CleansPollution());

		worker.AutomatePollutionCleanup();

		Assert.True(worker.WorkerJob?.CleansPollution());
	}

	[Fact]
	public void DoesNothingElseOnTheWay() {
		// The worker stands on an unimproved square of ours on its way to
		// the pollution: plain automation would build a road or a mine there.
		Tile start = OurNeighbor();
		Tile polluted = start.neighbors.Values.First(t => t.OwningPlayer() == human && t != city.location && t != start);
		polluted.Pollute();
		MapUnit walker = Spawn("Worker", start);
		walker.movementPoints.skipTurn();

		walker.AutomatePollutionCleanup();

		Assert.True(walker.isAutomated);
		Assert.Null(walker.WorkerJob);
	}
}
