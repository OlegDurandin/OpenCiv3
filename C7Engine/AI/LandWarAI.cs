using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.AI.UnitAI;
using C7Engine.Pathing;
using C7GameData;
using static C7GameData.PlayerRelationship;

namespace C7Engine.AI;

// A one-turn plan. Rebuild it after diplomacy each turn so a peace treaty,
// a lost city or a newly spotted stack changes orders immediately.
internal sealed class LandWarAI {
	internal const int OffensiveRadius = 12;
	private const int ReinforcementRadius = 6;
	private const int MaxGroupSize = 8;
	private readonly Player player;
	private readonly List<(Tile target, List<MapUnit> group)> assaults = new();
	private readonly List<MapUnit> troops;
	private readonly List<MapUnit> guns;
	private readonly List<MapUnit> threats;
	private readonly HashSet<MapUnit> assigned = new();

	internal static bool IsArtillery(UnitPrototype type) =>
		type.categories.Contains("Land") && type.attack == 0 && type.bombard > 0
		&& type.bombardRange > 0 && type.actions.Contains(UnitAction.Bombard)
		&& !type.nuclearWeapon && !type.cruiseMissile;

	internal static bool CanMobilize(MapUnit u) => u.IsLandUnit() && !u.IsLoaded()
			&& !u.unitType.isKing && !u.unitType.isLeader && !u.unitType.isSettler && !u.unitType.isWorker
			&& !u.IsMissile() && u.currentAI is (null or DefenderAI or CombatAI or ExplorerAI)
			&& !VictoryLocationAI.ShouldHold(u, u.owner);

	private LandWarAI(Player player) {
		this.player = player;
		var free = player.units.Where(CanMobilize).ToList();
		guns = free.Where(u => IsArtillery(u.unitType)).ToList();
		troops = free.Where(u => u.CanDefendOnLand() && !IsArtillery(u.unitType)).ToList();
		threats = player.tileKnowledge.activeTiles.SelectMany(t => t.unitsOnTile).Where(u => VisibleThreat(player, u)).ToList();
	}

	internal static async Task<HashSet<MapUnit>> Execute(Player player) {
		if (player.isHuman || player.isBarbarians || !IsInAnyWar(player, EngineStorage.gameData.players)) {
			return new();
		}
		var plan = new LandWarAI(player);
		await plan.RecoverWounded();
		await plan.DefendCities();
		plan.Intercept();
		await plan.Advance();
		await plan.FireArtillery();
		await plan.CoverArtillery();
		await AirAI.SupportAssaults(player, plan.assigned, plan.assaults
			.Where(a => a.group.Any(u => ReadyToAttack(u, a.target))).Select(a => a.target));
		foreach (var (target, group) in plan.assaults) {
			await Assault(player, target, group);
		}
		return plan.assigned;
	}

	private void Assign(MapUnit unit) => PlayerAI.AssignForTurn(unit, assigned);

	private void Hold(MapUnit unit) {
		Assign(unit);
		Fortify(unit);
	}

	private static void Fortify(MapUnit unit) {
		if (!unit.isFortified && unit.movementPoints.canMove) {
			unit.Fortify();
		}
	}

	private bool Available(MapUnit unit) => !assigned.Contains(unit) && !unit.unitType.immobile
		&& unit.movementPoints.canMove && unit.CombatHitPoints() > 0;

	private static bool Enemy(Player player, Player other) => other != null && !other.isBarbarians && AtWar(player, other);

	private static bool VisibleThreat(Player player, MapUnit u) => Enemy(player, u.owner) && u.IsLandUnit()
		&& !u.IsLoaded() && u.CanAttack() && u.IsVisibleTo(player);

	internal static double Attack(MapUnit unit) =>
		unit.Combatant(null, CombatRole.Attack).unitType.attack * unit.CombatHitPoints();

	private static bool Wounded(MapUnit unit) => unit.CombatHitPoints() * 2 <= unit.CombatMaxHitPoints();

