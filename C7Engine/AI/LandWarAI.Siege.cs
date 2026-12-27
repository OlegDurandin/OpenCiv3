using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;
using C7Engine.Pathing;

namespace C7Engine.AI;

internal sealed partial class LandWarAI {
	// Consider only surveyed, visible positions touching both the unit
	// and the city. Don't step into a second enemy stack's attack range.
	private static IEnumerable<Tile> Approaches(Player player, Tile city, Tile from) =>
		from.neighbors.Values.Where(t => Tile.IsTileValid(t) && t != city && t.DistanceTo(city) == 1
			&& player.tileKnowledge.isActiveTile(t) && t.IsLand() && !t.HasCity() && !t.HasBarbarianCamp()
			&& !t.HasGoodyHut() && (t.OwningPlayer() is not Player owner || !Trespass.WouldTrespass(player, owner))
			&& !t.neighbors.Values.Any(n => n != city && player.tileKnowledge.isActiveTile(n)
				&& n.unitsOnTile.Any(u => VisibleThreat(player, u))));

	private static bool MayOccupy(MapUnit unit, Tile tile) =>
		unit.CanEnterPeacefully(tile, out var intent) && intent == MapUnit.Intent.MoveFreely;

	private static double Cover(Tile tile) => tile.overlayTerrainType.defenseBonus.amount
		+ tile.overlays.GetDefenseBonuses().Sum(b => b.amount);

	// Change only the last approach, without delaying a same-turn attack.
	private static TilePath ChooseApproach(MapUnit unit, Tile city, TilePath path) {
		Tile from = unit.location;
		float Cost(Tile t) => TilePath.GetMovementCost(unit, from, from.DirectionTo(t), t);
		float budget = Cost(path.PeekNext());
		var via = Approaches(unit.owner, city, from).Where(t => MayOccupy(unit, t) && Cost(t) <= budget)
			.OrderBy(t => city.HasRiverCrossing(city.DirectionTo(t)))
			.ThenByDescending(t => t.HasRoad()).ThenByDescending(Cover)
			.ThenByDescending(t => t == path.PeekNext()).FirstOrDefault();
		return via == null || via == path.PeekNext() ? path : new TilePath(city, new([via, city]));
	}

	private static bool Committed(Player p, City city) =>
		p.campaign is { Launched: true, ConsolidatingSince: null } plan
		&& plan.Enemy == city.owner.id && plan.Objective == city.id;

	private static bool JointObjective(Player us, City city) =>
		Committed(us, city) && Treaties.HasAllianceAgainst(us, city.owner)
		&& EngineStorage.gameData.GetKnownRivals(us).Any(ally => !ally.isHuman && !ally.defeated
			&& Committed(ally, city) && PlayerRelationship.AtWar(ally, city.owner)
			&& Treaties.AlliedAgainst(us, ally, city.owner));

	// Two columns can otherwise wait forever for enough orders to take
	// the city alone. Allow one favorable opening fight, then reassess
	// the survivors with our own orders. Never move or spend allied units.
	private static MapUnit SupportAssault(Player us, Tile target, List<MapUnit> ready) {
		var city = target.cityAtTile;
		var support = target.neighbors.Values.Where(t => !t.HasCity() && us.tileKnowledge.isActiveTile(t))
			.SelectMany(t => t.unitsOnTile).Where(u => u.owner != us && !u.owner.isHuman
				&& u.IsVisibleTo(us) && !u.IsLoaded() && u.IsLandUnit() && u.CanAttack()
				&& !u.unitType.immobile && u.flagOrigin == null && !Wounded(u)
				&& Committed(u.owner, city) && PlayerRelationship.AtWar(u.owner, city.owner)
				&& Treaties.AlliedAgainst(us, u.owner, city.owner)).ToList();
		if (support.Count == 0) return null;
		int orders = ready.Sum(AttackOrders) + support.Count;
		double strength = ready.Sum(Attack) + support.Sum(Attack);
		return ready.FirstOrDefault(u => CanPressAttack(us, target, u, orders, strength)
			&& u.PreviewAttack(target)?.WinChance >= 0.65);
	}

