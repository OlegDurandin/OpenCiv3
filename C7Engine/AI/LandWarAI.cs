using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.AI.UnitAI;
using C7Engine.Pathing;
using C7GameData;
using static C7GameData.PlayerRelationship;
using ResistanceRules = C7Engine.Resistance;

namespace C7Engine.AI;

// A one-turn plan. Rebuild it after diplomacy each turn so a peace treaty,
// a lost city or a newly spotted stack changes orders immediately.
internal sealed partial class LandWarAI {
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

	internal static bool CanMobilize(MapUnit u) => u.flagOrigin == null && u.IsLandUnit() && !u.IsLoaded()
			&& !u.unitType.isKing && !u.unitType.isLeader && !u.unitType.isSettler && !u.unitType.isWorker
			&& !u.IsMissile() && u.currentAI is (null or DefenderAI or CombatAI or ExplorerAI)
			&& !VictoryLocationAI.ShouldHold(u, u.owner) && !FortificationAI.ShouldHold(u, u.owner);

	private LandWarAI(Player player) {
		this.player = player;
		var free = player.units.Where(CanMobilize).ToList();
		guns = free.Where(u => IsArtillery(u.unitType)).ToList();
		troops = free.Where(u => u.CanDefendOnLand() && !IsArtillery(u.unitType)).ToList();
		threats = player.tileKnowledge.activeTiles.SelectMany(t => t.unitsOnTile).Where(u => VisibleThreat(player, u)).ToList();
	}

