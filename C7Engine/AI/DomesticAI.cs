using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using Serilog;

namespace C7Engine.AI;

internal enum CityRole { Balanced, Production, Trade, Research }

// Domestic decisions use the active ruleset, including scenario and civilization
// restrictions. Scoring alternatives must not change the world or consume RNG.
internal static class DomesticAI {
	private const int TurnsBetweenRevolutions = 20;

	// Reconsider specialization using the last worked tiles before rearranging
	// residents. This is a planning hint, never a saved governor order.
	internal static CityRole RoleFor(City city) {
		Player player = city.owner;
		if (player.isHuman || city.Governor != GovernorFocus.Manual || player.government.transitionType)
			return CityRole.Balanced;
		if (player.campaign?.Muster == city.id)
			return CityRole.Production;
		if (city.residents.Count < 3)
			return CityRole.Balanced;

		int shields = city.CurrentProductionYield().useful;
		int trade = city.UsefulTileCommerce();
		if (shields >= 4 && shields >= trade)
			return CityRole.Production;
		if (trade < 4)
			return CityRole.Balanced;
		if (player.currentlyResearchedTech == null || player.gold < 5 * player.cities.Count)
			return CityRole.Trade;

		var buildings = city.ActiveBuildings().ToList();
		return buildings.Sum(b => b.commerceBonus) > buildings.Sum(b => b.researchBonus)
			? CityRole.Trade : CityRole.Research;
	}

	internal static Tech ChooseResearch(Player player, GameData game, List<Tech> techs, bool free = false) {
		var options = player.GetAvailableTechsToResearch(techs);
		if (player.isHuman || options.Count <= 1)
			return options.FirstOrDefault();

		bool war = player.campaign != null || PlayerRelationship.IsInAnyWar(player, game.players);
		bool treasuryLow = player.gold < player.cities.Count * 5;
		double Score(Tech tech) {
			var effects = new TechEffects(game, tech, player.civilization);
			double value = tech.RequiredForEraAdvancement ? 10 : 6;
			value += Math.Min(4, effects.LeadsTo.Count);
			if (tech.BonusTechToFirstCivThatResearches && !game.players.Any(p =>
					player.playerRelationships.ContainsKey(p.id) && p.knownTechs.Contains(tech.id)))
				value += 10;
			if (tech.EnablesDiplomats || tech.EnablesMilitaryAlliances)
				value += 4;
			if (tech.EnablesBridges || effects.WorkerActions.Count > 0)
				value += player.IsIndustrious() ? 7 : 4;
			if (effects.Resources.Any(r => r.Category == ResourceCategory.STRATEGIC))
				value += war ? 8 : 4;
			if (effects.Units.Any(u => u.attack > 0 || u.defense > 0 || u.bombard > 0))
				value += (war ? 14 : 3) + (player.IsMilitaristic() ? 5 : 0);
			if (effects.Units.Any(u => u.startsGoldenAge))
				value += 5;
			if (tech.EnablesTradeOverSea || tech.EnablesTradeOverOcean || effects.Units.Any(u => u.IsSeaUnit()))
				value += player.IsSeafaring() ? 8 : 2;
			if (tech.EnablesConscription && war)
				value += 6;
			if (effects.Buildings.Any(b => b.researchBonus > 0))
				value += player.IsScientific() ? 12 : 6;
			if (effects.Buildings.Any(b => b.commerceBonus > 0 || b.reducesCorruption))
				value += treasuryLow || player.IsCommercial() ? 9 : 4;
			if (effects.Buildings.Any(b => b.doublesCityGrowthRate || b.allowsCitySize2 || b.allowsCitySize3 || b.productionBonus > 0))
				value += war ? 4 : 8;
			if (effects.Buildings.Any(b => b.spaceshipPart != null) && SpaceRace.Enabled(game))
				value += 12;
			if (effects.Governments.Any(g => !g.transitionType && !g.hasTilePenalty))
				value += player.government?.hasTilePenalty == true ? 14 : 4;

			// A free advance saves more time on expensive technologies. For paid
			// research prefer quicker returns, without always taking the cheapest.
			double cost = Math.Max(1, tech.Cost);
			return free ? value * Math.Sqrt(cost) : value / Math.Sqrt(cost);
		}
		return options.MaxBy(Score);
	}

