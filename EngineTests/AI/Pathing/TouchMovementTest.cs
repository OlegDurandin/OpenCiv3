using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.Pathing;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI.Pathing;

public class TouchMovementTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player player;
	private readonly Tile start, middle, goal;
	private readonly SaveGameFixture fixture;

	public TouchMovementTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.animationsEnabled = false;
		player = game.players.First(p => p.isHuman);
		middle = game.map.tiles.First(t => t.IsLand() && t.OwningPlayer() == null && !t.unitsOnTile.Any()
			&& t.neighbors.Values.All(n => Tile.IsTileValid(n) && n.IsLand() && n.OwningPlayer() == null
				&& !n.unitsOnTile.Any() && !t.HasRiverCrossing(t.DirectionTo(n))));
		start = middle.neighbors[TileDirection.WEST];
		goal = middle.neighbors[TileDirection.EAST];
		player.tileKnowledge.AddTilesToKnown([start, middle, goal], false);
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private MapUnit Spawn(string name = "Warrior") {
		game.SpawnUnit(player, game.unitPrototypes.First(p => p.name == name), start);
		var unit = player.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	[Fact]
	public async Task MovingAGroupKeepsIndividualOrdersAcrossReload() {
		var warrior = Spawn();
		var worker = Spawn("Worker");
		var idle = Spawn();
		var group = new GroupMove([warrior, worker]);
		var range = new MovementRange(group.Leader, group);
		Assert.True(range.Contains(middle));
		Assert.False(range.Contains(goal));
		var route = group.Plan(goal);
		Assert.Equal(2, group.Turns(route));
		Assert.True(await group.Execute(player, route));
		Assert.Equal(middle, warrior.location);
		Assert.Equal(middle, worker.location);
		Assert.Equal(start, idle.location);
		Assert.NotSame(warrior.path, worker.path);
		worker.CancelStandingOrders();
		Assert.Equal(goal, warrior.path.PeekNext());
		idle.path = new TilePath(middle, new([middle]));
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		var restored = loaded.GetUnit(warrior.id);
		var pending = restored.path;
		Assert.True(pending.PeacefulOnly);
		Assert.Same(loaded.map.tileAt(goal.XCoordinate, goal.YCoordinate), pending.PeekNext());
		Assert.False(loaded.GetUnit(worker.id).IsBusy());
		Assert.False(loaded.GetUnit(idle.id).path.PeacefulOnly);
		restored.OnBeginTurn();
		await restored.PerformBusyAction();
		Assert.Same(pending.destination, restored.location);
		Assert.False(restored.IsBusy());
	}

	[Fact]
	public void LoadingRejectsDiscontinuousRoutesInsteadOfSkippingTiles() {
		var unit = Spawn();
		unit.path = new TilePath(goal, new([goal]));
		var loaded = SaveGame.FromGameData(game).ToGameData(fixture.behaviors);
		Assert.False(loaded.GetUnit(unit.id).IsBusy());
	}

	[Fact]
	public async Task GroupUsesSlowestTravelTimeAndCanCancelAfterPreview() {
		var fast = Spawn("Horseman");
		var slow = Spawn();
		var group = new GroupMove([fast, slow]);
		Assert.Same(slow, group.Leader);
		var route = group.Plan(goal);
		Assert.Equal(2, group.Turns(route));
		Assert.False(fast.IsBusy());
		Assert.False(slow.IsBusy());
		Assert.Equal(start, slow.location);
		game.turn++;
		Assert.False(await group.Execute(player, route));
		Assert.Equal(start, fast.location);
	}

	[Fact]
	public async Task StaleSelectionAndDuplicateOrdersDoNotMoveAnyone() {
		var first = Spawn();
		var second = Spawn();
		Assert.False(new GroupMove([first, first]).Ready(player));
		var group = new GroupMove([first, second]);
		var route = group.Plan(middle);
		Assert.Equal(1, group.Turns(route));
		second.Sentry();
		Assert.False(await group.Execute(player, route));
		Assert.True(second.IsOnSentry);
		Assert.Equal(start, first.location);
		Assert.False(first.IsBusy());
	}

	[Fact]
	public async Task OccupiedDestinationBlocksGroupBeforeAndAfterConfirmation() {
		var first = Spawn();
		var second = Spawn();
		var group = new GroupMove([first, second]);
		var route = group.Plan(middle);
		var other = game.players.First(p => !p.isHuman && !p.isBarbarians);
		player.EnsureRelationshipExists(other);
		other.EnsureRelationshipExists(player);
		game.SpawnUnit(other, first.unitType, middle);
		player.tileKnowledge.RecomputeActiveTiles();
		Assert.Equal(0, group.Plan(middle).PathLength());
		Assert.False(await group.Execute(player, route));
		first.path = new TilePath(middle, new([middle])) { PeacefulOnly = true };
		await first.MoveAlongPath();
		Assert.Equal(start, first.location);
		Assert.False(first.IsBusy());
		Assert.Equal(1, first.movementPoints.remaining);
	}

	[Fact]
	public void LastFractionAllowsOneStepButNeitherFogNorAnotherStep() {
		var unit = Spawn();
		unit.movementPoints.reset(1f / 3);
		var range = new MovementRange(unit);
		Assert.True(range.Contains(middle));
		Assert.False(range.Contains(start));
		Assert.False(range.Contains(goal));
		player.tileKnowledge.knownTiles.Remove(middle);
		Assert.False(new MovementRange(unit).Contains(middle));
		unit.movementPoints.onConsumeAll();
		Assert.False(range.Matches(unit));
	}

	[Theory]
	[InlineData(Tile.TileOverlays.ROAD)]
	[InlineData(Tile.TileOverlays.RAILROAD)]
	public void FasterTerrainAllowsDetoursWithoutLoopsOrSpendingMoves(string key) {
		var unit = Spawn();
		var improvement = game.terrainImprovements.First(i => i.key == key);
		start.overlays.Add(improvement);
		middle.overlays.Add(improvement);
		var range = new MovementRange(unit);
		Assert.Equal(new[] { middle, goal }, range.PathTo(goal).path.ToArray());
		Assert.False(range.Contains(start));
		Assert.Equal(1, unit.movementPoints.remaining);
		Assert.False(unit.IsBusy());
	}
}