	internal static async Task<HashSet<MapUnit>> Execute(Player player) {
		if (player.isHuman || player.isBarbarians) return new();
		bool war = IsInAnyWar(player, EngineStorage.gameData.players);
		if (!war && !player.cities.Any(c => c.ResisterCount() > 0)) return new();
		var plan = new LandWarAI(player);
		if (war) await plan.RecoverWounded();
		await plan.DefendCities(war);
		if (!war) return plan.assigned;
		await plan.SecureLocations();
		await plan.AdvanceBattery();
		await plan.WithdrawIsolatedTroops();
		plan.Intercept();
		await plan.Consolidate();
		await plan.Advance();
		await plan.FireArtillery();
		await plan.CoverArtillery();
		await AirAI.SupportAssaults(player, plan.assigned, plan.assaults
			.Where(a => a.group.Any(u => ReadyToAttack(u, a.target))).Select(a => a.target));
		foreach (var (target, group) in plan.assaults) {
			await Assault(player, target, group);
			if (player.tileKnowledge.isActiveTile(target) && Enemy(player, target.cityAtTile?.owner))
				await plan.CoverSiege(target, group);
		}
		await plan.ReinforceHarvests();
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
		unit.Combatant(null, CombatRole.Attack).BaseCombatStrength(CombatRole.Attack) * unit.CombatHitPoints();

	// Let a healthy regular garrison release a field army for the offensive.
	// When threatened, keep the best available defender regardless of role.
	internal static IOrderedEnumerable<MapUnit> GuardOrder(IEnumerable<MapUnit> guards, bool threatened) =>
		guards.OrderBy(u => !threatened && (u.IsArmy() || Wounded(u)))
			.ThenByDescending(u => u.DefensiveValue(null)).ThenBy(Attack);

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

	// The same troops can defend the city and quell resistance. Limit
	// occupation duty so one large conquest cannot drain the entire front.
	private static int OccupationDemand(City city) {
		int rate = ResistanceRules.ResidentsPerUnit(city.owner, EngineStorage.gameData);
		return rate == 0 ? 0 : Math.Min(4, (city.ResisterCount() + rate - 1) / rate);
	}

	// Do not abandon a siege, escort or garrison. Pull a lone field
	// unit back only when multiple visible attackers can overwhelm it.
	private async Task WithdrawIsolatedTroops() {
		if (threats.Count < 2) return;
		foreach (var unit in troops.Where(Available).ToList()) {
			var from = unit.location;
			if (from.HasCity() || from.unitsOnTile.Any(u => u != unit && u.owner == player && !u.IsLoaded())
					|| from.neighbors.Values.Any(t => player.tileKnowledge.isActiveTile(t)
						&& (Enemy(player, t.cityAtTile?.owner) || t.unitsOnTile.Any(u => u.owner == player && !u.IsLoaded() && u.CanDefendOnLand()))))
				continue;
			var attackers = threats.Where(u => !u.location.HasCity() && u.location.DistanceTo(from) == 1
				&& !u.unitType.immobile && !from.IsImpassableTo(u.unitType)).ToList();
			if (attackers.Count < 2 || attackers.Sum(Attack) <= 2 * unit.DefensiveValue(null)) continue;
			if (RetreatRoute(unit) is not TilePath route) continue;
			await March(unit, route);
			if (unit.location != from) Hold(unit);
		}
	}

	private IEnumerable<(MapUnit unit, TilePath path)> Reserves(Tile city, bool urgent) {
		var options = troops.Where(Available).Where(u => u.location.continent == city.continent
				&& u.location.DistanceTo(city) <= ReinforcementRadius)
			.OrderBy(u => u.location.DistanceTo(city)).ThenByDescending(u => u.DefensiveValue(null)).ThenBy(Attack)
			.Select(u => (unit: u, path: PathingAlgorithmChooser.GetAlgorithm(u).PathFrom(u.location, city, u)))
			.Where(pair => pair.path.PathLength() > 0);
		// Avoid planning every reserve's route for routine garrison duty.
		if (!urgent) return options;
		return options.OrderBy(pair => pair.path.PathCost(player, pair.unit.location,
			pair.unit.MaxMovementPoints(), pair.unit.movementPoints.remaining, pair.unit));
	}

	private async Task DefendCities(bool war) {
		var needs = new List<(Tile city, int defenders, int occupation, bool threatened, bool capital)>();
		foreach (City city in player.cities) {
			Tile home = city.location;
			// A settlement with no matching map entry cannot receive reinforcements.
			if (home.cityAtTile != city || city.owner != player) continue;
			var nearby = threats.Where(u => u.location.continent == home.continent
				&& u.location.DistanceTo(home) <= Math.Clamp(u.MaxMovementPoints(), 2, 4)).ToList();
			var guards = GuardOrder(home.unitsOnTile.Where(troops.Contains),
				nearby.Count > 0 || city.ResisterCount() > 0 || city.isInCivilDisorder).ToList();
			double defense = guards.FirstOrDefault()?.DefensiveValue(null) ?? 0;
			int desired = 1 + Math.Min(4, nearby.Count + (nearby.Sum(Attack) > 2 * defense ? 1 : 0));
			int occupation = OccupationDemand(city);
			// Even after the last resister returns, losing police can force
			// farmers to become entertainers before the next harvest.
			var game = EngineStorage.gameData;
			if (war && city.RecentlyConquered(game) && city.residents.Count > 1
					&& city.foodStored + city.FoodGrowthPerTurn() < city.FoodPerCitizen)
				occupation = Math.Max(occupation, city.PoliceNeededForOrder(game));
			// Count units already committed to other jobs in the city, then
			// reserve the strongest defenders before drawing on other towns.
			if (occupation > 0) occupation -= ResistanceRules.QuellingUnits(city)
				- guards.Sum(ResistanceRules.QuellingStrength);
			foreach (var guard in guards) {
				if (desired <= 0 && !assigned.Contains(guard)
					&& (occupation <= 0 || ResistanceRules.QuellingStrength(guard) == 0)) continue;
				Hold(guard);
				desired--;
				if (occupation > 0) occupation -= ResistanceRules.QuellingStrength(guard);
			}
			// A conventional garrison alone cannot turn back bombers.
			if (war && guards.Any(u => u.unitType.airDefense > 0) && ModernizationAI.AirThreat(player, home) > 0) {
				var flak = guards.MaxBy(u => u.unitType.airDefense);
				if (!assigned.Contains(flak)) Hold(flak);
			}
			if (occupation > 0 || (war && desired > 0))
				needs.Add((home, desired, occupation, nearby.Count > 0, city.IsCapital()));
		}

		foreach (var need in needs.OrderByDescending(n => n.threatened)
			.ThenByDescending(n => n.threatened && n.capital)
			.ThenByDescending(n => ScenarioAI.ScoresForHolding(n.city)).ThenByDescending(n => n.defenders)
			.ThenByDescending(n => n.occupation)) {
			var (city, defense, occupation, _, _) = need;
			foreach (var (unit, path) in Reserves(city, need.threatened)) {
				int relief = occupation > 0 ? ResistanceRules.QuellingStrength(unit) : 0;
				if (defense <= 0 && relief == 0) continue;
				Tile start = unit.location;
				await March(unit, path);
				if (unit.location == start) continue;
				Hold(unit);
				occupation -= relief;
				if (--defense <= 0 && occupation <= 0) break;
			}
		}
	}

	// Only use troops left over after military orders. Never pull defenders
	// from another city or send a partial detachment that will arrive late.
	private async Task ReinforceHarvests() {
		var game = EngineStorage.gameData;
		foreach (var town in player.cities.ToList()) {
			if (town.location.cityAtTile != town || town.owner != player || !town.RecentlyConquered(game)
					|| town.lastConquestTurn == game.turn)
				continue;
			int present = ResistanceRules.PoliceUnits(town);
			if (present == 0 || present >= player.government.militaryPoliceLimit) continue;
			int police = CityTileAssignmentAI.PoliceForHarvest(town, game);
			int missing = police - present;
			if (missing <= 0) continue;
			var reinforcements = new List<(MapUnit unit, TilePath path)>();
			foreach (var (unit, path) in Reserves(town.location, urgent: false)) {
				int strength = ResistanceRules.PoliceStrength(unit);
				if (unit.location.HasCity() || strength == 0 || path.PathCost(player, unit.location, unit.MaxMovementPoints(),
						unit.movementPoints.remaining, unit) != 1) continue;
				reinforcements.Add((unit, path));
				missing -= strength;
				if (missing <= 0) break;
			}
			if (missing > 0) continue;
			foreach (var (unit, path) in reinforcements) {
				await March(unit, path);
				if (unit.location != town.location) break;
				Hold(unit);
			}
			if (ResistanceRules.PoliceUnits(town) < police) continue;
			foreach (var guard in troops.Where(u => u.location == town.location && Available(u)
					&& ResistanceRules.PoliceStrength(u) > 0))
				Hold(guard);
			game.scenarioTrace?.Invoke(player, "harvest-police");
		}
	}

	// Compare the next harvest with and without one visible raider.
	// A field matters only if it can close a gap the city cannot cover.
	internal static bool FreesFood(Player player, Tile target) {
		if (target.OwningPlayer() != player || !player.tileKnowledge.isActiveTile(target)
				|| target.personWorkingTile != null) return false;
		var game = EngineStorage.gameData;
		foreach (var city in player.cities) {
			if (!city.RecentlyConquered(game) || city.residents.Count <= 1 || city.isInCivilDisorder
					|| !city.GetWorkableTiles(includeOccupied: true).Contains(target)) continue;
			int workers = city.residents.Count - city.ResisterCount() + CityTileAssignmentAI.PotentialReturns(city, game);
			if (workers == 0) continue;
			var limit = CityTileAssignmentAI.HarvestLimit(city, workers);
			int gap = limit.deficit - city.foodStored;
			if (gap > 0 && target.FoodYield(city).yield - limit.displaced >= gap) return true;
		}
		return false;
	}

	// Give reserves first refusal on visible raiders before distant cities
	// claim them. Use the same bombardment and strength checks as for a siege.
	private void Intercept() {
		// Leave the landing party together for Advance and Assault rather
		// than chasing field units away from the expedition's objective.
		Tile siege = player.campaign is { Launched: true, Overseas: true, FirstLandingTurn: not null } plan
			? EngineStorage.gameData.GetPlayer(plan.Enemy)?.cities.Find(c => c.id == plan.Objective)?.location : null;
		// Do not divert the joint column to a field skirmish just
		// outside the objective. Home territory still takes priority.
		if (siege == null && player.campaign is { Launched: true, Overseas: false } land
				&& EngineStorage.gameData.GetPlayer(land.Enemy) is Player enemy
				&& enemy.cities.Find(c => c.id == land.Objective) is City goal
				&& JointObjective(player, goal))
			siege = goal.location;
		var raids = threats.Where(u => !u.location.HasCity()).GroupBy(u => u.location)
			.Select(g => (group: g, relief: FreesFood(player, g.Key)))
			.OrderByDescending(r => r.group.Key.neighbors.Values.Any(t => t.cityAtTile?.owner == player))
			.ThenByDescending(r => r.group.Key.OwningPlayer() == player)
			.ThenByDescending(r => r.relief).ThenByDescending(r => r.group.Sum(Attack))
			.ThenBy(r => r.group.Key.XCoordinate).ThenBy(r => r.group.Key.YCoordinate);
		foreach (var (raid, relief) in raids) {
			Tile target = raid.Key;
			if (assaults.Any(a => a.target == target)) continue;
			if (target.OwningPlayer() is Player owner && Trespass.WouldTrespass(player, owner)) {
				continue;
			}
			var candidates = troops.Where(Available).Where(u => u.location.DistanceTo(target) == 1
				&& (siege == null || u.location.DistanceTo(siege) > 1 || target.OwningPlayer() == player)
				&& u.CanAttack() && u.CanAttackThisTurn() && u.CanEnter(target))
				.OrderByDescending(Attack).ThenBy(u => target.HasRiverCrossing(target.DirectionTo(u.location))).ToList();
			// A fortified field stack outside our territory should not pin
			// down a column that can break through into a neighboring city.
			if (candidates.Count > 0 && target.OwningPlayer() != player
				&& !target.neighbors.Values.Any(t => t.cityAtTile?.owner == player)
				&& !CanPressAttack(player, target, candidates[0], candidates.Count, candidates.Sum(Attack))
				&& candidates.Any(u => u.location.neighbors.Values.Any(t => player.tileKnowledge.isActiveTile(t)
					&& Enemy(player, t.cityAtTile?.owner) && u.CanEnter(t)
					&& CanPressAttack(player, t, u, AttackOrders(u), Attack(u))))) {
				continue;
			}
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
				if (relief) EngineStorage.gameData.scenarioTrace?.Invoke(player, "field-relief");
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
		if (!gun.CanBombardTile(tile, out var kind)) return false;
		if (kind == MapUnit.BombardTarget.Unit)
			return Enemy(player, tile.FindTopDefenderForBombard(gun).owner);
		// A redlined garrison can still benefit from walls. Stop when
		// they fall instead of shelling civilians ahead of our assault.
		return tile.HasCity() && tile.unitsOnTile.Any(u => u.owner == tile.cityAtTile.owner
			&& u.IsVisibleTo(player) && u.IsCombatUnit() && !u.IsLoaded())
			&& gun.BombardFortification(tile.cityAtTile) != null;
	}

	private async Task FireArtillery() {
		foreach (var gun in guns.Where(g => !assigned.Contains(g) && g.movementPoints.canMove && g.CanAttackThisTurn())) {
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

	// Prefer reaching infantry this turn over marching with a new escort.
	private async Task FollowInfantry(MapUnit gun) {
		Tile staging = null;
		foreach (var (city, group) in assaults) {
			if (!city.HasCity()) {
				continue;
			}
			int distance = gun.location.DistanceTo(city);
			var positions = group.Where(u => u.CombatHitPoints() > 0).Select(u => u.location).Distinct()
				.Where(t => t.DistanceTo(city) < distance && t.DistanceTo(gun.location) <= ReinforcementRadius)
				.OrderByDescending(t => t.DistanceTo(city) <= gun.unitType.bombardRange)
				.ThenBy(t => t.DistanceTo(gun.location)).Take(3);
			foreach (Tile cover in positions) {
				TilePath path = PathingAlgorithmChooser.GetAlgorithm(gun).PathFrom(gun.location, cover, gun);
				if (path.PathLength() <= 0) continue;
				if (path.PathCost(player, gun.location, gun.MaxMovementPoints(), gun.movementPoints.remaining, gun) != 1) {
					if (staging == null && cover.DistanceTo(city) == 1 && player.tileKnowledge.isActiveTile(city)
							&& Enemy(player, city.cityAtTile.owner) && path.PeekNext().DistanceTo(city) < distance)
						staging = path.PeekNext();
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
		if (staging != null) await EscortBattery(gun, staging);
	}

	// Infantry can outpace a battery on unroaded terrain. Take one step
	// along its route only after a spare defender secures the next tile.
	private async Task EscortBattery(MapUnit gun, Tile next) {
		var from = gun.location;
		if (from.HasCity() || from.unitsOnTile.Any(u => u != gun && u.owner == player && !u.CanDefendOnLand())
				|| !player.tileKnowledge.isActiveTile(next) || !next.IsLand() || next.HasCity()
				|| next.HasGoodyHut() || next.HasBarbarianCamp() || Exposed(next)
				|| (next.OwningPlayer() is Player owner && Trespass.WouldTrespass(player, owner))
				|| !MayOccupy(gun, next))
			return;

		var escort = from.unitsOnTile.Where(u => troops.Contains(u) && Available(u) && !Wounded(u)
				&& u.unitType.defense > u.unitType.attack && MayOccupy(u, next))
			.MaxBy(u => u.DefensiveValue(null));
		if (escort == null) return;

		var direction = from.DirectionTo(next);
		if (!await escort.Move(direction) || escort.location != next) return;
		Hold(escort);
		if (escort.CombatHitPoints() <= 0 || !MayOccupy(gun, next)) return;
		Assign(gun);
		await gun.Move(direction);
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

	private static int AttackOrders(MapUnit unit) => AttackOrders(unit, unit.movementPoints);

	private static int AttackOrders(MapUnit unit, MovementPoints moves) {
		if (!unit.unitType.blitz) {
			return 1;
		}
		// Each fight against a stacked defender costs one movement point.
		// A fractional point left after an approach by road still allows combat.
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
		bool attacked = false;
		while (ready.Count > 0) {
			if (siege ? !Enemy(player, target.cityAtTile?.owner) : !target.UnitsVisibleTo(player).Any(u => Enemy(player, u.owner))) {
				break;
			}
			// A defender can survive, retreat, or promote. Recheck the balance
			// after every fight. Extra attacks do not multiply a tank's HP.
			int orders = ready.Sum(AttackOrders);
			double strength = ready.Sum(Attack);
			// Keep the column check, then compare the actual matchups.
			// A river, defensive fire or a changed defender can change the
			// best opening even when raw attack values have not changed.
			var eligible = ready.Where(u => CanPressAttack(player, target, u, orders, strength));
			var unit = siege && ready.Count > 1
				? eligible.MaxBy(u => u.PreviewAttack(target)?.WinChance ?? 0)
				: eligible.FirstOrDefault();
			if (unit == null && siege && !attacked && JointObjective(player, target.cityAtTile)) {
				unit = SupportAssault(player, target, ready);
				if (unit != null)
					EngineStorage.gameData.scenarioTrace?.Invoke(player, $"joint-strike/{target.cityAtTile.name}");
			}
			if (unit == null && siege && !attacked && ready.Count >= 2
					&& player.campaign is { Overseas: true, FirstLandingTurn: int landed }
					&& EngineStorage.gameData.turn - landed >= 5 && Committed(player, target.cityAtTile)
					&& ScenarioAI.RelicObjective(player, target)) {
				// Reinforcements may be a round trip away. Keep a reserve,
				// but take one favorable fight and reassess the garrison.
				unit = ready.FirstOrDefault(u => u.PreviewAttack(target)?.WinChance >= 0.65);
				EngineStorage.gameData.scenarioTrace?.Invoke(player,
					$"siege-balance/{target.cityAtTile.name}/{ready.Count}/{AssessDefense(player, target, null).count}/{ready.Max(u => u.PreviewAttack(target)?.WinChance):F2}");
			}
			if (unit == null) {
				if (siege && !attacked) await Surround(player, target, ready);
				foreach (var reserve in ready.Where(u => u.CombatHitPoints() > 0)) {
					Fortify(reserve);
				}
				break;
			}
			ready.Remove(unit);
			if (siege && !attacked)
				EngineStorage.gameData.scenarioTrace?.Invoke(player, $"siege-attack/{target.cityAtTile.name}");
			attacked = true;
			float before = unit.movementPoints.remaining;
			bool survived = await unit.Move(unit.location.DirectionTo(target));
			if (siege && target.cityAtTile?.owner == player) {
				// Don't leave the (often wounded) victor alone until next
				// turn. Only use fresh members of this assault, never escorts.
				int reinforcements = target.neighbors.Values.Any(t => player.tileKnowledge.isActiveTile(t)
					&& t.unitsOnTile.Any(u => VisibleThreat(player, u))) ? 2 : 1;
				int occupation = OccupationDemand(target.cityAtTile);
				foreach (var reserve in ready.OrderByDescending(u => u.DefensiveValue(null)).ThenBy(Attack)) {
					if (reinforcements <= 0 && ResistanceRules.QuellingUnits(target.cityAtTile) >= occupation) break;
					if (reserve.CanEnterPeacefully(target)) {
						await reserve.Move(reserve.location.DirectionTo(target));
						if (reserve.location == target) {
							Fortify(reserve);
							reinforcements--;
						}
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
