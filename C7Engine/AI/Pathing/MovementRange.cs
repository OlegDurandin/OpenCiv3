using System.Collections.Generic;
using C7GameData;

namespace C7Engine.Pathing;

// Peaceful destinations on explored terrain. Keep the route as well as the
// range: a longer road detour can reach a tile in fewer turns than A* predicts.
public sealed class MovementRange {
	private readonly Dictionary<Tile, Tile> previous = new();
	private readonly MapUnit unit;
	private readonly Tile origin;
	private readonly float points;

	public bool Matches(MapUnit current) =>
		unit == current && origin == current.location && points == current.movementPoints.remaining;

	public bool Contains(Tile tile) => previous.ContainsKey(tile);

	public MovementRange(MapUnit unit) {
		this.unit = unit;
		origin = unit.location;
		points = unit.movementPoints.remaining;
		if (!unit.CanBeActive() || unit.IsOnSentry || unit.IsLoaded()) return;

		var best = new Dictionary<Tile, float> { [origin] = points };
		var queue = new PriorityQueue<Tile, float>();
		queue.Enqueue(origin, -points);
		while (queue.TryDequeue(out var from, out var priority)) {
			if (-priority < best[from]) continue;
			foreach (var (direction, to) in from.neighbors) {
				if (!Tile.IsTileValid(to) || !unit.owner.HasExploredTile(to)) continue;
				var remaining = new MovementPoints();
				remaining.reset(-priority);
				remaining.onUnitMove(TilePath.GetMovementCost(unit, from, direction, to));
				if (best.TryGetValue(to, out float known) && known >= remaining.remaining) continue;
				if (!unit.CanEnterPeacefully(to, out var intent) || intent != MapUnit.Intent.MoveFreely) continue;
				best[to] = remaining.remaining;
				previous[to] = from;
				// Even a fraction of a move pays for entering expensive terrain.
				// Unsafe water can be a destination but never a through route.
				if (remaining.canMove && !unit.RisksSinkingAt(to))
					queue.Enqueue(to, -remaining.remaining);
			}
		}
	}

	public TilePath PathTo(Tile target) {
		if (!Contains(target)) return null;
		var steps = new Stack<Tile>();
		for (Tile t = target; t != origin; t = previous[t])
			steps.Push(t);
		return new TilePath(target, new Queue<Tile>(steps));
	}
}
