using System.Linq;
using C7Engine;
using C7Engine.Pathing;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI.Pathing;

public class TouchMovementTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player player;
	private readonly Tile start, middle, goal;

	public TouchMovementTest(SaveGameFixture fixture) {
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
