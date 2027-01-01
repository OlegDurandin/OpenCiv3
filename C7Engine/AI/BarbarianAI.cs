using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;

namespace C7Engine;

// What barbarian units do in their turn, read from Civ3Conquests.exe
// (0x44fb60, called from 0x461270). Each unit thinks for itself, forgets its
// orders every turn and never weighs its chances. The game's barbarian
// activity only governs how many units appear, not what they do.
//
// A unit with nothing to do stays put: the original lets it wander only with
// NoAIPatrol=0 in conquests.ini, and the default is 1 (0x56c20f).
public static class BarbarianAI {
	private const int NearbyRank = 2;  // spiral indices below 25
	private const int HuntingRank = 6; // below 169
	private const double Epsilon = 0.0001;

	public static async Task PlayTurn(Player player, GameData gameData) {
		if (!player.isBarbarians)
			throw new ArgumentException("Barbarian AI can only play barbarian players");

		foreach (MapUnit unit in player.units.ToArray())
			await PlayUnit(unit);
	}

	internal static async Task PlayUnit(MapUnit unit) {
		Player player = unit.owner;
		Queue<Tile> route = new();
		while (player.units.Contains(unit) && unit.movementPoints.canMove) {
			if (MustStay(unit)) {
				Settle(unit);
				return;
			}
			if (route.Count == 0) {
				if (unit.IsWaterUnit() && BombardTarget(unit) is Tile shelled) {
					await unit.Bombard(shelled);
					continue; // that was its attack for the turn
				}
				route = unit.IsWaterUnit() ? HuntAtSea(unit) : ChooseOnLand(unit);
				if (route == null) {
					// No man's land is left alone (0x44c1b0).
					if (unit.location.OwningPlayer() is Player owner && owner != player && !unit.location.HasColony && unit.Pillage())
						return;
					route = Recover(unit) ?? Hunt(unit);
				}
				if (route.Count == 0) {
					Settle(unit);
					return;
				}
			}

			Tile from = unit.location;
			float moves = unit.movementPoints.remaining;
			bool attacked = unit.hasAttackedThisTurn;
			if (!await unit.Move(from.DirectionTo(route.Dequeue())) && player.units.Contains(unit)) {
				Settle(unit);
				return;
			}
			if (unit.location == from) {
				route.Clear();
				if (unit.movementPoints.remaining == moves && unit.hasAttackedThisTurn == attacked) {
					Settle(unit);
					return;
				}
			}
		}
	}

	private static void Settle(MapUnit unit) {
		if (!unit.isFortified) unit.Fortify();
	}

	private static bool MustStay(MapUnit unit) {
		if (unit.unitType.attack <= 0 || unit.unitType.defense <= 0 || !unit.CanAttackThisTurn()
				|| !(unit.IsLandUnit() || unit.IsWaterUnit()))
			return true;
		if (unit.IsWaterUnit() || !unit.location.HasBarbarianCamp()) return false;

		// One basic unit keeps the camp, and so does the last defender
		// (0x5a5d30).
		UnitPrototype basic = EngineStorage.gameData.barbarianInfo.basicBarbarian;
		var others = unit.location.unitsOnTile.Where(u => u != unit && u.owner == unit.owner);
		return unit.unitType == basic ? others.All(u => u.unitType != basic) : !others.Any(u => u.CanDefendOnLand());
	}

	// Easy prey first. Null when there is none, so that the unit may pillage
	// the square it is on.
	private static Queue<Tile> ChooseOnLand(MapUnit unit) {
		Queue<Tile> First(Func<Tile, bool> wanted, int rank, int turns) {
			List<Tile> targets = Around(unit, rank).Where(t => wanted(t) && Undefended(unit, t)).ToList();
			if (targets.Count == 0) return null;
			Search search = new(unit, targets, turns);
			Tile target = targets.Find(search.Reached);
			return target == null ? null : search.RouteTo(target);
		}

		// Anything of an enemy's nearby that is a certain win (0x4a7310).
		return First(t => HasEnemyCity(unit, t) || HasEnemyUnits(unit, t) || unit.ForeignHolder(t) != null, NearbyRank, 1)
			?? Nearest(unit, EnemyCities(unit).Where(t => Undefended(unit, t)), 1) // 0x44d690
			?? Nearest(unit, Around(unit, HuntingRank).Where(t => t.HasColony && Undefended(unit, t)), 2); // 0x44da00
	}

	// A wounded unit rests where it can heal, or walks to the nearest such
	// square (0x465690). Null for a healthy unit.
	private static Queue<Tile> Recover(MapUnit unit) {
		if (unit.hitPointsRemaining >= unit.maxHitPoints) return null;
		if (unit.HealRateAt(unit.location) > 0) return new();
		bool Restful(Tile tile) => unit.HealRateAt(tile) > 0 && tile.unitsOnTile.All(u => u.owner == unit.owner);
		return Nearest(unit, Around(unit, 4).Where(Restful))
			?? new Search(unit, Restful).RouteToNearest() ?? new();
	}

	// The nearest enemy city or unit within 13x13, seen through any fog. A
	// unit in the open seems twice as far as a city.
	private static Queue<Tile> Hunt(MapUnit unit) =>
		Nearest(unit, Around(unit, HuntingRank).Where(t => HasEnemyCity(unit, t) || HasEnemyUnits(unit, t)),
			weight: t => t.HasCity() ? 1 : 2) ?? new();

