using C7GameData;
using System.Linq;
using System.Threading.Tasks;

internal static class TouchAir {
	internal static bool Ready(Player owner, MapUnit plane, UnitAction mission) =>
		TouchRoster.Listed(owner, plane) && plane.CanBeActive() && !plane.IsOnSentry
		&& !plane.unitType.nuclearWeapon && !plane.unitType.cruiseMissile
		&& plane.CanFlyMission() && plane.HasAirMission(mission)
		&& mission is UnitAction.Bombing or UnitAction.Rebase;

	internal record Plan(Tile Target, Player Enemy, MapUnit.BombardTarget Kind, MapUnit[] Planes);

	internal record Wing(Player Owner, int Turn, Tile From, UnitAction Mission, MapUnit[] Selection) {
		private bool Available(MapUnit plane) => Ready(Owner, plane, Mission) && plane.location == From;

		private bool Strike(MapUnit plane, Tile tile, out Player enemy, out MapUnit.BombardTarget kind) {
			enemy = null;
			kind = MapUnit.BombardTarget.None;
			if (!Owner.tileKnowledge.isActiveTile(tile) || !Owner.HasExploredTile(tile)
					|| !plane.CanBombardTile(tile, out kind)
					|| kind is not (MapUnit.BombardTarget.Unit or MapUnit.BombardTarget.City)) return false;
			enemy = kind == MapUnit.BombardTarget.City ? tile.cityAtTile.owner : tile.FindTopDefenderForBombard(plane).owner;
			return enemy != null && enemy != Owner && !Owner.IsAtPeaceWith(enemy)
				&& (!tile.HasCity() || tile.cityAtTile.owner == enemy);
		}

		// The range outline uses the longest-range plane. Highlight a target
		// only if at least one selected plane could actually fly there.
		internal bool CanTarget(Tile tile) {
			if (!Tile.IsTileValid(tile) || tile == From) return false;
			foreach (var plane in Selection) {
				if (Available(plane) && (Mission == UnitAction.Rebase
						? plane.CanRebaseTo(tile) : Strike(plane, tile, out _, out _))) return true;
			}
			return false;
		}

		internal Plan Preview(Tile tile) {
			if (!CanTarget(tile)) return null;
			var ready = Selection.Distinct().Where(Available);
			if (Mission == UnitAction.Rebase) {
				int slots = tile.cityAtTile?.owner == Owner || tile.IsAirfieldOf(Owner)
					? int.MaxValue : tile.unitsOnTile.Where(u => u.owner == Owner && u.unitType.canCarryAircraft)
						.Sum(u => u.FreeCapacity());
				var planes = ready.Where(u => u.CanRebaseTo(tile)).Take(slots).ToArray();
				return planes.Length == 0 ? null : new(tile, null, MapUnit.BombardTarget.None, planes);
			}
			var first = ready.First(u => Strike(u, tile, out _, out _));
			Strike(first, tile, out var enemy, out var kind);
			var wave = ready.Where(u => Strike(u, tile, out var other, out var hit) && other == enemy && hit == kind);
			return new(tile, enemy, kind, wave.ToArray());
		}

		internal async Task<(int used, int lost)> Execute(GameData data, Plan plan) {
			if (data.turn != Turn || Preview(plan.Target) is not Plan live || live.Enemy != plan.Enemy
					|| live.Kind != plan.Kind || !live.Planes.SequenceEqual(plan.Planes)) return (0, 0);
			int used = 0, lost = 0;
			foreach (var plane in plan.Planes) {
				if (data.turn != Turn || !Owner.units.Contains(plane) || !From.unitsOnTile.Contains(plane) || !Available(plane)) break;
				if (Mission == UnitAction.Rebase) {
					if (!plane.CanRebaseTo(plan.Target)) break;
					plane.Rebase(plan.Target);
				} else {
					// Never redirect a wave from a defeated unit to a town or an improvement.
					if (!Strike(plane, plan.Target, out var enemy, out var kind) || enemy != plan.Enemy || kind != plan.Kind) break;
					await plane.Bombard(plan.Target);
					if (!Owner.units.Contains(plane)) lost++;
				}
				used++;
			}
			return (used, lost);
		}
	}
}
