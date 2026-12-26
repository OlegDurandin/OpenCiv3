using C7GameData;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

// A wave is one order per selected unit. Capture, peace or loss of sight
// ends the order, never turning follow-up attacks into ordinary moves.
internal static class TouchBattle {
	internal enum Mode { Attack, Fire, Landing }
	internal record Strike(MapUnit Unit, ID Transport, int Health, MapUnit Defender, int EnemyHealth, double? Chance);
	internal record Target(Tile Tile, Player Enemy, Mode Mode, Strike[] Forces);
	internal enum Limit { None, FirstLoss, EvenOdds }
	internal record Result(int Used, int Lost, Limit StoppedBy = Limit.None);

	// Show the fighters and modifiers at the start of the engagement.
	// PreviewAttack still owns the full multi-round probability calculation.
	internal static (double Attack, double Defense, bool River) Opening(MapUnit unit, MapUnit defender) {
		var direction = unit.location.DirectionTo(defender.location);
		var attack = unit.Combatant(defender, CombatRole.Attack);
		var defense = defender.Combatant(attack, CombatRole.Defense);
		attack = unit.Combatant(defense, CombatRole.Attack);
		return (attack.StrengthVersus(defense, CombatRole.Attack, direction),
			defense.StrengthVersus(attack, CombatRole.Defense, direction),
			defender.location.HasRiverCrossing(direction.Reversed()));
	}

	internal static string Percent(double chance) => chance switch {
		> 0 and < 0.01 => "< 1%",
		> 0.99 and < 1 => "> 99%",
		_ => $"{System.Math.Round(chance * 100)}%"
	};

	private static bool Ready(Player owner, MapUnit u) =>
		TouchRoster.Listed(owner, u) && !u.IsAirUnit() && !u.unitType.nuclearWeapon && !u.unitType.cruiseMissile
		&& u.CanAttackThisTurn() && !u.IsOnSentry && u.movementPoints.canMove
		&& !u.isAutomated && u.WorkerJob == null && !(u.path?.PathLength() > 0)
		&& (!u.IsLoaded() ? !u.isFortified : u.unitType.amphibious && u.location.IsWater());

	private static Strike Preview(Player owner, MapUnit u, Tile from, Tile target, Player enemy, Mode mode) {
		if (!Ready(owner, u) || u.location != from || !from.unitsOnTile.Contains(u)
				|| !owner.HasExploredTile(target) || !owner.tileKnowledge.isActiveTile(target)
				|| owner == enemy || owner.IsAtPeaceWith(enemy)
				|| (target.HasCity() && target.cityAtTile.owner != enemy)) return null;
		MapUnit defender;
		double? chance = null;
		if (mode == Mode.Fire) {
			if (u.IsLoaded() || !u.unitType.actions.Contains(UnitAction.Bombard)
					|| !u.CanBombardTile(target, out var kind)
					|| kind is not (MapUnit.BombardTarget.Unit or MapUnit.BombardTarget.City)) return null;
			defender = target.FindTopDefenderForBombard(u);
		} else {
			if (u.IsLoaded() != (mode == Mode.Landing) || !u.CanAttack() || !from.neighbors.ContainsValue(target)
					|| !u.CanEnter(target, out var intent) || intent != MapUnit.Intent.Fight) return null;
			if (u.IsLoaded() && !from.unitsOnTile.Any(s => TouchFleet.Ship(owner, s) && u.IsLoadedIn(s))) return null;
			var preview = u.PreviewAttack(target);
			// Boarding fortifies passengers. Never wake them just to obtain odds.
			defender = preview?.Defender ?? target.FindTopDefender(u, target.UnitsVisibleTo(owner));
			chance = preview?.WinChance;
		}
		if (defender == MapUnit.NONE ? !target.HasCity() : defender.owner != enemy) return null;
		return new(u, u.loadedOnUnitId, u.CombatHitPoints(), defender,
			defender == MapUnit.NONE ? 0 : defender.CombatHitPoints(), chance);
	}

	internal static IEnumerable<Target> Targets(Player owner, Tile from, IEnumerable<MapUnit> source) {
		var units = source.Where(u => Ready(owner, u)).Distinct().ToArray();
		if (units.Length == 0) yield break;
		int range = units.Max(u => u.unitType.actions.Contains(UnitAction.Bombard) ? System.Math.Max(1, u.unitType.bombardRange) : 1);
		foreach (var target in from.GetTilesWithinTileSquare(range).Where(Tile.IsTileValid).Distinct()) {
			if (target == from || !owner.HasExploredTile(target) || !owner.tileKnowledge.isActiveTile(target)) continue;
			var enemy = target.cityAtTile?.owner ?? target.UnitsVisibleTo(owner).FirstOrDefault(u => u.owner != owner)?.owner;
			if (enemy == null || enemy == owner || owner.IsAtPeaceWith(enemy)) continue;
			foreach (var mode in new[] { Mode.Fire, Mode.Attack, Mode.Landing }) {
				var forces = units.Select(u => Preview(owner, u, from, target, enemy, mode)).Where(s => s != null)
					.OrderByDescending(s => s.Chance).ThenByDescending(s => s.Health).ToArray();
				if (forces.Length > 0) yield return new(target, enemy, mode, forces);
			}
		}
	}

	internal static async Task<Result> Execute(GameData data, Player owner, int turn, Tile from, Target plan, Limit limit = Limit.None) {
		Strike Check(Strike s) => Preview(owner, s.Unit, from, plan.Tile, plan.Enemy, plan.Mode);
		if (data.turn != turn || plan.Forces.Select(s => s.Unit).Distinct().Count() != plan.Forces.Length
				|| plan.Forces.Any(s => !owner.units.Contains(s.Unit) || s != Check(s))) return new(0, 0);
		int used = 0, lost = 0;
		foreach (var strike in plan.Forces) {
			var unit = strike.Unit;
			if (data.turn != turn || !owner.units.Contains(unit) || Check(strike) is not Strike live
					|| live.Transport != strike.Transport || live.Health != strike.Health) break;
			// Recalculate against the defender who will actually fight next.
			// With the odds limit, never commit a unit on an unknown estimate.
			if (limit == Limit.EvenOdds && live.Chance is not (>= 0.5))
				return new(used, lost, limit);
			// Never switch from a unit to shelling the town once no units can be hit.
			if (plan.Mode == Mode.Fire) {
				if (live.Defender == MapUnit.NONE && strike.Defender != MapUnit.NONE) break;
				await unit.Bombard(plan.Tile);
			} else await unit.Move(from.DirectionTo(plan.Tile));
			used++;
			if (!owner.units.Contains(unit)) {
				lost++;
				if (limit == Limit.FirstLoss && used < plan.Forces.Length) return new(used, lost, limit);
			} else if (unit.location == plan.Tile) break;
		}
		return new(used, lost);
	}
}