	// Moving the first wave can reveal defenders that were hidden at turn start.
	private bool Exposed(Tile tile, MapUnit leaving = null) {
		if (tile.cityAtTile?.owner == player) {
			return false;
		}
		foreach (Tile via in tile.neighbors.Values) {
			if (player.tileKnowledge.isActiveTile(via) && via.unitsOnTile.Any(u => VisibleThreat(player, u))) {
				return true;
			}
			// Look one step beyond the perimeter. A raider only needs a
			// fraction of a move left after crossing the intervening tile.
			if (!player.tileKnowledge.isTileKnown(via) || !via.IsLand()) {
				continue;
			}
			foreach (Tile origin in via.neighbors.Values) {
				if (!player.tileKnowledge.isActiveTile(origin) || origin.unitsOnTile.Count == 0 || origin.DistanceTo(tile) != 2) {
					continue;
				}
				foreach (var raider in origin.unitsOnTile) {
					if (VisibleThreat(player, raider) && CanRaidThrough(raider, via, tile, leaving)) {
						return true;
					}
				}
			}
		}
		return false;
	}

	private bool CanRaidThrough(MapUnit raider, Tile via, Tile tile, MapUnit leaving) {
		if (raider.unitType.immobile || via.IsImpassableTo(raider.unitType) || tile.IsImpassableTo(raider.unitType)
			|| (via.HasCity() && via.cityAtTile.owner != raider.owner)
			|| (player.tileKnowledge.isActiveTile(via) && via.unitsOnTile.Any(u => u != leaving && u.owner != raider.owner && u.IsVisibleTo(player)))) {
			return false;
		}
		MovementPoints moves = new();
		moves.reset(raider.MaxMovementPoints());
		moves.onUnitMove(TilePath.GetMovementCost(raider, raider.location, raider.location.DirectionTo(via), via));
		return moves.canMove;
	}

	private async Task RecoverWounded() {
		foreach (var unit in troops.Where(Available).Where(u => Wounded(u)
			|| (u.location.cityAtTile?.owner == player && u.CombatHitPoints() < u.CombatMaxHitPoints()))) {
			if ((Exposed(unit.location) || unit.HealRateAt(unit.location) <= 0)
				&& RetreatRoute(unit) is TilePath escape) {
				await March(unit, escape);
			}
			// Rest costs a full turn without spending movement points.
			Hold(unit);
		}
	}

	// Keep the nearest safe healing tile as a fallback. Continue toward a
	// friendly city only if we can still reach it this turn.
	private TilePath RetreatRoute(MapUnit unit) {
		Dictionary<Tile, (Tile from, MovementPoints moves)> previous = new() { [unit.location] = (null, unit.movementPoints) };
		List<Tile> frontier = [unit.location];
		Tile fallback = null;
		for (int depth = 0; depth < ReinforcementRadius && frontier.Count > 0; ++depth) {
			List<Tile> next = new();
			foreach (var (from, tile) in frontier.SelectMany(t => t.neighbors.Values, (from, tile) => (from, tile))) {
				if (!Tile.IsTileValid(tile) || previous.ContainsKey(tile) || !tile.IsLand()
					|| !player.tileKnowledge.isTileKnown(tile) || Exposed(tile, unit)
					|| (tile.OwningPlayer() is Player owner && Trespass.WouldTrespass(player, owner))
					|| !unit.CanEnterPeacefully(tile, out var intent)
					|| (intent != MapUnit.Intent.MoveFreely && tile.cityAtTile?.owner != player)) {
					continue;
				}
				var moves = previous[from].moves;
				moves.onUnitMove(TilePath.GetMovementCost(unit, from, from.DirectionTo(tile), tile));
				previous[tile] = (from, moves);
				next.Add(tile);
			}
			var city = next.Where(t => t.cityAtTile?.owner == player && unit.HealRateAt(t) > 0)
				.OrderByDescending(unit.HealRateAt).FirstOrDefault();
			if (city != null) {
				fallback = city;
				break;
			}
			fallback ??= next.Where(t => unit.HealRateAt(t) > 0).OrderByDescending(unit.HealRateAt).FirstOrDefault();
			if (fallback != null) {
				next.RemoveAll(t => !previous[t].moves.canMove);
			}
			frontier = next.OrderByDescending(t => previous[t].moves.remaining).ToList();
		}
		if (fallback == null) {
			return null;
		}
		Stack<Tile> steps = new();
		for (Tile t = fallback; t != unit.location; t = previous[t].from) {
			steps.Push(t);
		}
		return new TilePath(fallback, new Queue<Tile>(steps));
	}

