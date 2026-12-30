using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine.AI.UnitAI;
using C7Engine.Pathing;
using C7GameData;

namespace C7Engine.AI;

internal static class GarrisonAI {
	internal static bool Regular(UnitPrototype type) =>
		type.IsLandUnit() && type.defense > 0 && !type.isKing && !type.isLeader
		&& !type.isWorker && !type.isSettler && !type.isArmy && !type.immobile
		&& type.bombard == 0 && type.capacity == 0 && type.airDefense == 0;

	internal static bool Guard(MapUnit unit, Player player) =>
		unit.owner == player && !unit.IsLoaded() && unit.CanDefendOnLand();

	internal static bool AtRisk(City city) => city.ResisterCount() > 0 || city.isInCivilDisorder
		|| city.location.GetTilesWithinRankDistance(2).Any(t => Tile.IsTileValid(t)
			&& t.unitsOnTile.Count > 0 && city.owner.tileKnowledge.isActiveTile(t)
			&& t.unitsOnTile.Any(u => u.owner != city.owner && u.CanAttack() && u.IsVisibleTo(city.owner)));

	// Under direct attack, prefer a defender ready for the next turn.
	// Keep queued orders, wonders, and population intact.
	internal static void ExpediteDefense(Player player, GameData game) {
		if (player.isHuman || player.isBarbarians || player.government.transitionType) return;
		bool Defender(UnitPrototype type) => type.IsLandUnit() && type.defense > 0 && type.populationCost == 0
			&& !type.isSettler && !type.isWorker && !type.isArmy && !type.isLeader && !type.isKing;
		int recruits = 0;
		foreach (var city in player.cities.OrderByDescending(c => c.IsCapital())) {
			if (city.isInCivilDisorder || city.ResisterCount() > 0 || city.Governor != GovernorFocus.Manual
					|| city.ProductionQueue.Count != 0 || city.location.unitsOnTile.Count(u => Guard(u, player)) > 1)
				continue;
			var invader = city.location.neighbors.Values.Where(t => player.tileKnowledge.isActiveTile(t))
				.SelectMany(t => t.UnitsVisibleTo(player)).FirstOrDefault(u => u.owner != player
					&& PlayerRelationship.AtWar(player, u.owner) && u.IsLandUnit() && !u.IsLoaded()
					&& u.CanAttack() && !u.unitType.immobile && !city.location.IsImpassableTo(u.unitType));
			if (invader == null) continue;
			if (city.itemBeingProduced is not UnitPrototype type || !Defender(type)) {
				// A worker or settler may have enough shields but too few
				// residents to leave town. Growth is resolved before production.
				bool blocked = city.itemBeingProduced is UnitPrototype { populationCost: > 0 } unit
					&& city.residents.Count <= unit.populationCost && city.TurnsUntilGrowth() != 1;
				bool slowBuilding = city.itemBeingProduced is Building b && !b.IsGreatWonder()
					&& !b.isSmallWonder && b.spaceshipPart == null && city.TurnsUntilProductionFinished() > 1;
				if ((blocked || slowBuilding) && city.shieldsStored > 0 && (city.IsCapital() || player.cities.Count <= 3)) {
					var immediate = city.ListProductionOptions(game).OfType<UnitPrototype>()
						.Where(u => Defender(u) && city.TurnsToProduce(u) == 1).MaxBy(u => u.defense);
					if (immediate != null) city.SetItemBeingProduced(immediate);
				}
				continue;
			}
			if (player.government.hurryingType != Government.HurryProductionType.PaidLabor
					|| city.TurnsUntilProductionFinished() <= 1 || !type.CanProduce(city, city.GetAccessibleResources(game))
					|| (!city.IsCapital() && player.cities.Count > 3
						&& player.CompareMilitaryStrengthTo(invader.owner) == Player.MilitaryStrength.StrongTo))
				continue;
			// Keep ten turns of deficit coverage and the next army payment.
			int cost = city.GetHurryProductionDetails().goldCost;
			int nextRecruits = recruits + (type.requiresSupport ? 1 : 0);
			int payroll = player.TotalUnitsAllowedUnitsAndSupportCostRaw(player.government, nextRecruits).Item3;
			// Do not spend the last army payment on a second guard. A
			// vacant town still gets priority over the contingency fund.
			long reserve = player.cities.Count == 2 && city.location.unitsOnTile.Any(u => Guard(u, player))
				? DomesticAI.ArmyReserve(player, game, payroll, nextRecruits) : payroll;
			long surplus = player.gold - reserve + 10L * Math.Min(0, player.CalculateGoldPerTurn());
			if (cost <= 0 || cost > surplus) continue;
			city.HurryProduction();
			recruits = nextRecruits;
		}
	}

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
				var candidates = guards.Where(u => u != best && Regular(u.unitType) && LandWarAI.CanMobilize(u)
						&& u.movementPoints.canMove && u.hitPointsRemaining == u.maxHitPoints
						&& (u.unitType.attack == 0 || sparePolice))
					.OrderBy(u => u.unitType.shieldCost).DistinctBy(u => u.unitType);
				// A cheaper wheeled unit may have no legal route. Try the
				// other types at this post before looking farther away.
				foreach (var spare in candidates) {
					var path = PathingAlgorithmChooser.GetAlgorithm(spare, rally: true)
						.PathFrom(source.location, target.location, spare);
					if (path.PathLength() <= 0) continue;
					spare.Wake();
					spare.currentAI = new DefenderAI(new() {
						destination = target.location,
						pathToDestination = new TilePath(target.location, path.path) { PeacefulOnly = true }
					});
					inbound.Add(target.location);
					break;
				}
				if (inbound.Contains(target.location)) break;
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
