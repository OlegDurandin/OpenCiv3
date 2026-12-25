using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;

namespace C7Engine.Pathing;

// One preview and destination. Each unit gets its own consumable queue,
// so faster units can arrive earlier and orders can be cancelled separately.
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

	public int Turns(TilePath route) => members.Max(u =>
		route.PathCost(owner, origin, u.MaxMovementPoints(), u.movementPoints.remaining, u));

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

		foreach (var unit in members)
			unit.path = new TilePath(from, new Queue<Tile>(route.path)) { PeacefulOnly = true };
		foreach (var unit in members)
			await unit.MoveAlongPath();
		return true;
	}
}