	private async Task DefendCities() {
		var needs = new List<(Tile city, int missing)>();
		foreach (City city in player.cities) {
			Tile home = city.location;
			var nearby = threats.Where(u => u.location.continent == home.continent
				&& u.location.DistanceTo(home) <= Math.Clamp(u.MaxMovementPoints(), 2, 4)).ToList();
			var guards = home.unitsOnTile.Where(troops.Contains)
				.OrderByDescending(u => u.DefensiveValue(null)).ThenBy(Attack).ToList();
			double defense = guards.FirstOrDefault()?.DefensiveValue(null) ?? 0;
			int desired = 1 + Math.Min(4, nearby.Count + (nearby.Sum(Attack) > 2 * defense ? 1 : 0));
			// Reserve local guards everywhere before drawing on another city's surplus.
			foreach (var guard in guards.Take(desired)) {
				Hold(guard);
			}
			if (desired > guards.Count) {
				needs.Add((home, desired - guards.Count));
			}
		}

		foreach (var (city, missing) in needs.OrderByDescending(n => n.missing)) {
			int sent = 0;
			foreach (var unit in troops.Where(Available).Where(u => u.location.DistanceTo(city) <= ReinforcementRadius)
				.OrderBy(u => u.location.DistanceTo(city)).ThenByDescending(u => u.DefensiveValue(null)).ThenBy(Attack)) {
				TilePath path = PathingAlgorithmChooser.GetAlgorithm(unit).PathFrom(unit.location, city, unit);
				if (path.PathLength() <= 0) {
					continue;
				}
				Tile start = unit.location;
				await March(unit, path);
				if (unit.location == start) {
					continue;
				}
				Hold(unit);
				if (++sent == missing) {
					break;
				}
			}
		}
	}

	// Give reserves first refusal on visible raiders before distant cities
	// claim them. Use the same bombardment and strength checks as for a siege.
	private void Intercept() {
		var raids = threats.Where(u => !u.location.HasCity()).GroupBy(u => u.location)
			.OrderByDescending(g => g.Key.neighbors.Values.Any(t => t.cityAtTile?.owner == player))
			.ThenByDescending(g => g.Key.OwningPlayer() == player).ThenByDescending(g => g.Sum(Attack))
			.ThenBy(g => g.Key.XCoordinate).ThenBy(g => g.Key.YCoordinate);
		foreach (var raid in raids) {
			Tile target = raid.Key;
			if (target.OwningPlayer() is Player owner && Trespass.WouldTrespass(player, owner)) {
				continue;
			}
			var candidates = troops.Where(Available).Where(u => u.location.DistanceTo(target) == 1
				&& u.CanAttack() && u.CanAttackThisTurn() && u.CanEnter(target))
				.OrderByDescending(Attack).ThenBy(u => target.HasRiverCrossing(target.DirectionTo(u.location))).ToList();
			// Don't divert armor from a city for a lone raider that a
			// conventional unit can already defeat with a comfortable margin.
			if (raid.Count() == 1 && candidates.FirstOrDefault() is MapUnit lead
				&& ModernizationAI.MobileAssault(lead.unitType)
				&& lead.location.neighbors.Values.Any(t => player.tileKnowledge.isActiveTile(t)
					&& Enemy(player, t.cityAtTile?.owner) && lead.CanEnter(t))) {
				var substitute = candidates.FirstOrDefault(u => !ModernizationAI.MobileAssault(u.unitType)
					&& Attack(u) >= 1.5 * Resistance(player, target, u));
				if (substitute != null) {
					candidates = [substitute];
				}
			}
			var group = new List<MapUnit>();
			// Leave reserves for other raids once this one is outmatched.
			foreach (var unit in candidates.Take(MaxGroupSize)) {
				group.Add(unit);
				Assign(unit);
				if (group.Count >= raid.Count() && group.Sum(Attack) >= 1.5 * Resistance(player, target, group[0])) {
					break;
				}
			}
			if (group.Count > 0) {
				assaults.Add((target, group));
			}
		}
	}

