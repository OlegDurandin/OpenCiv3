using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using C7GameData.Save;

namespace C7Engine.AI;

internal static class ModernizationAI {
	// Estimate whether the extra useful shields will repay construction
	// before the turn limit. Ignore raw shields lost to waste.
	internal static int Industry(City city, Building building, int extraShields, GameData game) {
		if (city.owner.isHuman || building.productionBonus <= 0 || city.owner.EraIndex() < 2)
			return 0;
		int turns = city.TurnsToProduce(building);
		int horizon = (game.timeOptions?.turnLimit ?? 540) - game.turn;
		if (extraShields < 0 || turns >= horizon) return -40 - 12 * Math.Max(0, extraShields);
		int saved = CityPollution.PointsSavedBy(city, building);
		// The general building score already values transit and recycling.
		int environmental = building.removesPopulationPollution || building.reducesBuildingPollution ? 0 : 4 * saved;
		if (extraShields == 0) {
			// Retire a plant only for a real gain in pollution or upkeep.
			int upkeep = city.AdditionalMaintenance(building);
			if (building.replacesOtherBuildings && upkeep <= 0 && saved >= 0 && (saved > 0 || upkeep < 0))
				return environmental;
			return -40;
		}
		int cost = Math.Max(0, city.owner.ShieldCost(building) - city.shieldsStored);
		if ((long)(horizon - turns) * extraShields < cost)
			return -12 * extraShields - 20;
		// Prefer clean power when the city has a choice.
		return Math.Clamp(48 - cost / (2 * extraShields), 0, 40) + environmental;
	}

	internal static bool Fighter(UnitPrototype type) =>
		type.IsAirUnit() && type.actions.Contains(UnitAction.AirSuperiority);
	internal static bool Bomber(UnitPrototype type) =>
		type.IsAirUnit() && !Fighter(type) && type.actions.Contains(UnitAction.Bombing)
		&& !type.nuclearWeapon && !type.cruiseMissile;

	// Follow the prerequisites of the first strike aircraft. Avoid chasing
	// upgrades or a naval branch that an inland empire cannot use.
	internal static HashSet<Tech> AviationPath(Player player, GameData game) {
		HashSet<Tech> path = [];
		if (player.EraIndex() < 2) return path;
		void Visit(Tech tech) {
			if (tech == null || player.HasTech(tech.id) || !path.Add(tech)) return;
			foreach (var prerequisite in tech.Prerequisites) Visit(prerequisite);
		}
		void PlanFor(Func<UnitPrototype, bool> role) {
			var choices = game.unitPrototypes.Where(u => !u.unproducible && u.producibleBy.Contains(player.civilization)
				&& role(u) && (u.requiredTech == null || EraUtils.GetEraIndex(u.requiredTech.EraCivilopediaName) <= player.EraIndex())).ToList();
			if (!choices.Any(player.HasRequiredTechnology))
				Visit(choices.MinBy(u => u.requiredTech.Cost)?.requiredTech);
		}
		PlanFor(Bomber);
		if (player.campaign?.Overseas == true && player.cities.Any(c => c.location.NeighborsOcean()))
			PlanFor(u => u.canCarryAircraft);
		return path;
	}

	// Only spotted aircraft within mission range count. An enemy carrier
	// signals danger at sea without revealing the composition of its wing.
	internal static int AirThreat(Player player, Tile position) {
		return EngineStorage.gameData.mapUnits.Count(u => u.owner != player
			&& (u.HasAirMission(UnitAction.Bombing) && !u.IsLoaded() && u.InOperationalRange(position)
				|| u.unitType.canCarryAircraft && u.location.DistanceTo(position) <= 6)
			&& player.tileKnowledge.isActiveTile(u.location) && u.IsVisibleTo(player)
			&& PlayerRelationship.AtWar(player, u.owner));
	}

	internal static bool MobileAssault(UnitPrototype type) =>
		type.IsLandUnit() && type.movement > 1 && type.attack >= 10 && type.attack >= type.defense;

	internal static bool OpensNuclearProgram(Building building) =>
		building.HasWonderFlag(SaveBuilding.WonderFlag.AllowsNuclearWeapons);

	// This wonder unlocks weapons for rivals too. Only race for it if we
	// can follow it with a missile of our own before the end of the game.
	internal static bool CanUseNuclearProgram(City city, Building project, GameData game) {
		var player = city.owner;
		if (!VictoryPlan.TimelyProject(city, project, game) || NuclearStrike.NuclearWeaponsAllowed(game))
			return false;
		var resources = city.GetAccessibleResources(game);
		int remaining = (game.timeOptions?.turnLimit ?? 540) - game.turn - city.TurnsToProduce(project);
		return game.unitPrototypes.Any(u => u.nuclearWeapon && !u.unproducible && u.producibleBy.Contains(player.civilization)
			&& player.HasRequiredTechnology(u) && u.requiredResources.All(resources.Contains)
			&& city.TurnsToProduce(u, useStoredShields: false) < remaining);
	}

	internal static double UpgradeValue(MapUnit unit, UnitPrototype target) {
		var current = unit.unitType;
		int gain = 2 * (target.defense - current.defense) + target.attack - current.attack
			+ target.bombard - current.bombard + target.movement - current.movement;
		return (double)gain / Math.Max(1, UnitUpgrade.Cost(unit.owner, current, target));
	}

	internal static int Research(Player player, TechEffects effects, bool war) {
		if (player.EraIndex() < 2)
			return 0;
		int bonus = 0;
		if (effects.Buildings.Any(b => b.productionBonus > 0) && player.cities.Any(c => c.CurrentProductionYield().useful >= 5))
			bonus += 12;
		if (effects.Units.Any(Fighter) && !player.units.Any(u => Fighter(u.unitType)))
			bonus += war ? 16 : 7;
		if (effects.Units.Any(MobileAssault) && !player.units.Any(u => MobileAssault(u.unitType)))
			bonus += war ? 18 : 6;
		return bonus;
	}
}
