using C7GameData;

namespace C7Engine.Pathing {
	/**
	 * Returns a pathing algorithm to use.
	 */
	public class PathingAlgorithmChooser {
		public static PathingAlgorithm GetAlgorithm(MapUnit unit, bool rally = false) =>
			Choose(unit, rally, useLandSearch: true);

		internal static PathingAlgorithm Choose(MapUnit unit, bool rally, bool useLandSearch, bool knownOnly = false,
				bool scoutAssault = false) {
			// The AI keeps its troops out of the land of those it is at peace
			// with, unless they have a right of passage (see Trespass); troops
			// already in such land may still walk out of it.
			bool respectsBorders = unit.owner is { isHuman: false } && unit.IsCombatUnit();
			Player startOwner = respectsBorders && Tile.IsTileValid(unit.location) ? unit.location.OwningPlayer() : null;
			bool KeepsOut(Tile tile) {
				if (!respectsBorders) {
					return false;
				}
				Player owner = tile.OwningPlayer();
				return owner != null && owner != startOwner && Trespass.WouldTrespass(unit.owner, owner);
			}

			bool Passable(Tile neighbor, Tile destination) {
				if (knownOnly && !unit.owner.tileKnowledge.isTileKnown(neighbor)) return false;
				if (rally) {
					return unit.owner.tileKnowledge.isTileKnown(neighbor)
						&& (neighbor.OwningPlayer() is not Player owner || owner == unit.owner)
						&& unit.CanEnterPeacefully(neighbor, out var intent) && intent == MapUnit.Intent.MoveFreely
						&& !unit.RisksSinkingAt(neighbor);
				}
				if (KeepsOut(neighbor)) {
					return false;
				}
				// An offensive forecast may use surveyed ground but cannot
				// query live stacks in the fog. March checks each actual step.
				if (scoutAssault && !unit.owner.tileKnowledge.isActiveTile(neighbor)) {
					return neighbor.IsLand() && !neighbor.IsImpassableTo(unit.unitType)
						&& (neighbor == destination || !neighbor.HasCity() || neighbor.cityAtTile.owner == unit.owner);
				}
				if (neighbor == destination) {
					return unit.CanEnterForcefully(neighbor);
				}
				// Ships may risk sinking at the destination but not along the route.
				return unit.CanEnterPeacefully(neighbor) && !unit.RisksSinkingAt(neighbor);
			}

			// The indexed search requires a complete staggered grid. Detached
			// units and sparse maps can still use the neighbor-based walker.
			if (useLandSearch && unit.owner is { isHuman: false } && unit.IsLandUnit() && !unit.IsWaterUnit()
					&& unit.location?.map is { numTilesWide: > 0, numTilesTall: > 0 } map
					&& map.tiles.Count == map.numTilesWide * map.numTilesTall / 2)
				return new LandPathSearch(Passable);

			return new AStarAlgorithm(
				new UnitWalker(unit),
				(Tile from, Tile to) => {
					// HACK: for land-based movement we have to deal with railroads,
					// which have zero movement cost. If our heuristic is too strong it
					// will result in units taking a direct path between points A and B,
					// even if a more indirect path could be taken entirely by railroad.
					// To avoid this problem we scale our heuristic function down by a
					// constant (arbitraily chosen to work well in practice) so that a 
					// typical tile movement cost (around 1/3 to 3, depending on roads
					// and terrain) dwarfs the heuristic. The heuristic is still enough
					// to point the search in the proper direction, and since it is 
					// still an underestimate in most cases, it works properly.
					if (unit.IsLandUnit()) {
						return from.DistanceTo(to) / 100.0;
					}

					return from.DistanceTo(to);
				},
				Passable);
		}
	}
}