	internal static double Resistance(Player player, Tile target, MapUnit attacker) =>
		AssessDefense(player, target, attacker).strength;

	// A campaign preview happens before war is declared. Count the
	// prospective enemy's visible garrison, but never neutral bystanders.
	internal static (int count, double strength) AssessDefense(Player player, Tile target, MapUnit attacker,
			Player prospectiveEnemy = null) {
		if (!player.tileKnowledge.isActiveTile(target)) {
			return (1, 6); // Assume one healthy early defender until we see the city.
		}
		TileDirection? direction = attacker?.location.DistanceTo(target) == 1 ? attacker.location.DirectionTo(target) : null;
		int count = 0;
		double strength = 0;
		foreach (var defender in target.UnitsVisibleTo(player)) {
			if ((defender.owner == prospectiveEnemy || AtWar(player, defender.owner)) && !defender.IsLoaded() && defender.CanDefendOnLand()) {
				++count;
				strength += defender.DefensiveValue(attacker, direction);
			}
		}
		return (count, strength);
	}

	internal static bool CanPressAttack(Player player, Tile target, MapUnit attacker, int orders, double strength) {
		var defense = AssessDefense(player, target, attacker);
		// Each order can remove at most one defender. A full column can
		// still wear down a garrison larger than our group limit.
		return strength >= defense.strength && (!target.HasCity() || orders >= Math.Min(defense.count, MaxGroupSize));
	}

	// A nearby joint siege is worth a short detour. The ally chooses its
	// own orders, so never count its attacks when deciding whether to storm.
	private bool AlliedSiege(Tile city) {
		Player enemy = city.cityAtTile.owner;
		return player.tileKnowledge.isActiveTile(city) && Treaties.HasAllianceAgainst(player, enemy)
			&& city.neighbors.Values.Any(t => player.tileKnowledge.isActiveTile(t)
				&& t.unitsOnTile.Any(u => u.owner != player && u.IsLandUnit() && !u.IsLoaded()
					&& u.CanAttack() && u.IsVisibleTo(player) && AtWar(u.owner, enemy)
					&& Treaties.AlliedAgainst(player, u.owner, enemy)));
	}

	private async Task Advance() {
		var attackers = troops.Where(Available).Where(u => u.CanAttack()
			&& (u.IsArmy() || u.unitType.attack >= u.unitType.defense)).ToList();
		if (attackers.Count == 0) {
			return;
		}
		// Prefer a nearby weak city. Limit long path searches and leave distant
		// units available for field combat and other fronts.
		var targets = player.tileKnowledge.knownTiles.Where(t => Enemy(player, t.cityAtTile?.owner))
			.Select(t => (tile: t, distance: attackers.Min(u => u.location.DistanceTo(t))))
			.Where(t => t.distance <= OffensiveRadius)
			.OrderByDescending(t => t.tile.cityAtTile.id == player.campaign?.Objective)
			.ThenBy(t => t.distance + Resistance(player, t.tile, null) / 6 - (AlliedSiege(t.tile) ? 2 : 0))
			.ThenBy(t => t.tile.XCoordinate).ThenBy(t => t.tile.YCoordinate).ToList();

		foreach (var (target, _) in targets) {
			var group = new List<MapUnit>();
			foreach (MapUnit unit in attackers.Where(Available)
				.Where(u => u.location.continent == target.continent && u.location.DistanceTo(target) <= OffensiveRadius)
				.OrderBy(u => u.location.DistanceTo(target)).ThenByDescending(Attack).Take(12)) {
				if (unit.location.DistanceTo(target) == 1) {
					if (!unit.CanEnter(target)) {
						continue;
					}
				} else {
					// CoverArtillery can cancel an attack but cannot recall a
					// marching escort that has already spent its movement.
					if (guns.Any(g => g.location == unit.location) && Exposed(unit.location)
						&& !unit.location.unitsOnTile.Any(u => u != unit && troops.Contains(u) && !Wounded(u))) {
						Hold(unit);
						continue;
					}
					TilePath path = PathingAlgorithmChooser.GetAlgorithm(unit).PathFrom(unit.location, target, unit);
					if (path.PathLength() <= 0) {
						continue;
					}
					await March(unit, path, stopBefore: target);
				}
				Assign(unit);
				group.Add(unit);
				if (group.Count == MaxGroupSize) {
					break;
				}
			}
			if (group.Count > 0) {
				assaults.Add((target, group));
			}
		}
	}