	// Utility per city: trade and tile yields, corruption, unrest and the
	// actual upkeep of this army under each candidate's support rules.
	private static double GovernmentValue(Player player, Government government, bool war) {
		double value = government.corruptionType switch {
			Government.CorruptionType.Off => 2,
			Government.CorruptionType.Minimal => 1.5,
			Government.CorruptionType.Nuisance => 1,
			Government.CorruptionType.Communal => 1,
			Government.CorruptionType.Rampant => -1,
			Government.CorruptionType.Catastrophic => -4,
			_ => 0
		};
		if (government.hasTilePenalty) value -= 4;
		if (government.hasTradeBonus) value += player.IsCommercial() ? 3.5 : 3;
		value += government.WorkerSpeedMultiplier() - 1;
		if (war)
			value += 0.4 * government.militaryPoliceLimit - 3 * government.warWeariness;
		if (government.name != null && government.name == player.civilization?.favoriteGovernment) value += 0.5;
		if (government.name != null && government.name == player.civilization?.shunnedGovernment) value -= 0.5;
		int support = player.TotalUnitsAllowedUnitsAndSupportCostRaw(government).Item3;
		return value - (double)support / Math.Max(1, player.cities.Count);
	}

	private static Government BestGovernment(Player player, GameData game, bool war) {
		return player.GetAvailableGovernments(game).MaxBy(g => GovernmentValue(player, g, war));
	}

	internal static void FinishRevolution(Player player, GameData game) {
		if (!player.government.transitionType || game.turn < player.inAnarchyUntilTurn)
			return;

		// Re-evaluate after anarchy: war, technologies and the army can change.
		var next = BestGovernment(player, game, PlayerRelationship.IsInAnyWar(player, game.players));
		if (next == null)
			return;
		player.government = next;
		player.DoCorruptionCalculations(game);
		Log.Information("{Player} adopts {Government}", player, next.name);
	}

	// Return the treasury target if we need to save up for a revolution.
	internal static int ConsiderRevolution(Player player, GameData game) {
		if (player.cities.Count == 0 || player.government.transitionType || player.IsInGA
				|| (player.inAnarchyUntilTurn > 0 && game.turn - player.inAnarchyUntilTurn < TurnsBetweenRevolutions))
			return 0;

		var anarchy = game.governments.Find(g => g.transitionType);
		if (anarchy == null)
			return 0;
		bool war = PlayerRelationship.IsInAnyWar(player, game.players);
		var best = BestGovernment(player, game, war);
		if (best == null || best == player.government)
			return 0;
		double gain = GovernmentValue(player, best, war) - GovernmentValue(player, player.government, war);
		if (gain < (player.IsReligious() ? 1 : 1.5))
			return 0;

		// Ordinary commerce vanishes during anarchy. Cover ongoing obligations
		// even if the transition lasts the maximum allowed by the difficulty.
		var flows = player.AggregateFlows();
		int expenses = flows.maintenance + flows.toOtherCivs + player.TotalUnitsAllowedUnitsAndSupportCostRaw(anarchy).Item3;
		int reserve = expenses * player.GetTurnsOfAnarchyForTransition(game, longest: true);
		if (player.gold < reserve)
			return reserve;

		player.inAnarchyUntilTurn = game.turn + player.GetTurnsOfAnarchyForTransition(game);
		player.government = anarchy;
		player.DoCorruptionCalculations(game);
		Log.Information("{Player} begins a revolution until turn {Turn}", player, player.inAnarchyUntilTurn);
		return 0;
	}

