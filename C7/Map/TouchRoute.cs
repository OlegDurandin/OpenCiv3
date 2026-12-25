using C7GameData;

namespace C7.Map;

// Follow the displayed path, not the set of reachable tiles. A cheaper
// route to the same tile may exist, and a group stops for its slowest unit.
internal static class TouchRoute {
	internal static Tile FirstStop(TilePath path, params MapUnit[] members) {
		if (path == null || path.PathLength() <= 0 || members.Length == 0) return null;
		int shortest = path.PathLength();
		Tile stop = path.destination;
		foreach (var member in members) {
			MovementPoints points = member.movementPoints;
			Tile from = member.location;
			int steps = 0;
			foreach (var tile in path.path) {
				if (steps == shortest || !points.canMove) break;
				points.onUnitMove(TilePath.GetMovementCost(member, from, from.DirectionTo(tile), tile));
				from = tile;
				steps++;
			}
			if (steps < shortest) {
				shortest = steps;
				stop = from;
			}
		}
		return stop;
	}
}