	// Marching must never initiate combat. Save the last step for the
	// joint attack after all movement and bombardments have resolved.
	internal static async Task March(MapUnit unit, TilePath path, Tile stopBefore = null) {
		foreach (Tile step in path.path) {
			if (step == stopBefore || !unit.movementPoints.canMove || unit.CombatHitPoints() <= 0
				|| !unit.CanEnterPeacefully(step, out var intent)) {
				break;
			}
			// A transport in a port gives the step a Load intent. Moving into
			// the city leaves the unit ashore until it explicitly boards.
			bool enteringPort = intent == MapUnit.Intent.Load && step.cityAtTile?.owner == unit.owner;
			if (intent != MapUnit.Intent.MoveFreely && !enteringPort) {
				break;
			}
			if (!await unit.Move(unit.location.DirectionTo(step)) || unit.location != step) {
				break;
			}
		}
	}

	private bool CanFire(MapUnit gun, Tile tile) {
		if (!player.tileKnowledge.isActiveTile(tile) || (tile.HasCity() && !Enemy(player, tile.cityAtTile.owner))) {
			return false;
		}
		return gun.CanBombardTile(tile, out var kind) && kind == MapUnit.BombardTarget.Unit
			&& Enemy(player, tile.FindTopDefenderForBombard(gun).owner);
	}

	private async Task FireArtillery() {
		foreach (var gun in guns.Where(g => g.movementPoints.canMove && g.CanAttackThisTurn())) {
			Tile target = assaults.Select(a => a.target).FirstOrDefault(t => CanFire(gun, t))
				?? player.tileKnowledge.activeTiles.Where(t => t.unitsOnTile.Count > 0 && CanFire(gun, t))
					.OrderByDescending(t => t.OwningPlayer() == player).ThenBy(t => gun.location.DistanceTo(t)).FirstOrDefault();
			if (target != null) {
				Assign(gun);
				gun.Wake();
				await gun.Bombard(target);
				continue;
			}

			if (Available(gun)) {
				await FollowInfantry(gun);
			}
		}
	}

	// Follow the infantry only if the gun can reach cover this turn.
	// Roads can carry the whole group several tiles in one move.
	private async Task FollowInfantry(MapUnit gun) {
		foreach (var (city, group) in assaults) {
			if (!city.HasCity()) {
				continue;
			}
			int distance = gun.location.DistanceTo(city);
			var positions = group.Where(u => u.CombatHitPoints() > 0).Select(u => u.location).Distinct()
				.Where(t => t.DistanceTo(city) < distance && t.DistanceTo(gun.location) <= ReinforcementRadius)
				.OrderBy(t => t.DistanceTo(gun.location)).Take(3);
			foreach (Tile cover in positions) {
				TilePath path = PathingAlgorithmChooser.GetAlgorithm(gun).PathFrom(gun.location, cover, gun);
				if (path.PathLength() <= 0 || path.PathCost(player, gun.location, gun.MaxMovementPoints(),
					gun.movementPoints.remaining, gun) != 1) {
					continue;
				}
				// Guns are noncombatants for pathing, so check borders explicitly.
				if (path.path.Any(t => (t.OwningPlayer() is Player owner && Trespass.WouldTrespass(player, owner))
					|| !gun.CanEnterPeacefully(t, out var intent) || intent != MapUnit.Intent.MoveFreely)) {
					continue;
				}
				Assign(gun);
				await March(gun, path);
				if (gun.movementPoints.canMove && CanFire(gun, city)) {
					await gun.Bombard(city);
				}
				return;
			}
		}
	}

