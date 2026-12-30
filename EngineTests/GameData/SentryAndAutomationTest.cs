using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's Sentry ("remain in place until a barbarian unit or a unit of an
// other nationality moves adjacent to the unit", the manual) and its enemy
// only variant; and automated units keeping their automation across a save.
public class SentryAndAutomationTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player other;
	private readonly Tile post;
	private readonly TileDirection towards;
	private readonly Tile far;

	public SentryAndAutomationTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		other = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		human.EnsureRelationshipExists(other);
		other.EnsureRelationshipExists(human);

		// A sentry post, and a square two steps away from which a unit
		// walks up next to it.
		post = gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0 && t.OwningPlayer() == null
			&& t.GetTilesWithinRankDistance(3).All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity() && n.unitsOnTile.Count == 0));
		towards = TileDirection.EAST;
		far = post.neighbors[towards].neighbors[towards];
	}

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(u => u.name == unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	private async Task WalkUp(MapUnit unit) {
		Assert.True(await unit.Move(towards.Reversed()));
		Assert.Equal(1, unit.location.DistanceTo(post));
	}

	[Fact]
	public void StoppingARoutePreservesSpentMovesAndOtherUnitsOrders() {
		MapUnit unit = Spawn(human, "Warrior", post);
		MapUnit sentry = Spawn(human, "Warrior", post);
		sentry.Sentry();
		unit.path = new TilePath(far, new System.Collections.Generic.Queue<Tile>([post.neighbors[towards], far]));
		unit.movementPoints.reset(0);
		unit.CancelStandingOrders();
		Assert.False(unit.IsBusy());
		Assert.False(unit.movementPoints.canMove);
		Assert.Equal(post, unit.location);
		Assert.True(sentry.IsOnSentry);
	}

	[Fact]
	public void StoppingAutomationDoesNotBypassTheWorkerPrompt() {
		MapUnit unit = Spawn(human, "Worker", post);
		unit.isAutomated = true;
		unit.automation = MapUnit.AutomationMode.Worker;
		unit.WorkerJob = gameData.Terraforms.First();
		unit.CancelStandingOrders();
		Assert.NotNull(unit.WorkerJob);
		Assert.True(unit.isAutomated);
		unit.WorkerJob = null;
		unit.CancelStandingOrders();
		Assert.False(unit.isAutomated);
		Assert.Equal(MapUnit.AutomationMode.None, unit.automation);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public async Task AnApproachingUnitStopsAutomationOnlyIfAskedTo(bool on, bool war) {
		if (war) {
			human.DeclareWarOn(other, gameData.turn);
		}
		string key = PlayerRelationship.AtWar(human, other) ? C7Settings.Orders.StopAutomationForEnemies : C7Settings.Orders.StopAutomationForFriends;
		C7Settings.SetBool(C7Settings.Orders.SectionName, key, on);
		try {
			MapUnit worker = Spawn(human, "Worker", post);
			worker.isAutomated = true;
			worker.automation = MapUnit.AutomationMode.Worker;
			worker.WorkerJob = gameData.Terraforms.First();
			await WalkUp(Spawn(other, "Warrior", far));
			Assert.Equal(!on, worker.isAutomated);
			Assert.Equal(!on, worker.IsBusy());
		} finally {
			C7Settings.SetBool(C7Settings.Orders.SectionName, key, false);
		}
	}

	[Fact]
	public void EveryUnitCanStandSentry() {
		Assert.All(gameData.unitPrototypes, p => Assert.Contains(UnitAction.Sentry, p.actions));
		MapUnit warrior = Spawn(human, "Warrior", post);
		Assert.Contains(UnitAction.Sentry, warrior.GetAvailableActions());
		Assert.Contains(UnitAction.SentryEnemyOnly, warrior.GetAvailableActions());
		Assert.Contains(UnitAction.Sentry, Spawn(human, "Catapult", post).GetAvailableActions());
	}

	[Fact]
	public void UnitsThatCantFightDontStandSentry() {
		foreach (string name in new[] { "Worker", "Settler", "Explorer" }) {
			MapUnit unit = Spawn(human, name, post);
			Assert.False(unit.CanSentry());
			Assert.DoesNotContain(UnitAction.Sentry, unit.GetAvailableActions());
			Assert.DoesNotContain(UnitAction.SentryEnemyOnly, unit.GetAvailableActions());
		}
	}

	[Fact]
	public async Task AForeignUnitComingNearWakesASentry() {
		MapUnit sentry = Spawn(human, "Warrior", post);
		sentry.Sentry();
		Assert.True(sentry.IsOnSentry);

		await WalkUp(Spawn(other, "Warrior", far));

		Assert.False(sentry.IsOnSentry);
	}

	[Fact]
	public async Task OurOwnUnitsLetItSleep() {
		MapUnit sentry = Spawn(human, "Warrior", post);
		sentry.Sentry();

		await WalkUp(Spawn(human, "Warrior", far));

		Assert.True(sentry.IsOnSentry);
	}

	[Fact]
	public async Task EnemyOnlyWaitsForAnEnemy() {
		MapUnit sentry = Spawn(human, "Warrior", post);
		sentry.Sentry(enemyOnly: true);

		await WalkUp(Spawn(other, "Warrior", far));
		Assert.True(sentry.IsOnSentry);

		human.DeclareWarOn(other, gameData.turn);
		await WalkUp(Spawn(other, "Warrior", far));

		Assert.False(sentry.IsOnSentry);
	}

	[Fact]
	public void OrdersEndTheSentry() {
		MapUnit sentry = Spawn(human, "Warrior", post);
		sentry.Sentry();

		sentry.Fortify();

		Assert.False(sentry.IsOnSentry);
		Assert.True(sentry.isFortified);
	}

	[Fact]
	public void SentriesAreNotAskedForOrders() {
		MapUnit sentry = Spawn(human, "Warrior", post);
		sentry.Sentry();
		foreach (MapUnit u in human.units.Where(u => u != sentry)) {
			u.Fortify();
		}

		Assert.NotEqual(sentry, UnitInteractions.getNextSelectedUnit());
	}

	private MapUnit Reloaded(MapUnit unit) {
		C7Engine.EngineStorage.InitializeGameDataForTests(SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors));
		return EngineStorage.gameData.GetUnit(unit.id);
	}

	[Fact]
	public async Task ScoutRetainsWaypointThroughIosSaveAndCanCancelAfterMoving() {
		var scout = Spawn(human, "Scout", post);
		scout.isAutomated = true;
		scout.automationTarget = far;
		scout.movementPoints.reset(1);
		var file = System.IO.Path.GetTempFileName();
		try {
			SaveGame.FromGameData(gameData).Save(file, streamForIos: true);
			var game = IosSaveJson.Read(file).ToGameData(fixture.behaviors);
			EngineStorage.InitializeGameDataForTests(game);
			var loaded = game.GetUnit(scout.id);
			Assert.Same(game.map.tileAt(far.XCoordinate, far.YCoordinate), loaded.automationTarget);
			Assert.Same(game.map.tileAt(post.XCoordinate, post.YCoordinate), loaded.location);
			await loaded.PerformBusyAction();
			Assert.Equal(1, loaded.location.DistanceTo(loaded.automationTarget));
			Assert.False(loaded.movementPoints.canMove);
			loaded.CancelStandingOrders();
			Assert.Null(loaded.automationTarget);
			Assert.False(loaded.isAutomated);
			Assert.Null(new SaveUnit(loaded).automationTarget);
		} finally {
			System.IO.File.Delete(file);
		}
	}

	[Fact]
	public void InvalidAutomationCoordinatesCannotWrapToAnotherSquare() {
		var worker = Spawn(human, "Worker", post);
		worker.isAutomated = true;
		var save = SaveGame.FromGameData(gameData);
		var record = save.Units.Single(u => u.id == worker.id);
		record.automationTarget = new TileLocation(far.XCoordinate + gameData.map.numTilesWide, far.YCoordinate);
		Assert.Null(save.Clone().ToGameData(fixture.behaviors).GetUnit(worker.id).automationTarget);
		record.automationTarget = new TileLocation(far.XCoordinate + 1, far.YCoordinate);
		Assert.Null(save.Clone().ToGameData(fixture.behaviors).GetUnit(worker.id).automationTarget);
	}

	[Fact]
	public void TheSentryIsSaved() {
		MapUnit sentry = Spawn(human, "Warrior", post);
		sentry.Sentry(enemyOnly: true);

		Assert.Equal(MapUnit.SentryMode.EnemyOnly, Reloaded(sentry).sentry);
	}

	[Fact]
	public async Task AWorkerCleaningPollutionGoesOnAfterLoading() {
		CityInteractions.BuildCity(post.neighbors[TileDirection.WEST], human, "Smogville");
		post.Pollute();
		MapUnit worker = Spawn(human, "Worker", post);
		worker.AutomatePollutionCleanup();
		Assert.True(worker.isAutomated);

		MapUnit loaded = Reloaded(worker);
		Assert.True(loaded.isAutomated);
		Assert.Equal(MapUnit.AutomationMode.PollutionCleanup, loaded.automation);
		Assert.Null(loaded.currentAI);

		await loaded.PlayAutomatedTurn();

		Assert.True(loaded.isAutomated);
		Assert.True(loaded.currentAI is WorkerAI { PollutionOnly: true });
	}

	[Fact]
	public async Task AnOlderSaveOnlySaysAutomatedSoAWorkerWorks() {
		CityInteractions.BuildCity(post, human, "Oldtown");
		MapUnit worker = Spawn(human, "Worker", post.neighbors[towards]);
		worker.isAutomated = true;
		Assert.Equal(MapUnit.AutomationMode.None, worker.automation);

		await worker.PlayAutomatedTurn();

		Assert.True(worker.isAutomated);
		Assert.Equal(MapUnit.AutomationMode.Worker, worker.automation);
		Assert.True(worker.currentAI is WorkerAI { PollutionOnly: false });
	}

	[Fact]
	public async Task AnAutomatedUnitWithNothingToDoIsHandedBack() {
		MapUnit warrior = Spawn(human, "Warrior", post);
		warrior.isAutomated = true;
		warrior.unitType = gameData.unitPrototypes.First(p => !p.isWorker && !p.actions.Contains(UnitAction.Explore));

		await warrior.PlayAutomatedTurn();

		Assert.False(warrior.isAutomated);
	}
}
