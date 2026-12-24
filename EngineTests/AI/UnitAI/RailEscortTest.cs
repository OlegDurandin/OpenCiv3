using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.AIData;
using EngineTests.Utils;
using Xunit;
using Behavior = C7GameData.UnitAI;

namespace EngineTests.AI.UnitAI;

public class RailEscortTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly Player player;
	private readonly Tile start;
	private readonly Tile junction;
	private readonly Tile end;
	private readonly MapUnit escort;

	public RailEscortTest(SaveGameFixture fixture) {
		var game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.animationsEnabled = false;
		player = game.players.First(p => !p.isHuman && !p.isBarbarians);
		var rail = game.terrainImprovements.First(i => i.key == Tile.TileOverlays.RAILROAD);
		junction = game.map.tiles.First(t => t.IsLand() && t.OwningPlayer() == null && !t.unitsOnTile.Any()
			&& t.neighbors.Values.All(n => Tile.IsTileValid(n) && n.IsLand() && n.OwningPlayer() == null
				&& !n.unitsOnTile.Any() && !t.HasRiverCrossing(t.DirectionTo(n))));
		start = junction.neighbors.Values.First();
		end = junction.neighbors.Values.First(t => t.DistanceTo(start) == 2);
		foreach (var tile in new[] { start, junction, end }) {
			tile.overlays.Add(rail);
			player.tileKnowledge.AddTileToKnown(tile, false);
		}
		game.SpawnUnit(player, game.unitPrototypes.First(p => p.name == "Spearman"), start);
		escort = player.units.Last();
		escort.OnBeginTurn();
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	// A bounded sequence makes a missing cycle check fail instead of hanging the test.
	private sealed class FollowSteps(Tile[] steps) : Behavior {
		public int taken;
		public Behavior.MoveResult PlayTurnImpl(Player player, MapUnit unit) {
			if (taken == steps.Length) {
				return Behavior.Result.Done;
			}
			return Behavior.MoveResult.MoveRequested(unit.Move(unit.location.DirectionTo(steps[taken++])));
		}
		public string SummarizePlan() => "Follow rails";
		public void UpdateOnDeath() { }
	}

	[Fact]
	public async Task RepeatedFreePositionStopsTheLoopButAllowsANewTurn() {
		var steps = new FollowSteps([junction, start, junction, end]);
		Behavior plan = steps;
		Assert.Equal(Behavior.Result.InProgress, await plan.PlayTurn(player, escort));
		Assert.Equal(2, steps.taken);
		Assert.Same(start, escort.location);
		Assert.Equal(escort.MaxMovementPoints(), escort.movementPoints.remaining);

		escort.OnBeginTurn();
		Assert.Equal(Behavior.Result.Done, await plan.PlayTurn(player, escort));
		Assert.Same(end, escort.location);
	}

	[Fact]
	public async Task EscortReachesSettlerAcrossMultipleFreeSteps() {
		var game = EngineStorage.gameData;
		game.SpawnUnit(player, game.unitPrototypes.First(p => p.name == "Settler"), end);
		var settler = player.units.Last();
		settler.currentAI = new SettlerAI(new SettlerAIData());
		settler.movementPoints.onConsumeAll();
		Behavior plan = new EscortAI(new EscortAIData { unitToEscort = settler });
		Assert.Equal(Behavior.Result.InProgress, await plan.PlayTurn(player, escort));
		Assert.Same(settler.location, escort.location);
		Assert.False(escort.movementPoints.canMove);
	}
}
