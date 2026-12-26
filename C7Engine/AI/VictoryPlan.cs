using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using C7GameData.Save;

namespace C7Engine.AI;

internal enum VictoryAim { Balanced, Culture, Space, Military }

// Rebuild from the rules and current position at decision time. No random
// draws or saved orders, and a captured capital changes the plan immediately.
internal readonly record struct VictoryPlan(VictoryAim Aim, City Focus = null, bool ProtectLead = false) {
	internal static bool Apollo(Building building) =>
		building.HasWonderFlag(SaveBuilding.WonderFlag.BuildSpaceshipParts);

	// Use completed parts from the victory screen, never a rival's queue.
	// Return zero for a tie with us. Several rivals can share first place.
	internal static int LaunchThreat(Player observer, Player rival, GameData game) {
		if (!SpaceRace.Enabled(game) || game.gameOver || !rival.isIncludedInGame || rival.defeated
				|| rival.isBarbarians || !observer.playerRelationships.ContainsKey(rival.id)
				|| game.AreInLockedPeace(observer, rival) || Coalition.SameSide(game, observer, rival))
			return 0;
		// Older saves may store components as buildings.
		if (rival.spaceshipParts.Count == 0 && !rival.cities.Any(c => c.constructed_buildings.Any(b => b.building.spaceshipPart != null)))
			return 0;
		int total = SpaceRace.PartsNeeded(game);
		int built = SpaceRace.PartsBuilt(rival, game);
		if (built == 0 || built * 2 < total || built <= SpaceRace.PartsBuilt(observer, game)
				|| game.GetKnownRivals(observer).Any(p => p != rival && p.isIncludedInGame && SpaceRace.PartsBuilt(p, game) > built))
			return 0;
		return 100 * built / total;
	}

	internal static VictoryPlan Evaluate(Player player, GameData game) {
		var rules = game.victoryConditions;
		if (rules == null || player.isHuman || player.isBarbarians || player.cities.Count == 0 || game.gameOver)
			return default;

		VictoryPlan culture = default;
		if (rules.AllowCulturalVictory && !player.civilization.cultureNever
				&& game.victories.OfType<CulturalVictory>().FirstOrDefault() is { } cultural) {
			var status = cultural.Evaluate(player, game);
			City center = player.cities.MaxBy(c => c.GetCultureFor(player));
			double cityProgress = status.CityCultureNeeded > 0 ? (double)center.GetCultureFor(player) / status.CityCultureNeeded : 0;
			double empireProgress = status.CivCultureNeeded > 0
				? (double)status.CivCulture / Math.Max(status.CivCultureNeeded, 2L * status.StrongestRivalCulture) : 0;
			double progress = Math.Max(cityProgress, empireProgress);
			if (progress >= 0.4 || (player.civilization.cultureOften && progress >= 0.15))
				culture = new(VictoryAim.Culture, cityProgress >= empireProgress ? center : null, progress >= 0.8);
		}

		bool space = rules.AllowSpaceRaceVictory && game.Buildings.Any(b => Apollo(b) && !ChooseProducible.Forbidden(player, b))
			&& game.Buildings.Any(b => SpaceRace.Required(game.rules, b) > 0);
		if (space && player.OwnsBuilding(Apollo)) {
			int parts = SpaceRace.PartsBuilt(player, game);
			if (parts > 0 || !culture.ProtectLead)
				return new(VictoryAim.Space, null, parts * 2 >= SpaceRace.PartsNeeded(game));
		}
		if (culture.ProtectLead)
			return culture;

		bool military = rules.AllowConquestVictory || rules.AllowDominationVictory;
		if (military && player.EraIndex() >= 2 && game.GetKnownRivals(player)
				.Any(p => !Coalition.SameSide(game, player, p) && !game.AreInLockedPeace(player, p))) {
			bool lastRival = rules.AllowConquestVictory && Coalition.OtherSides(game, player).Count == 1;
			bool close = false;
			if (rules.AllowDominationVictory && game.victories.OfType<DominationVictory>().FirstOrDefault() is { } domination) {
				var status = domination.Evaluate(player, game);
				close = status.DominationArea >= 0.6 * game.rules.DominationTerrainPercent
					&& status.DominationPopulation >= 0.6 * game.rules.DominationPopulationPercent;
			}
			if (close || lastRival || (!space && !rules.AllowCulturalVictory))
				return new(VictoryAim.Military);
		}
		// Once the program is feasible, a modest cultural lead should not
		// keep an industrial power from starting it. Preserve near victories.
		if (space && player.EraIndex() >= 3 && game.Buildings.Any(b => Apollo(b)
				&& player.HasRequiredTechnology(b) && !ChooseProducible.Forbidden(player, b)))
			return new(VictoryAim.Space);
		if (culture.Aim == VictoryAim.Culture)
			return culture;
		if (space && player.EraIndex() >= 2)
			return new(VictoryAim.Space);
		return default;
	}

	// Follow unfinished components back through their prerequisites. Shared
	// prerequisites count once, and a malformed scenario cannot cause a loop.
	internal HashSet<Tech> ResearchPath(Player player, GameData game) {
		HashSet<Tech> path = [];
		if (Aim != VictoryAim.Space)
			return path;
		void Visit(Tech tech) {
			if (tech == null || player.HasTech(tech.id) || !path.Add(tech))
				return;
			foreach (var prerequisite in tech.Prerequisites)
				Visit(prerequisite);
		}
		if (!player.OwnsBuilding(Apollo))
			Visit(game.Buildings.FirstOrDefault(Apollo)?.requiredTech);
		foreach (var part in SpaceRace.Parts(game).Where(b => !SpaceRace.HasPart(player, b))) {
			Visit(part.requiredTech);
			foreach (var resource in part.requiredResources)
				Visit(game.GetTech(resource.Prerequisite));
		}
		return path;
	}

	internal int ResearchBonus(Tech tech, TechEffects effects, HashSet<Tech> path) {
		return Aim switch {
			VictoryAim.Space when path.Contains(tech) => effects.Buildings.Any(Apollo) ? 70 : 42,
			VictoryAim.Space when tech.RequiredForEraAdvancement => 14,
			VictoryAim.Culture => 6 * effects.Buildings.Select(b => b.culturePerTurn).DefaultIfEmpty().Max(),
			VictoryAim.Military when effects.Units.Any(u => u.IsLandUnit() && u.attack >= 6 || NavalWarAI.Transport(u)) => 18,
			_ => 0
		};
	}

	// Unique projects reserve the order across the empire. Wait for a
	// substantially faster city if its existing order is nearly complete.
	internal static bool TimelyProject(City city, Building project, GameData game) {
		var player = city.owner;
		int turns = city.TurnsToProduce(project);
		int remaining = (game.timeOptions?.turnLimit ?? 540) - game.turn;
		if (turns > remaining) return false;
		if (turns <= 5 || city.itemBeingProduced == project) return true;
		foreach (var other in player.cities) {
			if (other == city || other.isInCivilDisorder || other.ProductionQueue.Count != 0
					|| other.Governor != GovernorFocus.Manual || other.id == player.campaign?.Muster
					|| other.itemBeingProduced == null || other.itemBeingProduced is Building b && b.spaceshipPart != null)
				continue;
			int wait = other.itemBeingProduced is Inflow ? 0 : other.TurnsUntilProductionFinished();
			if (wait <= 5 && wait + (long)other.TurnsToProduce(project, useStoredShields: false) < turns * 0.65
					&& other.location.unitsOnTile.Any(u => u.owner == player && u.CanDefendOnLand() && !u.IsLoaded())
					&& project.CanProduce(other, other.GetAccessibleResources(game)))
				return false;
		}
		return true;
	}

	private static long LaunchBudget(Player player, GameData game) =>
		player.government.hurryingType == Government.HurryProductionType.PaidLabor
			? DomesticAI.SpendableGold(player, game) + 10L * Math.Min(0, player.CalculateGoldPerTurn()) : 0;

	internal static bool CanFinishPart(City city, Building part, GameData game) {
		int remaining = (game.timeOptions?.turnLimit ?? 540) - game.turn;
		if (remaining <= 0) return false;
		if (city.TurnsToProduce(part) <= remaining) return true;
		// Starting from an empty box on the final turn costs double.
		long shields = Math.Max(0, city.owner.ShieldCost(part) - city.shieldsStored);
		long cost = shields * game.rules.ShieldValueInGold * (remaining == 1 && city.shieldsStored == 0 ? 2 : 1);
		return city.ResisterCount() == 0 && cost > 0 && cost <= LaunchBudget(city.owner, game);
	}

	internal void ScheduleLaunch(Player player, GameData game) {
		if (Aim != VictoryAim.Space || player.isHuman || player.government.transitionType
				|| player.gold + 3L * player.CalculateGoldPerTurn() < 0)
			return;
		AssignProjects(player, game);
		// Use only paid labor on legal orders. Preserve the army reserve
		// and ten turns of any current deficit, never consume population.
		if (player.government.hurryingType == Government.HurryProductionType.PaidLabor) {
			long available = LaunchBudget(player, game);
			bool lastTurn = game.turn + 1 == (game.timeOptions?.turnLimit ?? 540);
			foreach (var city in player.cities.Where(c => c.itemBeingProduced is Building b && b.spaceshipPart != null
					&& (c.shieldsStored > 0 || lastTurn) && c.TurnsUntilProductionFinished() > 1)
					.OrderByDescending(c => c.TurnsUntilProductionFinished())) {
				int cost = city.GetHurryProductionDetails().goldCost;
				if (cost > 0 && cost <= available && city.itemBeingProduced.CanProduce(city, city.GetAccessibleResources(game))) {
					city.HurryProduction();
					available -= cost;
				}
			}
		}
	}

	private static void AssignProjects(Player player, GameData game) {
		bool unlocked = player.OwnsBuilding(Apollo);
		if (!unlocked && player.cities.Any(c => c.itemBeingProduced is Building b && Apollo(b)))
			return;
		var projects = game.Buildings.Where(b => (unlocked ? b.spaceshipPart != null && SpaceRace.CanStartPart(player, b) : Apollo(b))
				&& player.HasRequiredTechnology(b) && !ChooseProducible.Forbidden(player, b))
			.OrderByDescending(b => player.ShieldCost(b)).ToList();
		if (projects.Count == 0)
			return;
		var cities = player.cities.Where(c => c.shieldsStored == 0 && c.ProductionQueue.Count == 0
			&& !c.isInCivilDisorder && c.Governor == GovernorFocus.Manual && c.id != player.campaign?.Muster
			&& (c.itemBeingProduced is Inflow || c.itemBeingProduced is UnitPrototype u && u.IsLandUnit()
				&& !u.isWorker && !u.isSettler && !u.isArmy && !u.isKing)
			&& c.location.unitsOnTile.Any(u => u.owner == player && u.CanDefendOnLand() && !u.IsLoaded()))
			.OrderByDescending(c => c.CurrentProductionYield().useful);
		foreach (var city in cities) {
			var resources = city.GetAccessibleResources(game);
			var part = projects.Find(b => b.CanProduce(city, resources)
				&& (unlocked ? CanFinishPart(city, b, game) : TimelyProject(city, b, game)));
			if (part == null)
				continue;
			city.SetItemBeingProduced(part);
			if (!unlocked || !SpaceRace.CanStartPart(player, part))
				projects.Remove(part);
			if (!unlocked || projects.Count == 0)
				break;
		}
	}

	internal HashSet<Resource> PriorityResources(Player player, GameData game) {
		HashSet<Resource> resources = [];
		if (Aim == VictoryAim.Space) {
			foreach (var b in game.Buildings.Where(b => Apollo(b) && !player.OwnsBuilding(b)
					|| b.spaceshipPart != null && !SpaceRace.HasPart(player, b)))
				resources.UnionWith(b.requiredResources);
		}
		if (player.EraIndex() >= 2 && (Aim == VictoryAim.Military || player.campaign != null
				|| PlayerRelationship.IsInAnyWar(player, game.players))) {
			bool deterrent = !ProtectLead && PlayerRelationship.IsInAnyWar(player, game.players)
				&& !player.units.Any(u => u.unitType.nuclearWeapon)
				&& (game.Buildings.Any(b => ModernizationAI.OpensNuclearProgram(b)
					&& !ChooseProducible.Forbidden(player, b) && player.HasRequiredTechnology(b))
					|| NuclearStrike.NuclearWeaponsAllowed(game));
			foreach (var u in game.unitPrototypes.Where(u => (ModernizationAI.MobileAssault(u)
					|| ModernizationAI.Fighter(u) || deterrent && u.nuclearWeapon) && u.producibleBy.Contains(player.civilization)
					&& !u.unproducible && player.HasRequiredTechnology(u)))
				resources.UnionWith(u.requiredResources);
		}
		return resources;
	}

	internal int BuildingBonus(City city, Building building) {
		if (Aim == VictoryAim.Space) {
			if (Apollo(building) || building.spaceshipPart != null)
				return 80;
			if (building.researchBonus > 0 && city.UsefulTileCommerce() >= 5)
				return 24;
		}
		if (Aim == VictoryAim.Culture && building.culturePerTurn > 0) {
			int weight = Focus == null ? 15 : city == Focus ? 24 : 3;
			return weight * building.culturePerTurn;
		}
		if (Aim == VictoryAim.Military && (building.allowsCitySize2 || building.allowsCitySize3)
				&& !city.CanGrowPopulationBy(1, EngineStorage.gameData))
			return 20;
		return 0;
	}
}