	// Give an occupied objective a short window to gather the second
	// wave. City relief, threatened posts and interceptions take priority.
	private async Task Consolidate() {
		if (player.campaign is not { ConsolidatingSince: not null } plan
				|| player.cities.Find(c => c.id == plan.Objective) is not City city) return;
		Tile rally = city.location;
		int slots = 3;
		foreach (var unit in troops.Where(Available).Where(u => !Wounded(u) && u.CanAttack()
				&& (u.IsArmy() || u.unitType.attack >= u.unitType.defense)
				&& u.location.DistanceTo(rally) <= 3 && u.location.continent == rally.continent)
				.OrderBy(u => u.location.DistanceTo(rally)).ThenByDescending(Attack).ToList()) {
			Tile from = unit.location;
			if (from != rally) {
				if (Exposed(from) || guns.Any(g => g.location == from)) continue;
				var search = PathingAlgorithmChooser.Choose(unit, rally: false, useLandSearch: true, knownOnly: true);
				var path = search.PathFrom(from, rally, unit);
				if (path.PathLength() <= 0 || path.PathLength() > 3) continue;
				await March(unit, path);
				if (unit.location == from) continue;
			}
			Hold(unit);
			if (--slots == 0) break;
		}
	}

	// Once the assault stalls, cover the largest exposed stack. City
	// defense and artillery escorts have already reserved their units.
	private async Task CoverSiege(Tile city, List<MapUnit> group) {
		var stack = group.Where(u => u.location != null && u.CombatHitPoints() > 0 && !u.IsLoaded()
				&& u.location.DistanceTo(city) == 1 && !u.location.HasCity())
			.GroupBy(u => u.location).OrderByDescending(g => g.Count()).FirstOrDefault();
		if (stack == null) return;
		Tile front = stack.Key;
		var game = EngineStorage.gameData;
		game.scenarioTrace?.Invoke(player, $"siege/{city.cityAtTile.name}/{stack.Count()}");
		bool Shield(MapUnit u) => u.owner == player && !u.IsLoaded() && u.CanDefendOnLand()
			&& u.unitType.defense > u.unitType.attack && !Wounded(u);
		var guard = front.unitsOnTile.FirstOrDefault(Shield);
		if (guard != null) {
			if (troops.Contains(guard) && !assigned.Contains(guard)) Hold(guard);
			return;
		}
		// One step only. Never expose a civilian or a second front, or
		// march through an unseen tile to get to the stack.
		foreach (var unit in front.neighbors.Values.Where(t => Tile.IsTileValid(t) && t != city
				&& player.tileKnowledge.isActiveTile(t) && t.unitsOnTile.Any(Shield)
				&& !t.unitsOnTile.Any(u => u.owner == player && !u.CanDefendOnLand()) && !Exposed(t))
				.SelectMany(t => t.unitsOnTile).Where(u => troops.Contains(u) && Available(u) && Shield(u))
				.OrderByDescending(u => u.DefensiveValue(null)).ToList()) {
			if (!MayOccupy(unit, front)) continue;
			if (await unit.Move(unit.location.DirectionTo(front)) && unit.location == front) {
				Hold(unit);
				game.scenarioTrace?.Invoke(player, $"siege-cover/{city.cityAtTile.name}");
				break;
			}
		}
	}

	// A stalled siege can cover another approach without giving up the
	// original position. Move pairs, leave at least two behind, and never
	// take passengers off ships or expose a battery to a counterattack.
	private static async Task Surround(Player player, Tile city, List<MapUnit> ready) {
		if (ready.Count < 4) return;
		foreach (var stack in ready.Where(u => !u.IsLoaded()).GroupBy(u => u.location)) {
			Tile from = stack.Key;
			if (stack.Count() < 4 || from.HasCity()) continue;
			var column = stack.OrderByDescending(u => u.DefensiveValue(null)).ToList();
			var flanks = Approaches(player, city, from)
				.Where(t => !t.unitsOnTile.Any(u => u.owner == player))
				.OrderByDescending(t => t.HasRailroad()).ThenByDescending(t => t.HasRoad())
				.ThenBy(t => city.HasRiverCrossing(city.DirectionTo(t))).ThenByDescending(Cover).ToList();
			// Leave the strongest defender in place. Move the next best
			// defender first so the flank is covered even if movement stops.
			foreach (var flank in flanks) {
				if (column.Count < 4) break;
				var pair = column.Skip(1).Where(u => MayOccupy(u, flank)).Take(2).ToList();
				if (pair.Count < 2) continue;
				foreach (var unit in pair) {
					column.Remove(unit);
					if (!MayOccupy(unit, flank) || !await unit.Move(from.DirectionTo(flank)) || unit.location != flank)
						break;
				}
			}
		}
	}
}
