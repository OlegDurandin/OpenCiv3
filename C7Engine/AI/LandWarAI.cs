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
	private const int OffensiveRadius = 12;
	private const int ReinforcementRadius = 6;
	private const int MaxGroupSize = 8;
	private readonly Player player;
	private readonly List<(Tile target, List<MapUnit> group)> assaults = new();
	private readonly List<MapUnit> troops;
	private readonly List<MapUnit> guns;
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
	}

	internal static async Task<HashSet<MapUnit>> Execute(Player player) {
		if (player.isHuman || player.isBarbarians || !IsInAnyWar(player, EngineStorage.gameData.players)) {
			return new();
		}
		var plan = new LandWarAI(player);
		await plan.DefendCities();
		await plan.Advance();
		await plan.FireArtillery();
		foreach (var (target, group) in plan.assaults) {
			await plan.Assault(target, group);
		}
		return plan.assigned;
	}

	private void Assign(MapUnit unit) => PlayerAI.AssignForTurn(unit, assigned);

	private bool Available(MapUnit unit) => !assigned.Contains(unit) && !unit.unitType.immobile
		&& unit.movementPoints.canMove && unit.CombatHitPoints() > 0;

	private bool Enemy(Player other) => other != null && !other.isBarbarians && AtWar(player, other);

	internal static double Attack(MapUnit unit) =>
		unit.Combatant(null, CombatRole.Attack).unitType.attack * unit.CombatHitPoints();

	private async Task DefendCities() {
		var threats = player.tileKnowledge.activeTiles.SelectMany(t => t.unitsOnTile)
			.Where(u => Enemy(u.owner) && u.IsLandUnit() && !u.IsLoaded() && u.CanAttack() && u.IsVisibleTo(player))
			.ToList();
		var needs = new List<(Tile city, int missing)>();
		foreach (City city in player.cities) {
			Tile home = city.location;
			int enemies = threats.Count(u => u.location.continent == home.continent && u.location.DistanceTo(home) <= 2);
			int desired = 1 + Math.Min(4, enemies);
			int reserved = 0;
			// Reserve local guards everywhere before drawing on another city's surplus.
			foreach (var guard in home.unitsOnTile.Where(troops.Contains)
				.OrderByDescending(u => u.DefensiveValue(null)).ThenBy(Attack).Take(desired)) {
				Assign(guard);
				if (!guard.isFortified && guard.movementPoints.canMove) {
					guard.Fortify();
				}
				++reserved;
			}
			if (desired > reserved) {
				needs.Add((home, desired - reserved));
			}
		}

		foreach (var (city, missing) in needs.OrderByDescending(n => n.missing)) {
			int sent = 0;
			foreach (var unit in troops.Where(Available).Where(u => u.location.DistanceTo(city) <= ReinforcementRadius)
				.OrderBy(u => u.location.DistanceTo(city)).ThenByDescending(u => u.unitType.defense)) {
				TilePath path = PathingAlgorithmChooser.GetAlgorithm(unit).PathFrom(unit.location, city, unit);
				if (path.PathLength() <= 0) {
					continue;
				}
				Assign(unit);
				await March(unit, path);
				if (++sent == missing) {
					break;
				}
			}
		}
	}

	internal static double Resistance(Player player, Tile target, MapUnit attacker) {
		if (!player.tileKnowledge.isActiveTile(target)) {
			return 6; // Assume one healthy early defender until we see the city.
		}
		return target.UnitsVisibleTo(player).Where(u => AtWar(player, u.owner) && !u.IsLoaded() && u.CanDefendOnLand())
			.Sum(u => u.DefensiveValue(attacker));
	}

	private async Task Advance() {
		var attackers = troops.Where(Available).Where(u => u.CanAttack()
			&& (u.IsArmy() || u.unitType.attack >= u.unitType.defense)).ToList();
		if (attackers.Count == 0) {
			return;
		}
		// Prefer a nearby weak city. Limit long path searches and leave distant
		// units available for field combat and other fronts.
		var targets = player.tileKnowledge.knownTiles.Where(t => Enemy(t.cityAtTile?.owner))
			.Select(t => (tile: t, distance: attackers.Min(u => u.location.DistanceTo(t))))
			.Where(t => t.distance <= OffensiveRadius)
			.OrderBy(t => t.distance + Resistance(player, t.tile, null) / 6)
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
		if (!player.tileKnowledge.isActiveTile(tile) || (tile.HasCity() && !Enemy(tile.cityAtTile.owner))) {
			return false;
		}
		return gun.CanBombardTile(tile, out var kind) && kind == MapUnit.BombardTarget.Unit
			&& Enemy(tile.FindTopDefenderForBombard(gun).owner);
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

	private async Task Assault(Tile target, List<MapUnit> group) {
		var ready = group.Where(u => u.CombatHitPoints() > 0 && u.movementPoints.canMove && u.CanAttackThisTurn()
			&& u.location.DistanceTo(target) == 1 && u.CanEnter(target)).OrderByDescending(Attack).ToList();
		if (ready.Count == 0 || !player.tileKnowledge.isActiveTile(target)
			|| ready.Sum(Attack) < Resistance(player, target, ready[0])) {
			return;
		}
		foreach (var unit in ready) {
			if (!Enemy(target.cityAtTile?.owner)) {
				break;
			}
			await unit.Move(unit.location.DirectionTo(target));
		}
	}
}