	// Reclaim redundant luxury spending after assigning specialists.
	// Even during a deficit, forcing a trader to become an entertainer
	// can cost more revenue than this step would save.
	internal static void TrimLuxuryBudget(Player player, GameData game) {
		while (player.luxuryRate > 0) {
			--player.luxuryRate;
			++player.taxRate;
			if (player.cities.Any(c => c.RecalculateCitizenMoods(game) == City.Mood.Unhappy)) {
				++player.luxuryRate;
				--player.taxRate;
				foreach (var city in player.cities)
					city.RecalculateCitizenMoods(game);
				break;
			}
		}
	}

	internal static void SetResearchBudget(Player player, GameData game, int reserve) {
		Tech tech = game.GetTech(player.currentlyResearchedTech);
		int available = 10 - player.luxuryRate;
		int bestRate = 0;
		if (tech != null && !player.government.transitionType && player.cities.Count > 0) {
			// Save towards a planned revolution, otherwise keep at least ten
			// turns of runway. Break-even is safe even with an empty treasury.
			int minIncome = reserve > player.gold ? (int)Math.Ceiling((reserve - player.gold) / 10.0) : -player.gold / 10;
			int bestTurns = int.MaxValue;
			int bestIncome = int.MinValue;
			for (int rate = available; rate >= 0; rate--) {
				player.scienceRate = rate;
				player.taxRate = available - rate;
				// With no taxes, simultaneous half-point rounding can take
				// the last luxury away from a city that needs it for order.
				if (rate == available && player.luxuryRate > 0 &&
					player.cities.Any(c => c.RecalculateCitizenMoods(game) == City.Mood.Unhappy))
					continue;
				var flows = player.AggregateFlows();
				int income = flows.Netflows();
				if (income < minIncome)
					continue;

				// Don't pay for extra beakers when rounding or the minimum
				// research duration means they won't finish the advance sooner.
				int turns = player.EstimateTurnsToResearch(game, tech, flows.beakers);
				if (turns > bestTurns)
					break;
				if (turns < bestTurns || income > bestIncome) {
					bestTurns = turns;
					bestIncome = income;
					bestRate = flows.beakers > 0 ? rate : 0;
				}
			}
		}
		player.scienceRate = bestRate;
		player.taxRate = available - bestRate;
		if (tech != null && bestRate == 0 && !player.government.transitionType && !player.isHuman)
			TryFundScientist(player, game);
		if (player.luxuryRate > 0)
			foreach (var city in player.cities)
				city.RecalculateCitizenMoods(game);
	}

	// When even the first slider step costs too much, a scientist in
	// a corrupt town can often keep research going at no net cost.
	private static void TryFundScientist(Player player, GameData game) {
		var scientist = player.GetKnownSpecialists(game).Where(t => t.Research > 0).MaxBy(t => t.Research);
		if (scientist == null || player.cities.Any(c => c.CurrentCommerceYield().beakers > 0))
			return;

		foreach (var city in player.cities.OrderByDescending(c => c.corruption)) {
			int surplus = city.FoodGrowthPerTurn();
			if (surplus < 0 || city.isInCivilDisorder)
				continue;
			if (city.CanGrowPopulationBy(1, game))
				surplus = 0; // Preserve growth in towns that can use the food.
			int taxes = city.CurrentCommerceYieldRaw().taxes;
			int shields = city.CurrentProductionYield().useful;
			foreach (var resident in city.residents) {
				var tile = resident.tileWorked;
				if (resident.isResisting || tile == Tile.NONE || tile.FoodYield(city).yield > surplus)
					continue;
				var original = resident.citizenType;
				resident.tileWorked = Tile.NONE;
				tile.personWorkingTile = null;
				resident.citizenType = scientist;
				if (city.CurrentCommerceYieldRaw().taxes >= taxes && city.CurrentProductionYield().useful >= shields
						&& city.RecalculateCitizenMoods(game) != City.Mood.Unhappy)
					return;

				resident.citizenType = original;
				resident.tileWorked = tile;
				tile.personWorkingTile = resident;
				city.RecalculateCitizenMoods(game);
			}
		}
	}
}
