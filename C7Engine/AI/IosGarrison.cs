using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine.AI.UnitAI;
using C7Engine.Pathing;
using C7GameData;

namespace C7Engine.AI;

internal static class IosGarrison {
	private static bool Regular(UnitPrototype type) =>
		type.IsLandUnit() && type.defense > 0 && !type.isKing && !type.isLeader
		&& !type.isWorker && !type.isSettler && !type.isArmy && !type.immobile
		&& type.bombard == 0 && type.capacity == 0 && type.airDefense == 0;

	private static bool Guard(MapUnit unit, Player player) =>
		unit.owner == player && !unit.IsLoaded() && unit.CanDefendOnLand();

	private static bool AtRisk(City city) => city.ResisterCount() > 0 || city.isInCivilDisorder
		|| city.location.GetTilesWithinRankDistance(2).Any(t => Tile.IsTileValid(t)
			&& t.unitsOnTile.Count > 0 && city.owner.tileKnowledge.isActiveTile(t)
			&& t.unitsOnTile.Any(u => u.owner != city.owner && u.CanAttack() && u.IsVisibleTo(city.owner)));

	// At peace the normal defense planner leaves fortified units asleep.
	// Assign one reserve to each empty town after campaign and naval orders.
	internal static void Reinforce(Player player, HashSet<MapUnit> assigned) {
		if (player.isHuman || player.isBarbarians || player.cities.Count < 2
				|| PlayerRelationship.IsInAnyWar(player, EngineStorage.gameData.players))
			return;
		var vacant = player.cities.Where(c => !c.location.unitsOnTile.Any(u => Guard(u, player))).ToList();
		if (vacant.Count == 0) return;
		var inbound = player.units.Where(u => u.currentAI is DefenderAI && Guard(u, player))
			.Select(u => ((DefenderAI)u.currentAI).data.destination).ToHashSet();
		var sources = player.cities.Where(c => c.id != player.campaign?.Muster
			&& c.location.unitsOnTile.Any(u => u.owner == player && u.isFortified)
			&& !c.location.unitsOnTile.Any(u => u.owner == player && u.unitType.isSettler)
			&& !AtRisk(c)).ToList();
		foreach (var target in vacant.Where(c => !inbound.Contains(c.location))) {
			foreach (var source in sources.Where(c => c.location.continent == target.location.continent
					&& c.location.DistanceTo(target.location) <= 8)
					.OrderBy(c => c.location.DistanceTo(target.location))) {
				var guards = source.location.unitsOnTile.Where(u => Guard(u, player) && u.isFortified
					&& u.currentAI == null && !assigned.Contains(u) && !u.unitType.isKing).ToList();
				if (guards.Count <= 2) continue;
				var best = guards.MaxBy(u => u.DefensiveValue(null));
				bool sparePolice = guards.Count(u => u.unitType.attack > 0) > player.government.militaryPoliceLimit;
				var spare = guards.Where(u => u != best && Regular(u.unitType) && LandWarAI.CanMobilize(u)
						&& u.movementPoints.canMove && u.hitPointsRemaining == u.maxHitPoints
						&& (u.unitType.attack == 0 || sparePolice))
					.MinBy(u => u.unitType.shieldCost);
				if (spare == null) continue;
				var path = PathingAlgorithmChooser.GetAlgorithm(spare, rally: true)
					.PathFrom(source.location, target.location, spare);
				if (path.PathLength() <= 0) continue;
				spare.Wake();
				spare.currentAI = new DefenderAI(new() {
					destination = target.location,
					pathToDestination = new TilePath(target.location, path.path) { PeacefulOnly = true }
				});
				break;
			}
		}
	}

	// Only discourage another copy of a unit already matched by the local
	// garrison. Keep upgrades, specialized troops and new fronts competitive.
	internal static bool Redundant(City city, UnitPrototype type) {
		var player = city.owner;
		if (player.isHuman || player.isBarbarians || player.campaign != null || !Regular(type)
				|| (type.startsGoldenAge && !player.HasHadGA) || AtRisk(city)) return false;
		var guards = city.location.unitsOnTile.Where(u => Guard(u, player) && !u.unitType.isKing
			&& u.currentAI is null or DefenderAI).ToList();
		if (guards.Count < Math.Max(2, player.government.militaryPoliceLimit)
				|| !guards.Any(u => u.unitType.defense >= type.defense && u.unitType.attack >= type.attack
					&& u.unitType.movement >= type.movement))
			return false;
		int continent = city.location.continent;
		int troops = player.units.Count(u => u.location.continent == continent && Guard(u, player) && Regular(u.unitType));
		int orders = player.cities.Count(c => c != city && c.location.continent == continent
			&& c.itemBeingProduced is UnitPrototype p && Regular(p));
		int towns = player.cities.Count(c => c.location.continent == continent);
		return troops + orders >= 3 * towns;
	}
}