	private static Queue<Tile> HuntAtSea(MapUnit unit) =>
		Nearest(unit, Around(unit, HuntingRank).Where(t => HasEnemyUnits(unit, t))) ?? new();

	// Ours: the original ranks the targets by value (0x44c3c0), which wasn't
	// worked out. No barbarian ship in the known BIQs can bombard.
	private static Tile BombardTarget(MapUnit unit) {
		if (unit.unitType.bombard <= 0 || unit.unitType.cruiseMissile || !unit.HasBombardAbility()) return null;
		return unit.location.GetTilesWithinTileSquare(unit.unitType.bombardRange).Where(Tile.IsTileValid)
			.Select(t => (tile: t, can: unit.CanBombardTile(t, out var kind), kind))
			.Where(x => x.can && unit.BombardVictim(x.tile, x.kind) is Player victim && victim != unit.owner)
			.OrderBy(x => x.kind == MapUnit.BombardTarget.Improvement).Select(x => x.tile).FirstOrDefault();
	}

	private static IEnumerable<Tile> Around(MapUnit unit, int rank) => unit.location.GetTilesWithinTileSquare(rank)
		.Where(t => Tile.IsTileValid(t) && t != unit.location && t.continent == unit.location.continent
			&& t.IsLand() == unit.IsLandUnit());

	private static IEnumerable<Tile> EnemyCities(MapUnit unit) => EngineStorage.gameData.cities
		.Where(c => c.owner != unit.owner && c.location.continent == unit.location.continent)
		.Select(c => c.location).OrderBy(unit.location.DistanceTo);

	private static bool HasEnemyCity(MapUnit unit, Tile tile) => tile.HasCity() && tile.cityAtTile.owner != unit.owner;

	private static bool HasEnemyUnits(MapUnit unit, Tile tile) =>
		tile.unitsOnTile.Any(u => u.owner != unit.owner && u.IsVisibleTo(unit.owner));

	private static bool Undefended(MapUnit unit, Tile tile) {
		MapUnit defender = tile.FindTopDefender(unit, tile.UnitsVisibleTo(unit.owner));
		return defender == MapUnit.NONE || !(defender.unitType.defense > 0 || defender.IsArmy() && defender.IsCombatUnit());
	}

	// The cheapest target to reach, the earlier one on a tie, or null.
	private static Queue<Tile> Nearest(MapUnit unit, IEnumerable<Tile> candidates, int turns = int.MaxValue, Func<Tile, int> weight = null) {
		List<Tile> targets = candidates.ToList();
		if (targets.Count == 0) return null;
		Search search = new(unit, targets, turns);
		Tile best = targets.Where(search.Reached).MinBy(t => search.Cost(t) * (weight?.Invoke(t) ?? 1));
		return best == null ? null : search.RouteTo(best);
	}

	// One search outward from the unit answers for all its targets. The cost
	// is in movement points, and points left over at the end of a turn are lost.
	private sealed class Search {
		private readonly Dictionary<Tile, (double cost, Tile previous)> visits = new();
		private readonly Tile start;
		private readonly Tile nearest;

		internal Search(MapUnit unit, List<Tile> targets, int turns) : this(unit, _ => false, targets, turns) { }

		// Stops at the nearest square that will do.
		internal Search(MapUnit unit, Func<Tile, bool> suits) : this(unit, suits, [Tile.NONE], int.MaxValue) { }

		private Search(MapUnit unit, Func<Tile, bool> suits, List<Tile> targets, int turns) {
			start = unit.location;
			double movement = Math.Max(1, unit.MaxMovementPoints());
			double limit = turns == int.MaxValue ? double.PositiveInfinity : turns * movement + Epsilon;
			HashSet<Tile> wanted = [.. targets], done = new();
			PriorityQueue<Tile, double> open = new();
			double spent = Math.Max(0, movement - unit.movementPoints.remaining);
			visits[start] = (spent, null);
			open.Enqueue(start, spent);
			while (wanted.Count > 0 && open.TryDequeue(out Tile tile, out double cost)) {
				if (!done.Add(tile)) continue;
				wanted.Remove(tile);
				if (tile != start && suits(tile)) {
					nearest = tile;
					break;
				}
				// A square that has to be fought for ends the route.
				if (tile != start && (!unit.CanEnterPeacefully(tile) || unit.RisksSinkingAt(tile))) continue;
				double endOfTurn = (Math.Floor((cost + Epsilon) / movement) + 1) * movement;
				foreach (var (direction, next) in tile.neighbors) {
					if (!Tile.IsTileValid(next) || done.Contains(next) || next.IsLand() != unit.IsLandUnit()) continue;
					double arrival = Math.Min(endOfTurn, cost + TilePath.GetMovementCost(unit, tile, direction, next));
					if (arrival > limit || visits.TryGetValue(next, out var known) && known.cost <= arrival) continue;
					if (!unit.CanEnterForcefully(next)) continue;
					visits[next] = (arrival, tile);
					open.Enqueue(next, arrival);
				}
			}
		}

		internal bool Reached(Tile tile) => visits.ContainsKey(tile);

		// What is left of this turn's movement comes free of the distance.
		internal double Cost(Tile tile) => visits[tile].cost - visits[start].cost;

		internal Queue<Tile> RouteToNearest() => nearest == null ? null : RouteTo(nearest);

		internal Queue<Tile> RouteTo(Tile target) {
			Stack<Tile> route = new();
			for (Tile tile = target; tile != start; tile = visits[tile].previous) route.Push(tile);
			return new(route);
		}
	}
}
