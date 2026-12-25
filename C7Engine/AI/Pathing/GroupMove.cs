using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;

namespace C7Engine.Pathing;

// Units march one square at a time. Individual queues let a unit leave
// the formation without changing the route of the remaining members.
public sealed class GroupMove {
	private readonly MapUnit[] members;
	private readonly Tile origin;
	private readonly Player owner;
	private readonly int turn;
	public int Count => members.Length;
	public MapUnit Leader => members[0];

	public static bool Eligible(MapUnit u) => u.hitPointsRemaining > 0 && u.CanBeActive()
		&& !u.IsOnSentry && !u.IsLoaded() && !u.IsAirUnit() && !u.unitType.immobile
		&& u.unitType.actions.Contains(UnitAction.Goto);

	public GroupMove(IEnumerable<MapUnit> units) {
		members = units.Distinct().OrderBy(u => u.movementPoints.remaining).ThenBy(u => u.MaxMovementPoints()).ToArray();
		if (Count == 0) return;
		origin = Leader.location;
		owner = Leader.owner;
		turn = EngineStorage.gameData.turn;
	}

	public bool Ready(Player player) {
		if (Count < 2 || player != owner || turn != EngineStorage.gameData.turn) return false;
		foreach (var u in members)
			if (u.owner != owner || u.location != origin || !Eligible(u) || u.IsWaterUnit() != Leader.IsWaterUnit())
				return false;
		return true;
	}

	internal bool CanEnter(Tile tile) {
		if (!owner.HasExploredTile(tile)) return false;
		foreach (var u in members)
			if (!u.CanEnterPeacefully(tile, out var intent) || intent != MapUnit.Intent.MoveFreely || u.RisksSinkingAt(tile))
				return false;
		return true;
	}

	internal float StepCost(Tile from, TileDirection direction, Tile to) {
		float cost = 0;
		foreach (var member in members)
			cost = System.Math.Max(cost, TilePath.GetMovementCost(member, from, direction, to));
		return cost;
	}

	public TilePath Plan(Tile target) {
		if (!Ready(owner) || !Tile.IsTileValid(target) || !CanEnter(target)) return TilePath.NONE;
		var finder = new AStarAlgorithm(new UnitWalker(Leader),
			(from, to) => from.DistanceTo(to) / 100.0, (tile, _) => CanEnter(tile));
		return finder.PathFrom(origin, target, Leader);
	}

	public int Turns(TilePath route) => Turns(route, out _);

	public int Turns(TilePath route, out Tile firstStop) {
		firstStop = null;
		if (route.PathLength() <= 0) return -1;
		var points = members.Select(u => u.movementPoints).ToArray();
		int turns = 1;
		Tile from = origin;
		foreach (var step in route.path) {
			if (points.Any(p => !p.canMove)) {
				turns++;
				for (int i = 0; i < members.Length; i++)
					points[i].reset(members[i].MaxMovementPoints());
			}
			for (int i = 0; i < members.Length; i++)
				points[i].onUnitMove(TilePath.GetMovementCost(members[i], from, from.DirectionTo(step), step));
			if (turns == 1) firstStop = step;
			from = step;
		}
		return turns;
	}

	public async Task<bool> Execute(Player player, TilePath route) {
		// Check the whole order before writing any paths. The selected units
		// or the world may have changed since we displayed the preview.
		if (!Ready(player) || route == null || route.PathLength() <= 0 ||
				members.Any(u => EngineStorage.gameData.GetUnit(u.id) != u)) return false;
		Tile from = origin;
		foreach (var step in route.path) {
			if (!from.neighbors.ContainsValue(step) || !CanEnter(step)
					|| (Leader.IsWaterUnit() && GameMap.IsLandStrip(from, step))) return false;
			from = step;
		}
		if (from != route.destination) return false;

		var group = Guid.NewGuid();
		foreach (var unit in members)
			unit.path = new TilePath(from, new Queue<Tile>(route.path)) { PeacefulOnly = true, GroupId = group };
		await Continue(owner, group);
		return true;
	}

	public static void Cancel(Player player, Guid group) {
		foreach (var unit in player.units)
			if (unit.path?.GroupId == group) unit.path = TilePath.NONE;
	}

	internal static async Task Continue(Player player, Guid group) {
		var moving = player.units.Where(u => u.path?.GroupId == group && u.path.PathLength() > 0).ToArray();
		if (moving.Length == 0 || moving.Any(u => u.path.GroupMoving)) return;
		var paths = moving.Select(u => u.path).ToArray();
		foreach (var path in paths) path.GroupMoving = true;
		try {
			while (paths[0].PathLength() > 0 && moving.All(u => u.movementPoints.canMove)) {
				var from = moving[0].location;
				var next = paths[0].PeekNext();
				// Stop the formation before anybody attacks, boards a ship or
				// continues past a newly blocked square on a subsequent turn.
				if (!from.neighbors.ContainsValue(next) || moving.Any(u =>
						u.owner != player || u.location != from || u.hitPointsRemaining <= 0
						|| u.path?.GroupId != group || u.path.PeekNext() != next
						|| !u.CanEnterPeacefully(next, out var intent) || intent != MapUnit.Intent.MoveFreely
						|| u.RisksSinkingAt(next))) {
					Cancel(player, group);
					break;
				}
				for (int i = 0; i < moving.Length; i++) {
					var unit = moving[i];
					if (unit.path != paths[i]) return;
					paths[i].Next();
					if (!await unit.Move(from.DirectionTo(next), true) || unit.location != next) {
						Cancel(player, group);
						return;
					}
				}
			}
		} finally {
			foreach (var path in paths) path.GroupMoving = false;
		}
	}
}
