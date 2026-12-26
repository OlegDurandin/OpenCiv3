using System;
using System.Collections.Generic;
using System.Numerics;
using C7Engine;

namespace C7GameData {
	public class TilePath {
		public Tile destination { get; private set; } //stored in case we need to re-calculate
		public Queue<Tile> path { get; private set; }
		public bool PeacefulOnly { get; init; }
		public Guid? GroupId { get; init; }
		internal bool GroupMoving { get; set; }

		private TilePath() {
			destination = Tile.NONE;
			path = new Queue<Tile>();
		}

		public TilePath(Tile destination, Queue<Tile> path) {
			this.destination = destination;
			this.path = path;
		}

		// The next tile in the path, or Tile.NONE if there
		// are no remaining tiles, or the path is invalid
		public Tile Next() {
			return PathLength() > 0 ? path.Dequeue() : Tile.NONE;
		}

		public Tile PeekNext() {
			return PathLength() > 0 ? path.Peek() : Tile.NONE;
		}

		//TODO: Once we have roads, we should return the calculated cost, not just the length.
		//This will require Dijkstra or another fancier pathing algorithm
		public int PathLength() {
			return path != null ? path.Count : -1;
		}

		public int PathCost(Player player, Tile from, float perTurnMovePoints, float remainingMovementPoints, MapUnit unit = null) {
			// If we have no path (such as if we are a land unit trying to move to the water)
			// return -1 so we don't display a goto cursor.
			if (path == null || path.Count == 0) { return -1; }

			int turns = 0;

			// Start out with however many movement points the unit has left.
			MovementPoints movementPoints = new();
			movementPoints.reset(remainingMovementPoints);

			foreach (Tile tile in path) {
				// Subtract the cost of the next move.
				float cost = unit != null
					? GetMovementCost(unit, from, from.DirectionTo(tile), tile)
					: GetMovementCost(player, from, from.DirectionTo(tile), tile);
				movementPoints.onUnitMove(cost);

				// If we can't do any more moves, bump up the turn cost and reset
				// our MP to the base value.
				if (!movementPoints.canMove) {
					++turns;
					movementPoints.reset(perTurnMovePoints);
				}

				from = tile;
			}

			// Special case: if we consumed part of our movement points (such as by
			// walking along a road, consuming 1/3 of a point), round up the cost.
			// This prevents showing 0 turns when moving one tile along a road, or
			// 1 turn when moving 4 tiles along a road.
			if (movementPoints.remaining < (turns == 0 ? remainingMovementPoints : perTurnMovePoints)) {
				++turns;
			}

			return turns;
		}

		public HashSet<Vector2> GetPathCoords() {
			HashSet<Vector2> result = new();

			foreach (Tile tile in path) {
				result.Add(new Vector2(tile.XCoordinate, tile.YCoordinate));
			}

			return result;
		}

		// Indicates no path was found to the requested destination.
		public static TilePath NONE = new TilePath();

		// A valid path of length 0
		public static TilePath EmptyPath(Tile destination) {
			return new TilePath(destination, new Queue<Tile>());
		}

		// The cost for a particular unit, which may have abilities that change
		// it, such as explorers treating all terrain as roads.
		public static float GetMovementCost(MapUnit unit, Tile from, TileDirection dir, Tile newLocation, bool entering = false) {
			// A barricade consumes the remaining turn, even for an explorer.
			// It is still a valid destination, just like expensive terrain.
			if (unit.IsLandUnit() && StopsAtBarricade(unit.owner, newLocation, entering))
				return Math.Max(unit.MaxMovementPoints(), unit.movementPoints.remaining);
			float cost = TerrainCost(unit.owner, from, dir, newLocation);
			if (unit.unitType.allTerrainAsRoads && from.IsLand() && newLocation.IsLand()) {
				cost = Math.Min(cost, RoadMovementCost());
			}
			// The editor's "Ignore Movement Cost". Terrain the player hasn't seen
			// already costs one, so this gives nothing away.
			if (unit.unitType.ignoredTerrain.Contains(newLocation.overlayTerrainType.Key)) {
				cost = Math.Min(cost, 1);
			}
			return cost;
		}

		private static float RoadMovementCost() {
			TerrainImprovement road = EngineStorage.gameData?.terrainImprovements.Find(i => i.key == Tile.TileOverlays.ROAD);
			return road?.movementCost ?? 1f / 3;
		}

		public static float GetMovementCost(Player player, Tile from, TileDirection dir, Tile newLocation) =>
			StopsAtBarricade(player, newLocation, entering: false) ? float.PositiveInfinity : TerrainCost(player, from, dir, newLocation);

		// GCON_Barricades: no garrison required. A plan uses the last
		// observation in the fog, while actual entry checks the current tile.
		private static bool StopsAtBarricade(Player player, Tile tile, bool entering) {
			Player owner = tile.OwningPlayer();
			if (owner == null || owner == player) return false;
			bool barricade = entering || player.tileKnowledge.isActiveTile(tile)
				? tile.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Holdings)?.key == Tile.TileOverlays.BARRICADE
				: player.tileKnowledge.KnowsAboutOverlay(tile, Tile.TileOverlays.BARRICADE);
			return barricade && !PlayerRelationship.HaveActiveRightOfPassage(player, owner);
		}

		private static float TerrainCost(Player player, Tile from, TileDirection dir, Tile newLocation) {
			// If the player hasn't yet explored a tile, assume it's a generic tile
			// and give back a generic cost, since we don't know yet what it is.
			if (player.isHuman && !player.HasExploredTile(newLocation))
				return 1f;

			// River crossings disrupt roads, so check that first.
			if (from.HasRiverCrossing(dir)) {
				if (!player.CanBridgeRoads()) {
					return newLocation.MovementCost();
				}
			}

			if (!Player.CanMoveFreely(player, from, newLocation)) {
				return newLocation.MovementCost();
			}

			// Special case: if we are a water unit, traveling from the water into
			// a city, it doesn't matter if the city is on hills or on grassland,
			// the cost should always be 1.
			if (from.IsWater() && newLocation.HasCity()) return 1;

			// Movement costs of terrain improvements (roads and railroads)
			float fromCost = from.overlays.MovementCost();
			float toCost = newLocation.overlays.MovementCost();

			return (fromCost == -1 || toCost == -1)
				? newLocation.MovementCost() // terrain movement cost
				: Math.Max(fromCost, toCost);
		}
	}
}
