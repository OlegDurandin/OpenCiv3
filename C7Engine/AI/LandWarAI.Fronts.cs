using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.Pathing;
using C7GameData;

namespace C7Engine.AI;

internal sealed partial class LandWarAI {
	private record Approach(MapUnit Unit, TilePath Path, int Turn, int Orders, int FullOrders);
	private record Front(Tile City, List<Approach> Routes, int Turn, int Defenders, double Strength, bool CanBreak);

	// Forecast the first attack, not just entry into the last staging
	// tile. A tank arriving with a fraction of a move has only one shot.
	private Approach PlanApproach(MapUnit unit, Tile city) {
		Tile from = unit.location;
		TilePath path;
		if (from.DistanceTo(city) == 1) {
			if (!unit.CanEnter(city)) return null;
			path = new TilePath(city, new([city]));
		} else {
			var search = PathingAlgorithmChooser.Choose(unit, rally: false, useLandSearch: true,
				knownOnly: true, scoutAssault: true);
			path = search.PathFrom(from, city, unit);
			if (path.PathLength() <= 0) return null;
			if (path.PathLength() == 2 && player.tileKnowledge.isActiveTile(city))
				path = ChooseApproach(unit, city, path);
		}
		var moves = unit.movementPoints;
		int turn = 1;
		foreach (var step in path.path) {
			if (step == city) break;
			moves.onUnitMove(TilePath.GetMovementCost(unit, from, from.DirectionTo(step), step));
			if (!moves.canMove) {
				turn++;
				moves.reset(unit.MaxMovementPoints());
			}
			from = step;
		}
		if (turn == 1 && !unit.CanAttackThisTurn()) {
			turn++;
			moves.reset(unit.MaxMovementPoints());
		}
		int orders = AttackOrders(unit, moves);
		moves.reset(unit.MaxMovementPoints());
		return new(unit, path, turn, orders, AttackOrders(unit, moves));
	}

	// Count each unit's HP once. A blitz unit can wait for a fresh turn
	// to regain attacks spent on the approach, even without reinforcements.
	private static Front EstimateFront(Tile city, List<Approach> routes, int defenders, double strength) {
		var turns = routes.Select(r => r.Turn)
			.Concat(routes.Where(r => r.FullOrders > r.Orders).Select(r => r.Turn + 1)).Distinct().Order();
		foreach (int turn in turns) {
			var wave = routes.Where(r => r.Turn <= turn).OrderByDescending(r => Attack(r.Unit))
				.Take(MaxGroupSize).ToList();
			if (wave.Sum(r => r.Turn == turn ? r.Orders : r.FullOrders) < Math.Min(defenders, MaxGroupSize)
					|| wave.Sum(r => Attack(r.Unit)) < strength) continue;
			// Keep the units that make the forecast possible inside the
			// group limit, preserving arrival order among them.
			var column = routes.Count > MaxGroupSize ? routes.OrderByDescending(wave.Contains).ToList() : routes;
			return new(city, column, turn, defenders, strength, true);
		}
		return new(city, routes, routes[0].Turn, defenders, strength, false);
	}

	private IEnumerable<Front> ScoutFronts(List<MapUnit> attackers) {
		foreach (Tile city in player.tileKnowledge.knownTiles.Where(t => Enemy(player, t.cityAtTile?.owner))) {
			// Extend only a launched land expedition. Troops waiting at a
			// naval muster must remain available for boarding.
			int radius = OffensiveRadius;
			if (player.campaign is { Launched: true, Overseas: false } plan
					&& plan.Objective == city.cityAtTile.id && plan.Enemy == city.cityAtTile.owner.id
					&& (ScenarioAI.RelicObjective(player, city) || ScenarioAI.ScoresForHolding(city))
					&& player.cities.Find(c => c.id == plan.Muster) is City muster)
				radius = Math.Max(radius, muster.location.DistanceTo(city) + 2);
			// Bound route searches per front and reuse the same paths when
			// issuing orders. An impassable route contributes no strength.
			var routes = attackers.Where(u => u.location.continent == city.continent
					&& u.location.DistanceTo(city) <= radius)
				.OrderBy(u => u.location.DistanceTo(city)).ThenByDescending(Attack)
				.Take(12).Select(u => PlanApproach(u, city)).OfType<Approach>()
				.OrderBy(r => r.Turn).ThenByDescending(r => Attack(r.Unit)).ToList();
			if (routes.Count == 0) continue;
			var defense = AssessDefense(player, city, null);
			yield return EstimateFront(city, routes, defense.count, defense.strength);
		}
	}

