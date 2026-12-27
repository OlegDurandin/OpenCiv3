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

	// Two coastal capitals at least eight squares apart, one a coastal
	// voyage from the other, with no road between them.
	private (City, City) TwoCoastalCapitals(bool charted = true) {
		foreach (Tile a in gameData.map.tiles.Where(t => IsFreeLand(t) && CoastAround(t).Count > 0)) {
			HashSet<Tile> reachable = CoastReachableFrom(CoastAround(a));
			Tile b = gameData.map.tiles.FirstOrDefault(t => IsFreeLand(t) && t.DistanceTo(a) >= 8
				&& CoastAround(t).Any(reachable.Contains));
			if (b == null) {
				continue;
			}
			City ours = CityInteractions.BuildCity(a, us, "Our Port");
			City theirs = CityInteractions.BuildCity(b, them, "Their Port");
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
		var (ours, theirs) = TwoCoastalCapitals(charted: false);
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
		(City ours, City theirs) = TwoCoastalCapitals();
		Assert.False(Connected());

		ours.AddBuilding(Harbor);
		Assert.False(Connected());

		theirs.AddBuilding(Harbor);
		Assert.True(Connected());
	}

	[Fact]
	public void TheSeaNeedsTheTechThatAllowsIt() {
		(City ours, City theirs) = TwoCoastalCapitals();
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
		(City ours, City theirs) = TwoCoastalCapitals();
		ours.AddBuilding(Harbor);
		theirs.AddBuilding(Harbor);
		PlayerRelationship.DeclareWar(enemy, us, false, gameData.turn, 0);
		UnitPrototype galley = gameData.unitPrototypes.Find(p => p.name == "Galley");
		foreach (Tile water in ours.location.neighbors.Values.Where(n => n != Tile.NONE && n.IsWater())) {
			gameData.SpawnUnit(enemy, galley, water);
		}

		Assert.False(Connected());
	}

	[Fact]
	public void AirportsInBothCitiesJoinThem() {
		(City ours, City theirs) = TwoCoastalCapitals();
		ours.AddBuilding(Airport);
		theirs.AddBuilding(Airport);

		Assert.True(Connected());
	}

	[Fact]
	public void NoTradeRouteLeadsToAnEnemy() {
		(City ours, City theirs) = TwoCoastalCapitals();
		ours.AddBuilding(Airport);
		theirs.AddBuilding(Airport);
		Assert.True(Connected());

		PlayerRelationship.DeclareWar(us, them, false, gameData.turn, 0);
		Assert.False(Connected());
	}
}
