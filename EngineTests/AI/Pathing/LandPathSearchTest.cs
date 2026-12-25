using System.Linq;
using C7Engine;
using C7Engine.Pathing;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI.Pathing;

public class LandPathSearchTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player player;
	private readonly Tile start, middle, goal;

	public LandPathSearchTest(SaveGameFixture fixture) {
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
	public void BlockedDestinationDoesNotExploreTheContinent() {
		var worker = Spawn("Worker");
		player.isHuman = false;
		int checks = 0;
		var search = new LandPathSearch((tile, destination) => {
			++checks;
			return tile != destination;
		});
		Assert.Empty(search.PathFrom(start, goal, worker).path);
		Assert.Equal(1, checks);
	}

	[Theory]
	[InlineData("Worker", true)]
	[InlineData("Settler", false)]
	[InlineData("Warrior", false)]
	public void LandSearchMatchesEveryStepOfAiRoutes(string name, bool rally) {
		var unit = Spawn(name);
		Assert.IsType<AStarAlgorithm>(PathingAlgorithmChooser.GetAlgorithm(unit, rally));
		player.isHuman = false;
		player.tileKnowledge.knownTiles.UnionWith(game.map.tiles);
		var reference = PathingAlgorithmChooser.Choose(unit, rally, useLandSearch: false);
		var landSearch = PathingAlgorithmChooser.GetAlgorithm(unit, rally);
		Assert.IsType<LandPathSearch>(landSearch);
		Assert.IsType<AStarAlgorithm>(PathingAlgorithmChooser.GetAlgorithm(Spawn("Galley")));

		void Compare(Tile target) {
			var expected = reference.PathFrom(start, target, unit);
			var actual = landSearch.PathFrom(start, target, unit);
			Assert.Same(target, actual.destination);
			Assert.Equal(expected.path.ToArray(), actual.path.ToArray());
		}

		Compare(start);
		Compare(game.map.tiles.First(t => t.IsWater()));
		Compare(goal);
		var rail = game.terrainImprovements.First(i => i.key == Tile.TileOverlays.RAILROAD);
		foreach (var tile in new[] { start, middle, goal }) tile.overlays.Add(rail);
		Assert.Equal(new[] { middle, goal }, landSearch.PathFrom(start, goal, unit).path.ToArray());
		Compare(goal);
		if (rally) {
			player.tileKnowledge.knownTiles.Remove(goal);
			Assert.Empty(landSearch.PathFrom(start, goal, unit).path);
			player.tileKnowledge.knownTiles.Add(goal);
			Compare(goal);
		}
		var continent = game.map.tiles.Where(t => t.IsLand() && t.continent == start.continent);
		foreach (var tile in continent.Where((_, i) => i % 150 == 0))
			Compare(tile);
	}
}