	// City garrisons have first call. Reserve a nearby relief unit for a
	// threatened field position, or concentrate a column on a visible enemy
	// post. Ordinary unopposed exploration stays with VictoryLocationAI.
	private async Task SecureLocations() {
		var game = EngineStorage.gameData;
		if (!VictoryPoints.On(game) || game.rules.VictoryLocationPoints <= 0) return;
		var posts = player.tileKnowledge.activeTiles.Where(t => t.IsLand() && !t.HasCity()
				&& VictoryPoints.IsLocation(t))
			.OrderByDescending(t => VictoryPoints.Holder(t) == player)
			.ThenBy(t => t.XCoordinate).ThenBy(t => t.YCoordinate);
		foreach (var post in posts.ToList()) {
			if (post.OwningPlayer() is Player owner && Trespass.WouldTrespass(player, owner)) continue;
			var visible = post.UnitsVisibleTo(player).Where(u => !u.IsLoaded()).ToList();
			if (visible.Any(u => u.owner != player && !Enemy(player, u.owner))) continue;
			bool attack = visible.Any(u => Enemy(player, u.owner) && u.CanDefendOnLand());
			if (!attack) {
				if (!threats.Any(u => u.location.continent == post.continent && u.location.DistanceTo(post) <= 2)) continue;
				var guards = post.unitsOnTile.Where(u => u.owner == player && !u.IsLoaded()
					&& u.flagOrigin == null && u.CanDefendOnLand()).OrderByDescending(u => u.DefensiveValue(null)).Take(2).ToList();
				if (guards.Count == 0) continue;
				foreach (var guard in guards) Hold(guard);
				if (guards.Count == 2) continue;
			}

			var group = new List<MapUnit>();
			var candidates = troops.Where(u => Available(u) && !Wounded(u) && u.location != post
					&& u.location.continent == post.continent && u.location.DistanceTo(post) <= 4
					&& (!attack || u.CanAttack() && u.CanAttackThisTurn()) && u.CanEnter(post))
				.OrderBy(u => u.location.DistanceTo(post))
				.ThenByDescending(u => attack ? Attack(u) : u.DefensiveValue(null)).Take(6).ToList();
			foreach (var unit in candidates) {
				var path = PathingAlgorithmChooser.Choose(unit, rally: false, useLandSearch: true, knownOnly: true)
					.PathFrom(unit.location, post, unit);
				if (path?.PathLength() is not (> 0 and <= 6)) continue;
				var start = unit.location;
				await March(unit, path, attack ? post : null);
				if (unit.location == start && !(attack && start.DistanceTo(post) == 1)) continue;
				if (!attack) {
					Hold(unit);
					game.scenarioTrace?.Invoke(player, $"reinforce-post/{post.XCoordinate},{post.YCoordinate}");
					break;
				}
				Assign(unit);
				group.Add(unit);
				var defense = AssessDefense(player, post, null);
				if (group.Count >= 4 || (group.Count >= defense.count && group.Sum(Attack) >= 1.5 * defense.strength)) break;
			}
			if (group.Count > 0) {
				assaults.Add((post, group));
				game.scenarioTrace?.Invoke(player, $"attack-post/{post.XCoordinate},{post.YCoordinate}/{group.Count}");
			}
		}
	}

	private async Task Advance() {
		var attackers = troops.Where(Available).Where(u => u.CanAttack()
			&& (u.IsArmy() || u.unitType.attack >= u.unitType.defense)).ToList();
		if (attackers.Count == 0) return;

		var fronts = ScoutFronts(attackers)
			.OrderByDescending(f => f.City.cityAtTile.id == player.campaign?.Objective)
			.ThenByDescending(f => f.CanBreak)
			.ThenByDescending(f => ScenarioAI.RelicObjective(player, f.City))
			.ThenByDescending(f => ScenarioAI.ScoresForHolding(f.City))
			.ThenBy(f => f.Turn + f.Strength / 6 - (AlliedSiege(f.City) ? 2 : 0))
			.ThenBy(f => f.Routes.Min(r => r.Path.PathLength()))
			.ThenBy(f => f.City.XCoordinate).ThenBy(f => f.City.YCoordinate).ToList();

		for (int i = 0; i < fronts.Count; i++) {
			var front = fronts[i];
			var target = front.City;
			var group = new List<MapUnit>();
			foreach (var route in front.Routes) {
				MapUnit unit = route.Unit;
				if (!Available(unit)) continue;
				// Don't siphon off units from another front once the first
				// column has the orders and strength to win with a reserve.
				if (EnoughForSiege(front, group) && fronts.Skip(i + 1).Any(f =>
					f.Routes.Any(r => r.Unit == unit)))
					continue;
				if (route.Path.PathLength() == 1) {
					if (!unit.CanEnter(target)) continue;
				} else {
					// CoverArtillery cannot recall an escort after it marches.
					if (guns.Any(g => g.location == unit.location) && Exposed(unit.location)
						&& !unit.location.unitsOnTile.Any(u => u != unit && troops.Contains(u) && !Wounded(u))) {
						Hold(unit);
						continue;
					}
					var start = unit.location;
					await March(unit, route.Path, stopBefore: target);
					if (unit.location == start || unit.CombatHitPoints() <= 0) continue;
				}
				Assign(unit);
				group.Add(unit);
				if (group.Count == MaxGroupSize) break;
			}
			if (group.Count > 0) assaults.Add((target, group));
		}
	}

	private bool EnoughForSiege(Front front, List<MapUnit> group) {
		if (group.Count == 0) return false;
		if (front.Defenders == 0 && player.tileKnowledge.isActiveTile(front.City))
			return group.Count >= 2 || CityInteractions.IsDestroyedOnCapture(front.City.cityAtTile, player);
		// Moving units may have spent their movement. Allow one attack
		// next turn, but don't count their unused blitz attacks in advance.
		return group.Sum(u => Math.Max(1, AttackOrders(u))) > front.Defenders
			&& group.Sum(Attack) >= 1.5 * front.Strength;
	}
}
