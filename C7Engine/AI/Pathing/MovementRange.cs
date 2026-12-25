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
	private readonly GroupMove group;
	private readonly Dictionary<Tile, MapUnit.Intent> targets = new();
	private readonly bool attacked;

	public bool Matches(MapUnit current, GroupMove selection = null) =>
		unit == current && group == selection && origin == current.location && points == current.movementPoints.remaining
			&& attacked == current.hasAttackedThisTurn;

	public bool Contains(Tile tile) => previous.ContainsKey(tile);
	public MapUnit.Intent AttackAt(Tile tile) => targets.GetValueOrDefault(tile, MapUnit.Intent.Disabled);

	public MovementRange(MapUnit unit, GroupMove group = null) {
		this.unit = unit;
		this.group = group;
		origin = unit.location;
		points = unit.movementPoints.remaining;
		attacked = unit.hasAttackedThisTurn;
		if (!unit.CanBeActive() || unit.IsOnSentry) return;
		if (group == null) {
			foreach (var tile in origin.neighbors.Values) {
				var intent = unit.AttackIntentAt(tile);
				if (intent != MapUnit.Intent.Disabled) targets[tile] = intent;
			}
		}
		if (unit.IsLoaded()) return;

		var best = new Dictionary<Tile, float> { [origin] = points };
		var queue = new PriorityQueue<Tile, float>();
		queue.Enqueue(origin, -points);
		while (queue.TryDequeue(out var from, out var priority)) {
			if (-priority < best[from]) continue;
			foreach (var (direction, to) in from.neighbors) {
				if (!Tile.IsTileValid(to) || !unit.owner.HasExploredTile(to)) continue;
				if (unit.IsWaterUnit() && GameMap.IsLandStrip(from, to)) continue;
				var remaining = new MovementPoints();
				remaining.reset(-priority);
				remaining.onUnitMove(group?.StepCost(from, direction, to) ?? TilePath.GetMovementCost(unit, from, direction, to));
				if (best.TryGetValue(to, out float known) && known >= remaining.remaining) continue;
				if (group != null) {
					if (!group.CanEnter(to)) continue;
				} else if (!unit.CanEnterPeacefully(to, out var intent) || intent != MapUnit.Intent.MoveFreely) continue;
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
