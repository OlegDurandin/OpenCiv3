using System;
using System.Buffers;
using System.Collections.Generic;
using C7GameData;

namespace C7Engine.Pathing;

// AI land searches can visit most of the continent. Store the search in
// map order, with no per-edge objects or references retained in the pool.
internal sealed class LandPathSearch(Func<Tile, Tile, bool> passable) : PathingAlgorithm {
	private enum State : byte { Unknown, Blocked, Reached }
	private struct Visit {
		internal double Cost;
		internal int Previous;
		internal State State;
	}

	// Match BinaryMinHeap's handling of ties in AStarAlgorithm. A different
	// order here can change a unit's next step even when total costs agree.
	private readonly record struct Entry(int Index, double Estimate) : IComparable<Entry> {
		public int CompareTo(Entry other) => Estimate.CompareTo(other.Estimate);
	}

	public override TilePath PathFrom(Tile start, Tile destination, MapUnit unit) {
		if (start == destination || !Tile.IsTileValid(start) || !Tile.IsTileValid(destination)
				|| !destination.IsLand() || (start.IsLand() && start.continent != destination.continent))
			return TilePath.EmptyPath(destination);

		// Workers can try many sites occupied by foreign units. Entry depends
		// on the unit and target, not on the direction of approach. Test the
		// final step first instead of exhausting the entire connected region.
		if (!passable(destination, destination)) return TilePath.EmptyPath(destination);

		GameMap map = start.map;
		var visits = ArrayPool<Visit>.Shared.Rent(map.tiles.Count);
		try {
			// A worker can try multiple destinations, each with different entry
			// rules. Never share passability or predecessors between searches.
			Array.Clear(visits, 0, map.tiles.Count);
			int origin = map.tileCoordsToIndex(start.XCoordinate, start.YCoordinate);
			visits[origin].State = State.Reached;
			BinaryMinHeap<Entry> open = new();
			open.insert(new Entry(origin, 0));
			float movement = unit.MaxMovementPoints();
			while (open.count > 0) {
				int index = open.extract().Index;
				Tile current = map.tiles[index];
				if (current == destination) {
					Stack<Tile> path = new();
					for (int i = index; i != origin; i = visits[i].Previous)
						path.Push(map.tiles[i]);
					return new TilePath(destination, new Queue<Tile>(path));
				}

				double cost = visits[index].Cost;
				foreach (var (direction, neighbor) in current.neighbors) {
					if (!Tile.IsTileValid(neighbor) || !neighbor.IsLand()) continue;
					int next = map.tileCoordsToIndex(neighbor.XCoordinate, neighbor.YCoordinate);
					ref Visit visit = ref visits[next];
					if (visit.State == State.Blocked || (visit.State == State.Reached && visit.Cost <= cost))
						continue;
					if (visit.State == State.Unknown && neighbor != destination && !passable(neighbor, destination)) {
						visit.State = State.Blocked;
						continue;
					}

					// Keep the same float rounding and zero-cost rails as UnitWalker.
					float step = TilePath.GetMovementCost(unit, current, direction, neighbor);
					double candidate = cost + (step >= movement ? 1f : step / movement);
					if (visit.State == State.Reached && visit.Cost <= candidate) continue;
					visit = new Visit { State = State.Reached, Cost = candidate, Previous = index };
					open.insert(new Entry(next, candidate + neighbor.DistanceTo(destination) / 100.0));
				}
			}
			return TilePath.EmptyPath(destination);
		} finally {
			ArrayPool<Visit>.Shared.Return(visits);
		}
	}
}