	// A battery can be captured the moment its last escort attacks. Bring
	// up a free defender, or keep one member of the assault back as cover.
	private async Task CoverArtillery() {
		if (guns.Count == 0) {
			return;
		}
		var committed = assaults.SelectMany(a => a.group, (a, u) => (unit: u, a.group))
			.ToDictionary(order => order.unit, order => order.group);
		foreach (Tile battery in guns.Select(g => g.location).Distinct().Where(t => Exposed(t))) {
			var local = battery.unitsOnTile.Where(troops.Contains).ToList();
			if (local.Any(u => !Wounded(u) && assigned.Contains(u) && !committed.ContainsKey(u))) {
				continue;
			}
			MapUnit guard = null;
			foreach (var escort in troops.Where(Available).Where(u => u.location.DistanceTo(battery) <= 2)
				.OrderBy(u => u.location.DistanceTo(battery)).ThenByDescending(u => u.DefensiveValue(null))) {
				if (escort.location != battery) {
					var route = PathingAlgorithmChooser.GetAlgorithm(escort).PathFrom(escort.location, battery, escort);
					if (route.PathCost(player, escort.location, escort.MaxMovementPoints(), escort.movementPoints.remaining, escort) != 1) {
						continue;
					}
					await March(escort, route);
				}
				if (escort.location == battery) {
					guard = escort;
					break;
				}
			}
			if (guard == null) {
				guard = local.Where(committed.ContainsKey).OrderBy(u => u.movementPoints.canMove && u.CanAttackThisTurn())
					.ThenBy(Attack).ThenByDescending(u => u.DefensiveValue(null)).FirstOrDefault();
				if (guard == null) {
					continue;
				}
				committed[guard].Remove(guard);
			}
			Hold(guard);
		}
	}

	private static bool ReadyToAttack(MapUnit unit, Tile target) =>
		unit.CombatHitPoints() > 0 && !Wounded(unit) && unit.movementPoints.canMove
		&& unit.CanAttackThisTurn() && unit.location.DistanceTo(target) == 1 && unit.CanEnter(target);

	private static int AttackOrders(MapUnit unit) {
		if (!unit.unitType.blitz) {
			return 1;
		}
		// Each fight against a stacked defender costs one movement point.
		// A fractional point left after an approach by road still allows combat.
		var moves = unit.movementPoints;
		int orders = 0;
		while (moves.canMove && orders < MaxGroupSize) {
			++orders;
			moves.onUnitMove(1);
		}
		return orders;
	}

	// Both land columns and amphibious waves have already reserved their units.
	internal static async Task Assault(Player player, Tile target, List<MapUnit> group) {
		if (!player.tileKnowledge.isActiveTile(target)) {
			return;
		}
		bool siege = target.HasCity();
		var ready = group.Where(u => ReadyToAttack(u, target))
			.OrderByDescending(Attack).ThenBy(u => target.HasRiverCrossing(target.DirectionTo(u.location))).ToList();
		while (ready.Count > 0) {
			MapUnit unit = ready[0];
			if (siege ? !Enemy(player, target.cityAtTile?.owner) : !target.UnitsVisibleTo(player).Any(u => Enemy(player, u.owner))) {
				break;
			}
			// A defender can survive, retreat, or promote. Recheck the balance
			// after every fight. Extra attacks do not multiply a tank's HP.
			if (!CanPressAttack(player, target, unit, ready.Sum(AttackOrders), ready.Sum(Attack))) {
				foreach (var reserve in ready) {
					Fortify(reserve);
				}
				break;
			}
			ready.RemoveAt(0);
			float before = unit.movementPoints.remaining;
			bool survived = await unit.Move(unit.location.DirectionTo(target));
			if (siege && target.cityAtTile?.owner == player) {
				// Don't leave the (often wounded) victor alone until next
				// turn. Only use fresh members of this assault, never escorts.
				int reinforcements = target.neighbors.Values.Any(t => player.tileKnowledge.isActiveTile(t)
					&& t.unitsOnTile.Any(u => VisibleThreat(player, u))) ? 2 : 1;
				foreach (var reserve in ready.OrderByDescending(u => u.DefensiveValue(null))
					.ThenBy(Attack).Take(reinforcements)) {
					if (reserve.CanEnterPeacefully(target)) {
						await reserve.Move(reserve.location.DirectionTo(target));
						Fortify(reserve);
					}
				}
				break;
			}
			// Give fresh troops priority and never retry a blocked order.
			if (survived && unit.unitType.blitz && unit.movementPoints.remaining < before && ReadyToAttack(unit, target)) {
				ready.Add(unit);
			}
		}
	}
}
