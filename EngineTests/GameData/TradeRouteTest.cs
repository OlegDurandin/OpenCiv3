using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Trade routes by harbor and airport, and what cuts them, in a real generated
// game.
public class TradeRouteTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player us;
	private readonly Player them;
	private readonly Player enemy;

	public TradeRouteTest(SaveGameFixture fixture) {
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();

		List<Player> ais = gameData.players.Where(p => !p.isHuman && !p.isBarbarians).ToList();
		us = ais[0];
		them = ais[1];
		enemy = ais[2];
		us.EnsureRelationshipExists(them);
		us.EnsureRelationshipExists(enemy);
		foreach (Player p in new[] { us, them }) {
			p.knownTechs.RemoveWhere(id => gameData.techs.Any(t => t.id == id && (t.EnablesTradeOverSea || t.EnablesTradeOverOcean)));
		}
	}

	private Building Harbor => gameData.Buildings.First(b => b.allowsWaterTrade);
	private Building Airport => gameData.Buildings.First(b => b.allowsAirTrade);

	private bool IsFreeLand(Tile t) => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0
		&& !t.IsRoaded() && t.neighbors.Values.All(n => n == Tile.NONE || !n.IsRoaded());

	private static List<Tile> CoastAround(Tile t) => t.neighbors.Values.Where(n => n != Tile.NONE && n.IsCoast()).ToList();

	// The coast squares reachable from the start along the coast.
	private static HashSet<Tile> CoastReachableFrom(IEnumerable<Tile> start) {
		HashSet<Tile> seen = new(start);
		Queue<Tile> queue = new(seen);
		while (queue.Count > 0) {
			Tile here = queue.Dequeue();
			foreach (Tile n in here.neighbors.Values) {
				if (n != Tile.NONE && n.IsCoast() && !GameMap.IsLandStrip(here, n) && seen.Add(n)) {
					queue.Enqueue(n);
				}
			}
		}
		return seen;
	}

	// The domestic test needs a single approach a galley can enter from sea.
	private static bool CanStageShip(Tile approach, Tile t) =>
		Tile.IsTileValid(t) && t.IsSea() && !t.unitsOnTile.Any() && !GameMap.IsLandStrip(approach, t);

	// Two ports at least eight squares apart with a coastal route and no road.
	private (City, City) TwoPorts(bool charted = true, bool domestic = false) {
		foreach (Tile a in gameData.map.tiles.Where(IsFreeLand)) {
			var coast = CoastAround(a);
			if (coast.Count == 0) continue;
			if (domestic && (coast.Count != 1 || !coast[0].neighbors.Values.Any(t => CanStageShip(coast[0], t)))) continue;
			HashSet<Tile> reachable = CoastReachableFrom(coast);
			Tile b = gameData.map.tiles.FirstOrDefault(t => IsFreeLand(t) && t.DistanceTo(a) >= 8
				&& CoastAround(t).Any(reachable.Contains));
			if (b == null) {
				continue;
			}
			City ours = CityInteractions.BuildCity(a, us, "Our Port");
			City theirs = CityInteractions.BuildCity(b, domestic ? us : them, "Their Port");
			if (charted) us.tileKnowledge.knownTiles.UnionWith(reachable);
			gameData.InvalidateCachedTradeNetwork();
			return (ours, theirs);
		}
		throw new System.Exception("No room for two coastal cities");
	}

	private bool Connected() {
		gameData.InvalidateCachedTradeNetwork();
		return gameData.GetTradeNetwork().CapitalsConnected(us, them);
	}

	[Fact]
	public void TradingShipsCannotCrossAClosedLandBridge() {
		var left = gameData.map.tiles.First(t => t.GetTilesWithinTileSquare(4).All(n =>
			Tile.IsTileValid(n) && !n.HasCity() && !n.unitsOnTile.Any() && !n.IsRoaded()));
		var land = gameData.map.tiles.First(IsFreeLand).baseTerrainType;
		var coast = gameData.map.tiles.First(t => t.IsCoast()).baseTerrainType;
		foreach (var tile in left.GetTilesWithinTileSquare(4))
			tile.baseTerrainType = tile.overlayTerrainType = land;
		var right = left.neighbors[TileDirection.EAST];
		foreach (var tile in new[] { left, right })
			tile.baseTerrainType = tile.overlayTerrainType = coast;
		CityInteractions.BuildCity(left.neighbors[TileDirection.WEST], us, "West").AddBuilding(Harbor);
		CityInteractions.BuildCity(right.neighbors[TileDirection.EAST], them, "East").AddBuilding(Harbor);
		Assert.True(GameMap.IsLandStrip(left, right));
		Assert.False(Connected());
		var passage = left.neighbors[TileDirection.NORTHEAST];
		passage.baseTerrainType = passage.overlayTerrainType = coast;
		Assert.True(Connected());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ChartingTheLastSeaLaneConnectsHarborsEvenUnderFog(bool mapTrade) {
		var (ours, theirs) = TwoPorts(charted: false);
		ours.AddBuilding(Harbor);
		theirs.AddBuilding(Harbor);
		var route = CoastReachableFrom(CoastAround(ours.location));
		us.tileKnowledge.knownTiles.ExceptWith(route);
		Assert.False(Connected());
		if (mapTrade) {
			them.tileKnowledge.knownTiles.UnionWith(route);
			us.tileKnowledge.LearnTilesFrom(them.tileKnowledge, route);
		} else {
			us.tileKnowledge.AddTilesToKnown(route, false);
		}
		Assert.True(gameData.GetTradeNetwork().CapitalsConnected(us, them));
	}

	[Fact]
	public void HarborsInBothCitiesJoinThemAlongTheCoast() {
		(City ours, City theirs) = TwoPorts();
		Assert.False(Connected());

		ours.AddBuilding(Harbor);
		Assert.False(Connected());

		theirs.AddBuilding(Harbor);
		Assert.True(Connected());
	}

	[Fact]
	public void OpeningSailingRangeOnlyAffectsLossesUntilTheNetworkChanges() {
		var (capital, port) = TwoPorts(domestic: true);
		capital.AddBuilding(Harbor);
		port.AddBuilding(Harbor);
		gameData.turn = 0;
		gameData.InvalidateCachedTradeNetwork();
		us.openingTradeWaters = [];
		var opening = gameData.GetTradeNetwork();
		Assert.True(opening.ConnectedToCapital(us, port));
		Assert.False(opening.ConnectedForCorruption(us, port));
		Assert.True(opening.ConnectedForCorruption(us, capital));
		gameData.InvalidateCachedTradeNetwork();
		Assert.True(gameData.GetTradeNetwork().ConnectedForCorruption(us, port));
		Assert.Null(us.openingTradeWaters);
	}

	[Fact]
	public void TheSeaNeedsTheTechThatAllowsIt() {
		(City ours, City theirs) = TwoPorts();
		ours.AddBuilding(Harbor);
		theirs.AddBuilding(Harbor);
		// Turn the coast into sea, but for the squares next to the two ports.
		TerrainType sea = gameData.terrainTypes.First(t => t.isSea());
		HashSet<Tile> keep = new(CoastAround(ours.location).Concat(CoastAround(theirs.location)));
		foreach (Tile t in gameData.map.tiles.Where(t => t.IsCoast() && !keep.Contains(t))) {
			t.baseTerrainType = sea;
		}
		Assert.False(Connected());

		us.AcquireTechs(gameData, [gameData.techs.First(t => t.EnablesTradeOverSea)]);
		Assert.True(gameData.GetTradeNetwork().CapitalsConnected(us, them));
	}

	[Fact]
	public void EnemyShipsBlockadeAHarbor() {
		(City ours, City theirs) = TwoPorts();
		ours.AddBuilding(Harbor);
		theirs.AddBuilding(Harbor);
		PlayerRelationship.DeclareWar(enemy, us, false, gameData.turn, 0);
		Assert.True(Connected());
		var galley = gameData.unitPrototypes.First(p => p.name == "Galley");
		var ships = CoastAround(ours.location).Select(t => gameData.SpawnUnit(enemy, galley, t)).ToList();
		var blocked = gameData.GetTradeNetwork();
		Assert.False(blocked.CapitalsConnected(us, them));
		var reinforcement = gameData.SpawnUnit(enemy, galley, ships[0].location);
		Assert.Same(blocked, gameData.GetTradeNetwork());
		gameData.RemoveUnit(reinforcement);
		Assert.Same(blocked, gameData.GetTradeNetwork());
		foreach (var ship in ships) gameData.RemoveUnit(ship);
		Assert.True(gameData.GetTradeNetwork().CapitalsConnected(us, them));
	}

	[Fact]
	public async System.Threading.Tasks.Task BlockadeChangesDomesticCorruptionAndWasteWithinTheTurn() {
		var (capital, port) = TwoPorts(domestic: true);
		us.government = gameData.governments.First(g => g.corruptionType == Government.CorruptionType.Nuisance);
		capital.AddBuilding(Harbor);
		port.AddBuilding(Harbor);
		PlayerRelationship.DeclareWar(enemy, us, false, gameData.turn, 0);
		us.DoCorruptionCalculations(gameData);
		var open = (port.corruption, port.waste);
		Assert.True(gameData.GetTradeNetwork().ConnectedToCapital(us, port));

		var galley = gameData.unitPrototypes.First(p => p.name == "Galley");
		// The deep water is outside our trade network. The galley sails
		// into the only coastal approach and back without exploring new tiles.
		var approach = Assert.Single(CoastAround(capital.location));
		var (outward, offshore) = approach.neighbors.First(pair => CanStageShip(approach, pair.Value));
		enemy.tileKnowledge.knownTiles.UnionWith(gameData.map.tiles);
		var ship = gameData.SpawnUnit(enemy, galley, offshore);
		Assert.True(gameData.GetTradeNetwork().ConnectedToCapital(us, port));
		Assert.True(await ship.Move(outward.Reversed()));
		Assert.True(port.corruption > open.corruption);
		Assert.True(port.waste > open.waste);
		Assert.False(gameData.GetTradeNetwork().ConnectedToCapital(us, port));
		Assert.True(await ship.Move(outward));
		Assert.Equal(open, (port.corruption, port.waste));
		Assert.True(gameData.GetTradeNetwork().ConnectedToCapital(us, port));
	}

	[Fact]
	public void AirportsInBothCitiesJoinThem() {
		(City ours, City theirs) = TwoPorts();
		ours.AddBuilding(Airport);
		theirs.AddBuilding(Airport);

		Assert.True(Connected());
	}

	[Fact]
	public void NoTradeRouteLeadsToAnEnemy() {
		(City ours, City theirs) = TwoPorts();
		ours.AddBuilding(Airport);
		theirs.AddBuilding(Airport);
		Assert.True(Connected());

		PlayerRelationship.DeclareWar(us, them, false, gameData.turn, 0);
		Assert.False(Connected());
	}
}
