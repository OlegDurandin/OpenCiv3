using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using C7GameData.Save;
using Serilog;

namespace C7Engine.AI;

internal enum CityRole { Balanced, Growth, Production, Trade, Research }

// Domestic decisions use the active ruleset, including scenario and civilization
// restrictions. Scoring alternatives must not change the world or consume RNG.
internal static class DomesticAI {
	private const int TurnsBetweenRevolutions = 20;

	// Growth precedes construction. A rushed temple cannot help a family
	// that will starve this turn, or a town already fed until completion.
	internal static bool ExpediteOrderBuilding(City city, GameData game, int reserve) {
		if (city.itemBeingProduced is not Building building
				|| (building.contentFacesInCity <= 0 && !building.increasesLuxuryTrade)
				|| building.IsGreatWonder() || building.isSmallWonder
				|| city.owner.government.transitionType || city.owner.government.hurryingType != Government.HurryProductionType.PaidLabor
				|| city.ProductionQueue.Count != 0 || city.ResisterCount() != 0 || city.residents.Count < 2
				|| !city.RecentlyConquered(game)) return false;
		int deficit = -city.FoodGrowthPerTurn();
		if (deficit <= 0 || city.foodStored < deficit || city.TurnsUntilProductionFinished() <= city.foodStored / deficit
				|| !CityTileAssignmentAI.RestoresHarvest(city, game, building)
				|| !building.CanProduce(city, city.GetAccessibleResources(game))) return false;
		return BuyHarvestBuilding(city, building, reserve);
	}

	internal static bool BuyHarvestBuilding(City city, Building building, int reserve) {
		var owner = city.owner;
		var offer = city.GetHurryProductionDetails();
		if (offer.goldCost <= 0 || offer.project != building) return false;
		// Protect the transition fund, payroll and ten turns of deficit
		// including the new upkeep. Spend at most half the remainder.
		var budget = owner.AggregateFlows();
		long spare = (long)owner.gold - reserve - budget.unitSupport
			- 10L * Math.Max(0L, (long)building.maintenanceCost - budget.Netflows());
		return 2L * offer.goldCost <= spare && city.TryHurryProduction(offer);
	}

	// Count only operating industry with useful output after waste.
	internal static bool IsIndustrialCenter(City city) =>
		!city.isInCivilDisorder && city.ResisterCount() == 0
		&& city.ProductionMultiplier() > 1 && city.SustainedProduction() >= 6;

	// Reconsider specialization using the last worked tiles before rearranging
	// residents. This is a planning hint, never a saved governor order.
	internal static CityRole RoleFor(City city) {
		Player player = city.owner;
		if (player.isHuman || city.Governor != GovernorFocus.Manual || player.government.transitionType)
			return CityRole.Balanced;
		if (player.campaign?.Muster == city.id || city.itemBeingProduced is Building { greatWonderProperties: not null })
			return CityRole.Production;
		bool settled = !city.isInCivilDisorder && city.ResisterCount() == 0;
		bool canGrow = settled && city.CanGrowTo(city.residents.Count + 1, player.rules);
		// Feed residents and unblock population-consuming orders before
		// favoring industrial output over optional growth.
		int food = city.FoodGrowthPerTurn();
		if ((settled && food < 0) || (canGrow && city.itemBeingProduced is UnitPrototype unit
				&& unit.populationCost >= city.residents.Count && unit.populationCost > 0))
			return CityRole.Growth;
		if (IsIndustrialCenter(city))
			return CityRole.Production;
		if (canGrow && city.residents.Count >= 2 && food >= 3 && city.CurrentProductionYield().useful >= 2)
			return CityRole.Growth;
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

		return options.MaxBy(ResearchPriority(player, game, free));
	}

	// Buying an advance and researching it ourselves serve the same goals.
	internal static Func<Tech, double> ResearchPriority(Player player, GameData game, bool free = false) {
		bool war = player.campaign != null || PlayerRelationship.IsInAnyWar(player, game.players);
		bool treasuryLow = player.gold < player.cities.Count * 5;
		var victory = VictoryPlan.Evaluate(player, game);
		var path = victory.ResearchPath(player, game);
		var aviation = ModernizationAI.AviationPath(player, game);
		bool catchingUp = game.GetKnownRivals(player).Any(p => p.isIncludedInGame
			&& (p.EraIndex() > player.EraIndex() || p.knownTechs.Count >= player.knownTechs.Count + 5));
		var needs = new ResearchAI(player, game, war);
		double Score(Tech tech) {
			var effects = new TechEffects(game, tech, player.civilization);
			double value = tech.RequiredForEraAdvancement ? 10 : 6;
			if (catchingUp && tech.RequiredForEraAdvancement && tech.EraCivilopediaName == player.eraCivilopediaName)
				value += 8;
			if (aviation.Contains(tech))
				value += war ? 15 : 9;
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
			value += ModernizationAI.Research(player, effects, war);
			value += victory.ResearchBonus(tech, effects, path);
			if (effects.Governments.Any(g => !g.transitionType && !g.hasTilePenalty))
				value += player.government?.hasTilePenalty == true ? 14 : 4;
			// Losing a wonder may put an advance off, never rule it out.
			value = Math.Max(1, value + needs.Value(tech, effects));

			// A free advance saves more time on expensive technologies. For paid
			// research prefer quicker returns, without always taking the cheapest.
			// The actual price already discounts advances known to our contacts.
			double cost = Math.Max(1, game.TechCostFor(tech, player));
			return free ? value * Math.Sqrt(cost) : value / Math.Sqrt(cost);
		}
		return Score;
	}

	// The zero-science balance is the limit of what taxes can pay for.
	// Use actual slider steps and city rounding to find sustainable science.
	internal readonly record struct GovernmentBudget(int Support, int ReinforcementCost, int Balance, int Science);

	internal static GovernmentBudget Forecast(Player player, GameData game, Government government, int? luxuryOverride = null) {
		int luxury = luxuryOverride ?? player.luxuryRate;
		int recruits = player.cities.Count(c => c.itemBeingProduced is UnitPrototype { requiresSupport: true });
		int support = player.TotalUnitsAllowedUnitsAndSupportCostRaw(government, recruits).Item3;
		int mobilized = player.TotalUnitsAllowedUnitsAndSupportCostRaw(government, recruits + player.cities.Count).Item3;
		int optimal = player.GetAdjustedOptimalCityNumber(game, government);
		var centers = player.CorruptionCenters(government).ToList();
		var cities = player.cities.Select(c => c.ProjectCommerce(game, government, optimal, centers)).ToArray();
		int payments = player.playerRelationships.Values.SelectMany(r => r.multiTurnDeals)
			.Where(d => d.dealSubType == DealSubType.GoldPerTurn && d.dealDetails == DealDetails.Outbound)
			.Sum(d => d.goldPerTurn);
		int expenses = support + payments + player.cities.Sum(c => c.MaintenanceCostsRaw(government));
		// Exclude one-off wealth production, interest on reserves and
		// incoming deals which can expire during the revolution.
		int balance = 0, research = 0;
		for (int rate = 0; rate <= Math.Min(government.scienceRateCap, 10 - luxury); ++rate) {
			int taxes = 0, beakers = 0;
			foreach (var city in cities) {
				var output = city.Allocate(rate, luxury);
				taxes += output.taxes;
				beakers += output.beakers;
			}
			if (rate == 0)
				balance = taxes - expenses;
			if (taxes < expenses)
				break;
			research = beakers;
		}
		return new(support, mobilized - support, balance, research);
	}

	private static double GovernmentValue(Player player, GameData game, Government government, bool war, GovernmentBudget budget) {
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
		value += government.WorkerSpeedMultiplier() - 1;
		if (war)
			value -= 3 * government.warWeariness;
		// Each garrison that can pacify a laborer may save a point of
		// luxury spending. Small towns with no unhappy laborers gain nothing.
		int content = player.PersonalDifficulty(game).NumberOfCitizensBornContent;
		int police = player.cities.Sum(c => Math.Min(c.MilitaryPoliceCount(government),
			Math.Max(0, c.residents.Count(r => r.IsLaborer) - content)));
		if (government.name != null && government.name == player.civilization?.favoriteGovernment) value += 0.5;
		if (government.name != null && government.name == player.civilization?.shunnedGovernment) value -= 0.5;
		// Two alternatives for spending the same commerce, not additive
		// income. Penalize governments that cannot even break even.
		double output = budget.Balance < 0 ? 2.0 * budget.Balance : (budget.Balance + budget.Science) / 2.0;
		// Stress-test one round of reinforcements. Expensive troops are
		// particularly risky when war leaves no time to change governments.
		double risk = budget.ReinforcementCost * (war ? 1 : 0.5);
		return value + (output + police - risk) / Math.Max(1, player.cities.Count);
	}

	private static Government BestGovernment(Player player, GameData game, bool war, out double gain, int? luxuryOverride = null) {
		var choices = player.GetAvailableGovernments(game);
		gain = 0;
		if (choices.Count == 0 || (choices.Count == 1 && choices[0] == player.government))
			return choices.FirstOrDefault();

		Government best = null;
		(bool solvent, long balance, double value) bestRank = default;
		bool currentSolvent = false;
		double currentValue = double.NegativeInfinity;
		foreach (var government in choices) {
			var forecast = Forecast(player, game, government, luxuryOverride);
			double value = GovernmentValue(player, game, government, war, forecast);
			bool solvent = forecast.Balance >= 0;
			if (government == player.government) {
				currentValue = value;
				currentSolvent = solvent;
			}
			// If every option runs a deficit, protect the army until
			// the next voluntary revolution. A well-funded treasury can
			// absorb a temporary loss without giving up a better government.
			long gap = Math.Min(0L, player.gold + (long)TurnsBetweenRevolutions * forecast.Balance);
			var rank = (solvent, gap, value);
			if (best == null || rank.CompareTo(bestRank) > 0) {
				bestRank = rank;
				best = government;
			}
		}
		// Restoring solvency takes priority over preferences and the
		// normal minimum improvement needed to justify a revolution.
		gain = bestRank.solvent && !currentSolvent ? double.PositiveInfinity : bestRank.value - currentValue;
		return best;
	}

	// Only commit to a war economy for a real invasion, not a distant war.
	internal static void ConsiderMobilization(Player player, GameData game) {
		if (player.isHuman || !player.CanMobilizeEconomy() || !PlayerRelationship.IsInAnyWar(player, game.players)
				|| !player.cities.Any(c => c.itemBeingProduced is UnitPrototype { ReceivesMobilizationBonus: true }))
			return;
		if (VictoryPlan.Evaluate(player, game).Aim is VictoryAim.Culture or VictoryAim.Space) return;
		if (player.cities.Any(c => c.location.GetTilesWithinRankDistance(2).Any(t =>
				Tile.IsTileValid(t) && player.tileKnowledge.isActiveTile(t) && t.unitsOnTile.Any(u =>
					!u.owner.isBarbarians && PlayerRelationship.AtWar(player, u.owner) && u.IsVisibleTo(player)
					&& u.IsLandUnit() && !u.IsLoaded() && u.CanAttack()))))
			player.MobilizeEconomy();
	}

	internal static void FinishRevolution(Player player, GameData game) {
		if (!player.government.transitionType || game.turn < player.inAnarchyUntilTurn)
			return;

		// Re-evaluate after anarchy: war, technologies and the army can change.
		var next = BestGovernment(player, game, PlayerRelationship.IsInAnyWar(player, game.players), out _);
		if (!player.AdoptGovernment(game, next))
			return;
		Log.Information("{Player} adopts {Government}", player, next.name);
	}

	private static int AnarchyExpenses(Player player, Government government) {
		var flows = player.AggregateFlows();
		int maintenance = government == player.government ? flows.maintenance
			: player.cities.Sum(c => c.MaintenanceCostsRaw(government));
		return maintenance + flows.toOtherCivs + player.TotalUnitsAllowedUnitsAndSupportCostRaw(government).Item3;
	}

	// After one agreement term, a war is no longer a short emergency.
	// Use the scenario's term, and ignore defeated opponents and barbarians.
	internal static bool ProlongedWar(Player player, GameData game) =>
		game.players.Any(other => other != player && !other.isBarbarians && !other.defeated
			&& player.playerRelationships.TryGetValue(other.id, out var relation) && relation.AtWar()
			&& game.turn - relation.warStartTurn >= Trade.DealDuration(game));

	// Losing the larger of the last two cities also loses its share of
	// the treasury. Protect one army payment in the surviving town.
	internal static long ArmyReserve(Player player, GameData game, int payroll, int recruits = 0, Government pending = null) {
		if (payroll == 0 && player.cities.Count != 2) return 0;
		if (!ProlongedWar(player, game)) return payroll;
		long reserve = 2L * payroll;
		if (player.isHuman || player.cities.Count != 2)
			return reserve;
		var major = player.cities.MaxBy(c => c.residents.Count);
		int remaining = player.cities.First(c => c != major).residents.Count;
		if (remaining <= 0 || major.residents.Count <= 2 * remaining || !CityTileAssignmentAI.FieldsOccupied(major))
			return reserve;
		// Losing a large city also removes its free support slots, even
		// when today's entire army still fits within the allowance.
		int after = player.TotalUnitsAllowedUnitsAndSupportCostRaw(pending ?? player.government, recruits, major).Item3;
		// The conqueror takes at most half the treasury of two cities, and less
		// if the city is small (see City.goldOnDestruction).
		return Math.Max(reserve, 2L * after);
	}

	// Protect the transition fund on both sides of AI trades. The government
	// changes at the start of our turn, before the next round of upkeep.
	internal static int SpendableGold(Player player, GameData game) {
		if (player.isHuman || player.government == null || player.cities.Count == 0)
			return player.gold;
		if (!player.government.transitionType) {
			int payroll = player.TotalUnitsAllowedUnitsAndSupportCost().Item3;
			return (int)Math.Max(0, player.gold - ArmyReserve(player, game, payroll));
		}
		long remaining = Math.Max(0, player.inAnarchyUntilTurn - game.turn);
		long reserve = remaining * Math.Max(0, AnarchyExpenses(player, player.government));
		// Free support during anarchy expires on adoption. Protect the
		// first normal bill when an invasion threatens local income.
		if (reserve < player.gold && PlayerRelationship.IsInAnyWar(player, game.players)
				&& player.cities.Any(CityTileAssignmentAI.FieldsOccupied)
				&& BestGovernment(player, game, true, out _) is Government next) {
			int support = player.TotalUnitsAllowedUnitsAndSupportCostRaw(next).Item3;
			reserve += ArmyReserve(player, game, support, pending: next);
		}
		return (int)Math.Max(0, player.gold - reserve);
	}

	// Preview the same jobs the governor would use to keep order without
	// luxury spending or the outgoing government's military police.
	private static int FoodDuringTransition(City city, Government transition, GameData game) {
		var player = city.owner;
		var original = (player.government, player.scienceRate, player.taxRate);
		var residents = city.residents.Select(r => (r, r.mood, r.hasImportedMood, r.citizenType, r.tileWorked)).ToList();
		try {
			player.government = transition;
			var entertainer = player.GetKnownSpecialists(game).MaxBy(t => t.Luxuries);
			if (entertainer != null) {
				foreach (var farmer in city.residents.Where(r => r.IsLaborer && r.tileWorked != Tile.NONE)
						.OrderBy(r => r.tileWorked.FoodYield(city).yield)) {
					if (city.RecalculateCitizenMoods(game) != City.Mood.Unhappy) break;
					farmer.citizenType = entertainer;
					farmer.tileWorked = Tile.NONE;
				}
			}
			return city.CurrentFoodYield();
		} finally {
			(player.government, player.scienceRate, player.taxRate) = original;
			foreach (var (r, mood, imported, job, tile) in residents)
				(r.mood, r.hasImportedMood, r.citizenType, r.tileWorked) = (mood, imported, job, tile);
		}
	}

	// Only wait when one more normal harvest can build up a useful reserve.
	// A full granary about to turn into population will not provide that buffer.
	internal static bool NeedsFoodBeforeRevolution(City city, Government transition, int turns, GameData game) {
		if (city.residents.Count <= 1 || city.isInCivilDisorder) return false;
		int growth = city.FoodGrowthPerTurn();
		if (growth <= 0 || city.foodStored + growth >= city.FoodNeededToGrow()) return false;

		int shortage = city.FoodConsumedPerTurn() - FoodDuringTransition(city, transition, game);
		return shortage > 0 && city.foodStored < (long)turns * shortage;
	}

	// Compare the expected benefit over one government cooldown with
	// the output forgone during the transition. Specialist income and
	// transfers do not disappear with ordinary tile commerce.
	internal static bool RecoversTransitionCost(Player player, double gain, int turns) {
		if (player.government.hasTilePenalty || !double.IsFinite(gain)) return true;
		long output = player.cities.Where(c => !c.isInCivilDisorder)
			.Sum(c => (long)c.UsefulTileCommerce() + c.CurrentProductionYield().useful);
		// Assess cash solvency separately. Temporary upkeep relief cannot
		// finish a building or replace the research turns lost in anarchy.
		return gain * player.cities.Count * TurnsBetweenRevolutions >= output * turns;
	}

	// Return the treasury target if we need to save up for a revolution.
	internal static int ConsiderRevolution(Player player, GameData game) =>
		ConsiderRevolution(player, game, out _);

	internal static int ConsiderRevolution(Player player, GameData game, out City stocking) {
		stocking = null;
		if (player.cities.Count == 0 || player.government.transitionType || player.IsInGA
				|| (player.inAnarchyUntilTurn > 0 && game.turn - player.inAnarchyUntilTurn < TurnsBetweenRevolutions))
			return 0;

		var anarchy = game.governments.Find(g => g.transitionType);
		if (anarchy == null)
			return 0;
		bool war = PlayerRelationship.IsInAnyWar(player, game.players);
		var best = BestGovernment(player, game, war, out double gain);
		if (best == null || best == player.government)
			return 0;
		if (gain < (player.IsReligious() ? 1 : 1.5))
			return 0;

		int turns = player.GetTurnsOfAnarchyForTransition(game, longest: true);
		// During anarchy luxury spending falls to zero. A government
		// preferred only under today's high rate may lose its advantage
		// before adoption. Don't postpone a rescue from insolvency.
		if (double.IsFinite(gain)) {
			// A lone citizen cannot starve. Larger empires should not
			// expose their population to an unprofitable transition.
			if ((player.cities.Count > 1 || player.cities[0].residents.Count > 1)
					&& !RecoversTransitionCost(player, gain, turns)) return 0;
			if (player.luxuryRate > 0 && BestGovernment(player, game, war, out _, 0) == player.government)
				return 0;
			// A newly pacified resident will eat again at the next harvest.
			// Avoid combining an avoidable revolution with active resistance.
			if (player.cities.Any(c => (c.RecentlyConquered(game) && c.ResisterCount() > 0)
					|| NeedsFoodBeforeRevolution(c, anarchy, turns, game)))
				return 0;
		}

		// Complete an imminent discovery before shutting down trade.
		var tech = game.GetTech(player.currentlyResearchedTech);
		if (tech != null && player.EstimateTurnsToResearch(game, tech) <= 1)
			return 0;

		// Ordinary commerce vanishes during anarchy. Cover ongoing obligations
		// even if the transition lasts the maximum allowed by the difficulty.
		int reserve = AnarchyExpenses(player, anarchy) * turns;
		if (player.gold < reserve)
			return reserve;

		// A town with no surplus cannot fill its granary by waiting.
		// Delay only if an actual field exchange buys another meal.
		if (double.IsFinite(gain)) {
			foreach (var city in player.cities) {
				if (city.residents.Count <= 1 || city.FoodGrowthPerTurn() != 0
						|| city.foodStored + 1 >= city.FoodNeededToGrow()) continue;
				int deficit = city.FoodConsumedPerTurn() - FoodDuringTransition(city, anarchy, game);
				if (city.foodStored >= (long)turns * deficit || !CityTileAssignmentAI.Stockpile(city, game)) continue;
				stocking = city;
				game.cityEconomyTrace?.Invoke(city, GameData.CityEvent.Stockpile);
				return 0;
			}
		}

		if (!player.BeginRevolution(game))
			return 0;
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
		// If a single town is setting the empire's luxury rate, see if a
		// local specialist can keep it happy without losing useful output.
		if (!player.isHuman && !player.government.transitionType && player.scienceRate == 0 && player.luxuryRate > 0)
			RebalanceExpenses(player, game, player.GetKnownSpecialists(game), emergency: false);
	}

	// The slider compares current income. Settlement precedes production,
	// so this turn's completions affect the next nine bills in a ten-turn plan.
	internal static int ResearchIncomeFloor(Player player, int reserve, int upfront = 0) {
		const int horizon = 10;
		var game = EngineStorage.gameData;
		int recruits = 0;
		long maintenance = 0;
		foreach (var city in player.cities) {
			if (city.isInCivilDisorder) continue;
			switch (city.itemBeingProduced) {
				case UnitPrototype u when u.requiresSupport && city.residents.Count > u.populationCost
						&& city.TurnsUntilProductionFinished() == 1:
					recruits++;
					break;
				case Building b when city.TurnsUntilProductionFinished() == 1:
					maintenance += city.AdditionalMaintenance(b);
					break;
			}
		}
		int current = player.TotalUnitsAllowedUnitsAndSupportCostRaw().Item3;
		int payroll = recruits == 0 ? current : player.TotalUnitsAllowedUnitsAndSupportCostRaw(player.government, recruits).Item3;
		long buffer = Math.Min(player.gold, ArmyReserve(player, game, payroll, recruits));
		// The current balance includes both sides of GPT deals. Each expiry
		// changes recurring costs starting with the following settlement.
		Span<long> changes = stackalloc long[horizon];
		changes.Clear();
		changes[1] = Math.Max(0, maintenance) + payroll - current;
		foreach (var relation in player.playerRelationships.Values) {
			foreach (var deal in relation.multiTurnDeals) {
				if (deal.dealSubType != DealSubType.GoldPerTurn) continue;
				int remaining = deal.TurnsRemaining(game.turn);
				if (remaining >= horizon) continue;
				if (deal.dealDetails == DealDetails.Inbound)
					changes[remaining] += deal.goldPerTurn;
				// Bundled shipments may renew automatically. Do not spend
				// those savings until the shipment has actually ended.
				else if (deal.dealDetails == DealDetails.Outbound && deal.supplyId == 0)
					changes[remaining] -= deal.goldPerTurn;
			}
		}

		// Savings later in the plan cannot pay an earlier bill. Preserve
		// the army buffer throughout and reach the revolution target by turn ten.
		long recurring = 0, costs = upfront;
		int floor = int.MinValue;
		for (int turn = 1; turn <= horizon; turn++) {
			recurring += changes[turn - 1];
			costs += recurring;
			long target = turn == horizon ? Math.Max(reserve, buffer) : buffer;
			floor = Math.Max(floor, (int)Math.Ceiling((target + costs - player.gold) / (double)turn));
		}
		return floor;
	}

	internal static void SetResearchBudget(Player player, GameData game, int reserve) {
		Tech tech = game.GetTech(player.currentlyResearchedTech);
		int available = 10 - player.luxuryRate;
		int bestRate = 0;
		int minIncome = 0;
		if (tech != null && !player.government.transitionType && player.cities.Count > 0) {
			// Save towards a planned revolution, otherwise keep at least ten
			// turns of runway. Break-even is safe even with an empty treasury.
			minIncome = ResearchIncomeFloor(player, reserve);
			int bestTurns = int.MaxValue;
			int bestIncome = int.MinValue;
			for (int rate = Math.Min(available, player.maxScienceRate); rate >= 0; rate--) {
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
		if (bestRate == 0 && !player.government.transitionType && !player.isHuman) {
			AssignEmergencySpecialists(player, game, tech != null, minIncome);
			if (tech != null && !player.isBarbarians && player.cities.Count > 0) {
				RestartResearch(player, game, reserve);
				// Use a temporary job only when no regular source of research
				// survived the budget check. Never spend taxes on this fallback.
				if (player.scienceRate == 0 && player.AggregateFlows().beakers == 0
						&& player.GetKnownSpecialists(game).Where(t => t.Research > 0).MaxBy(t => t.Research) is CitizenType scientist)
					TryAssignScientist(player, game, scientist, 0, ScientistSource.Temporary);
			}
		}
		if (player.luxuryRate > 0)
			foreach (var city in player.cities)
				city.RecalculateCitizenMoods(game);
	}

	private static bool AfterAnarchy(Player player, GameData game) =>
		player.inAnarchyUntilTurn > 0 && !player.government.transitionType
		&& game.turn - player.inAnarchyUntilTurn is >= 0 and < 10;

	// A full slider step for ten turns may be too expensive even
	// though a single turn is safe. Recheck after the next harvest.
	private static void RestartResearch(Player player, GameData game, int reserve) {
		bool recentPeace = player.playerRelationships.Values.Any(r => r.multiTurnDeals.Any(d =>
			d.dealSubType == DealSubType.Peace && d.dealDuration > 0 && game.turn - d.turnStartDeal is >= 0 and < 10));
		bool atWar = PlayerRelationship.IsInAnyWar(player, game.players);
		bool recovery = AfterAnarchy(player, game) || (recentPeace && !atWar);
		if (!recovery && atWar && player.cities.Any(CityTileAssignmentAI.FieldsOccupied)) return;
		var baseline = player.AggregateFlows();
		if (baseline.beakers > 0 || (!recovery && baseline.Netflows() < 0)) return;
		int available = 10 - player.luxuryRate;
		for (int rate = 1; rate <= Math.Min(player.maxScienceRate, available); ++rate) {
			player.scienceRate = rate;
			player.taxRate = available - rate;
			var trial = player.AggregateFlows();
			if (trial.beakers == 0) continue;
			int cost = baseline.Netflows() - trial.Netflows();
			// Outside recovery keep another installment and one extra
			// payroll in reserve, in addition to the normal ten-turn floor.
			int upfront = recovery ? cost : 2 * cost + baseline.unitSupport;
			if (cost > 0 && baseline.Netflows() >= ResearchIncomeFloor(player, reserve, upfront)
					&& player.cities.All(c => c.RecalculateCitizenMoods(game) != City.Mood.Unhappy))
				return;
			break;
		}
		player.scienceRate = 0;
		player.taxRate = available;
	}

	// Another player may have captured a city or broken a trade route
	// since we chose the sliders. Give up only the necessary research steps.
	internal static void CoverUnexpectedLoss(Player player, GameData game) {
		if (player.isHuman || player.isBarbarians || player.cities.Count == 0
				|| player.government.transitionType)
			return;
		if (player.gold + player.CalculateGoldPerTurn() >= 0)
			return;

		// An AI already at zero science may still have a spare worker.
		while (player.scienceRate > 0) {
			--player.scienceRate;
			++player.taxRate;
			if (player.scienceRate > 0 && player.gold + player.CalculateGoldPerTurn() >= 0)
				return;
		}
		AssignEmergencySpecialists(player, game, player.currentlyResearchedTech != null);
		// Only at settlement, after all ordinary options failed, allow a
		// well-stocked city to cover a single harvest from its stores.
		if (player.gold + player.CalculateGoldPerTurn() < 0
				&& !RebalanceExpenses(player, game, player.GetKnownSpecialists(game), emergency: true, useStores: true)
				&& player.PaysForDeficits(game)) {
			var fieldsOnly = new SpecialistPlan(game, useStores: true);
			CityTileAssignmentAI.CoverPayroll(player, game, fieldsOnly.FoodFloor);
		}
		if (FundLastGarrison(player, game))
			game.scenarioTrace?.Invoke(player, "fund-last-garrison");
	}

	// A newly relocated palace can leave the last city paying for a
	// courthouse that no longer saves any shields or trade. In a crisis,
	// keeping the garrison takes precedence over its propaganda resistance.
	internal static bool FundLastGarrison(Player player, GameData game) {
		if (player.cities.Count != 1 || player.luxuryRate != 0 || !PayrollAtRisk(player, game, turns: 1))
			return false;
		var city = player.cities[0];
		if (!city.IsCapital() || city.Governor != GovernorFocus.Manual || city.ResisterCount() > 0
				|| city.isInCivilDisorder) return false;

		long gap = -(long)player.gold - player.CalculateGoldPerTurn();
		foreach (var cb in city.constructed_buildings) {
			var b = cb.building;
			if (!ExpendableCourthouse(b) || city.ProductionQueue.OfType<Building>().Any(next => next.requiredBuilding == b)
					|| BuildingSales.WhyNot(game, player, city, b) != BuildingSales.Refusal.None)
				continue;
			int upkeep = city.MaintenanceOf(b);
			int proceeds = BuildingSales.Price(player, b);
			if (upkeep <= 0 || proceeds <= 0 || (long)proceeds + upkeep < gap) continue;
			return BuildingSales.Sell(game, player, city, b);
		}
		return false;
	}

	// Match the effects, since custom rules can give a courthouse other
	// services or use another name for a corruption-only improvement.
	private static bool ExpendableCourthouse(Building b) =>
		b.reducesCorruption && b.ToSaveBuilding().flags.All(f => f is SaveBuilding.Flag.ReducesCorruption or SaveBuilding.Flag.ResistantToPropaganda)
		&& b.wonderFlags.Count == 0 && b.unitProduced == null && b.tileModifier == null && b.onFinishedUnitProduction == null
		&& b.culturePerTurn == 0 && b.contentFacesInCity == 0 && b.contentFacesInAllCities == 0
		&& b.unhappyFacesInCity == 0 && b.unhappyFacesInAllCities == 0 && b.pollution == 0
		&& b.productionBonus == 0 && b.researchBonus == 0 && b.commerceBonus == 0 && b.luxuryBonus == 0
		&& b.combatDefenseBonus == null && b.navalDefenseBonus == null && b.bombardDefense == 0
		&& b.navalBombardDefense == 0 && b.navalPower == 0 && b.airPower == 0;

	// A conquered empire can have more paid workers than it has fields.
	// Retire at most one redundant civilian before upkeep takes a random
	// unit. Keep at least two workers per city and one on each landmass.
	internal static MapUnit SurplusWorker(Player player) {
		if (player.isHuman || player.isBarbarians || player.cities.Count == 0
				|| player.government.transitionType || player.scienceRate > 0)
			return null;
		var budget = player.AggregateFlows();
		if (budget.unitSupport <= 0 || player.gold + 5L * budget.Netflows() >= 0)
			return null;

		var workers = player.units.Where(u => u.unitType.isWorker && !u.unitType.isSettler
			&& u.RequiresSupport() && !u.IsLoaded() && u.unitType.actions.Contains(UnitAction.Disband)
			&& !u.unitType.isKing && !u.unitType.isLeader && u.flagOrigin == null && !u.unitType.isFlag
			&& u.unitType.capacity == 0 && u.unitType.attack == 0 && u.unitType.defense == 0).ToList();
		// For an imminent shortfall, include the local work capacity of
		// captives, but retain a paid worker on each occupied landmass.
		bool crisis = player.gold + budget.Netflows() < 0 && player.PaysForDeficits(EngineStorage.gameData);
		bool CanSpare(MapUnit worker) {
			int land = worker.location.continent;
			int local = workers.Count(u => u.location.continent == land);
			if (local < 2) return false;
			if (workers.Count > 2 * player.cities.Count) return true;
			if (!crisis) return false;
			int towns = player.cities.Count(c => c.location.continent == land);
			float captiveWork = player.units.Where(u => u.unitType.isWorker && u.IsCaptive()
				&& !u.IsLoaded() && u.location.continent == land && u.location.IsLand()).Sum(u => u.workerSpeed());
			return captiveWork > 0 && (local - 1) * worker.workerSpeed() + captiveWork >= 2 * towns * worker.workerSpeed();
		}
		return workers.Where(u => u.WorkerJob == null && !(u.path?.PathLength() > 0)
				&& u.currentAI is null or WorkerAI { HasNoPlan: true }
				&& u.settlementTarget == null && u.location.IsLand()
				&& CanSpare(u))
			.OrderByDescending(u => u.location.cityAtTile?.owner == player)
			.ThenBy(u => u.unitType.shieldCost).FirstOrDefault();
	}

	// Retire one outclassed regular at home when the peacetime economy
	// cannot sustain its payroll. Keep two defenders and all military police.
	internal static MapUnit SurplusGarrison(Player player, GameData game) {
		if (player.isHuman || player.isBarbarians || player.cities.Count == 0
				|| player.government.transitionType || player.campaign != null
				|| player.scienceRate > 0 || PlayerRelationship.IsInAnyWar(player, game.players))
			return null;
		var budget = player.AggregateFlows();
		if (budget.unitSupport <= 0 || budget.Netflows() >= 0 || player.gold + 5L * budget.Netflows() >= 0)
			return null;

		MapUnit best = null;
		foreach (var city in player.cities) {
			var guards = city.location.unitsOnTile.Where(u => u.owner == player && !u.IsLoaded()
				&& u.CanDefendOnLand() && !u.IsArmy() && !u.unitType.isKing).ToList();
			if (guards.Count < 3 || guards.Count(u => u.unitType.attack > 0) <= player.government.militaryPoliceLimit
					|| city.location.GetTilesWithinRankDistance(2).Any(t => player.tileKnowledge.isActiveTile(t)
						&& t.unitsOnTile.Any(u => u.owner != player && u.IsVisibleTo(player) && u.CanAttack())))
				continue;
			foreach (var guard in guards) {
				var type = guard.unitType;
				if (!guard.RequiresSupport() || type.isWorker || type.isSettler || type.isLeader || type.capacity > 0
						|| type.bombard > 0 || type.nuclearWeapon || type.cruiseMissile || type.attack <= 0
						|| (type.startsGoldenAge && !player.HasHadGA) || guard.hasAttackedThisTurn
						|| guard.path?.PathLength() > 0 || guard.settlementTarget != null
						|| guard.experienceLevel.baseHitPoints > game.defaultExperienceLevel.baseHitPoints)
					continue;
				if (guards.Any(u => u.unitType.defense > type.defense && u.unitType.attack >= type.attack
						&& u.unitType.movement >= type.movement)
						&& (best == null || type.shieldCost < best.unitType.shieldCost))
					best = guard;
			}
		}
		return best;
	}

	// A battery cannot take a city by itself. Before issuing fire orders,
	// trim a spare gun if there is no assault force nearby.
	// Keep a pair, and never divert artillery from a home defense.
	internal static MapUnit SurplusSiegeGun(Player player, GameData game) {
		if (player.luxuryRate > 0 || !PayrollAtRisk(player, game)) return null;
		// A last city facing an immediate default may also give up one
		// veteran from a stranded battery, but never the highest rank.
		var veteran = game.GetExperienceLevelAfter(game.defaultExperienceLevel);
		bool desperate = player.cities.Count == 1 && veteran != null
			&& game.GetExperienceLevelAfter(veteran) != null && player.gold + player.CalculateGoldPerTurn() < 0;
		return player.units.Where(u => LandWarAI.IsArtillery(u.unitType) && !u.IsLoaded() && !u.IsCombatUnit())
			.GroupBy(u => u.location)
			.Where(group => group.Count() > 2 && !group.Key.HasCity() && !group.Key.HasFortress
				&& !ScenarioAI.ScoresForHolding(group.Key)
				&& !player.cities.Any(c => group.Key.RankDistanceTo(c.location) <= 4)
				&& !player.units.Any(u => u.IsLandUnit() && u.IsCombatUnit()
					&& group.Key.RankDistanceTo(u.location) <= 4))
			.SelectMany(group => group)
			.Where(u => CanRetire(u, game, desperate ? veteran : null) && !u.unitType.isLandBombardmentLethal)
			.OrderBy(u => u.experienceLevel == veteran).ThenBy(u => u.unitType.bombard).ThenBy(u => u.unitType.shieldCost).FirstOrDefault();
	}

	// Prefer an idle scout to a random loss only if this turn's bill
	// cannot be paid. Keep active exploration and scenario objectives.
	internal static MapUnit IdleScout(Player player, GameData game, HashSet<MapUnit> assigned) {
		if (!PayrollAtRisk(player, game, turns: 1)) return null;
		return player.units.FirstOrDefault(u => !assigned.Contains(u) && !u.IsLoaded() && u.IsLandUnit()
			&& u.location.IsLand() && !u.IsCombatUnit() && u.unitType.bombard == 0 && u.canExplore()
			&& !ScenarioAI.ScoresForHolding(u.location) && !u.location.HasFortress && CanRetire(u, game));
	}

	private static bool PayrollAtRisk(Player player, GameData game, long turns = 5) {
		if (player.isHuman || player.isBarbarians || player.cities.Count == 0
				|| player.government.transitionType || player.scienceRate > 0 || !player.PaysForDeficits(game))
			return false;
		var budget = player.AggregateFlows();
		return budget.unitSupport > 0 && player.gold + turns * budget.Netflows() < 0;
	}

	private static bool CanRetire(MapUnit unit, GameData game, ExperienceLevel extraRank = null, bool emptyTransport = false) {
		var type = unit.unitType;
		return unit.currentAI == null && !unit.hasAttackedThisTurn && !(unit.path?.PathLength() > 0)
			&& unit.settlementTarget == null && unit.WorkerJob == null && unit.flagOrigin == null
			&& unit.RequiresSupport() && type.actions.Contains(UnitAction.Disband)
			&& !unit.IsArmy() && !type.isLeader && !type.isKing && !type.isFlag && !type.isWorker && !type.isSettler
			&& (type.capacity == 0 || (emptyTransport && unit.IsEmpty())) && !unit.IsMissile() && !type.immobile
			&& (!type.startsGoldenAge || unit.owner.HasHadGA)
			&& (unit.experienceLevel.baseHitPoints <= game.defaultExperienceLevel.baseHitPoints || unit.experienceLevel == extraRank);
	}

	// After a change in support allowances, a large rear garrison can
	// drain the treasury before the next technology. Release at most
	// one idle regular per turn and preserve the city's police strength.
	internal static MapUnit SurplusReserve(Player player, GameData game, HashSet<MapUnit> assigned) {
		// A small empire with a large idle army needs time to shrink it one
		// regular at a time. Keep small garrisons until the bill is due.
		bool recovering = AfterAnarchy(player, game);
		bool smallEmpire = player.cities.Count <= 2;
		if (!PayrollAtRisk(player, game, turns: recovering ? 10 : smallEmpire ? 5 : 1)) return null;
		foreach (var city in player.cities) {
			var units = city.location.unitsOnTile;
			if (units.Count < 4 || city.id == player.campaign?.Muster || GarrisonAI.AtRisk(city)
					|| ScenarioAI.ScoresForHolding(city.location) || city.RecentlyConquered(game)
					|| units.Any(u => u.owner == player && u.flagOrigin != null)) continue;
			int settlers = units.Count(u => u.owner == player && u.unitType.isSettler);
			if (settlers > 0 && !smallEmpire) continue;
			var guards = units.Where(u => GarrisonAI.Guard(u, player) && GarrisonAI.Regular(u.unitType)
				&& u.unitType.attack > 0 && !assigned.Contains(u)).ToList();
			int minimum = !recovering && player.gold + player.CalculateGoldPerTurn() >= 0 ? 6 : 3;
			if (guards.Count <= minimum + settlers
					|| Resistance.PoliceUnits(city) <= player.government.militaryPoliceLimit + settlers) continue;
			var spare = guards.Where(u => CanRetire(u, game) && guards.Any(v => v != u && v.unitType == u.unitType))
				.OrderBy(u => u.unitType.shieldCost).FirstOrDefault();
			if (spare != null) {
				game.scenarioTrace?.Invoke(player, recovering ? "reserve-adoption" : "reserve-emergency");
				return spare;
			}
		}
		return null;
	}

	// Two idle ferries in the same port are interchangeable only if
	// the remaining one can carry as much and reach the same waters.
	internal static MapUnit SurplusTransport(Player player, GameData game, HashSet<MapUnit> assigned) {
		if (player.campaign != null || !PayrollAtRisk(player, game) || player.cities.Count > 2) return null;
		foreach (var city in player.cities) {
			var idle = city.location.unitsOnTile.Where(u => u.owner == player && !assigned.Contains(u)
				&& NavalWarAI.Transport(u.unitType) && u.IsEmpty() && u.currentAI == null
				&& !u.hasAttackedThisTurn && !(u.path?.PathLength() > 0)).ToList();
			if (idle.Count < 2 || city.location.unitsOnTile.Any(u => u.owner == player
					&& (u.unitType.isSettler || u.flagOrigin != null))) continue;
			foreach (var ship in idle) {
				if (idle.Any(u => u != ship && u.unitType == ship.unitType)
						&& CanRetire(ship, game, emptyTransport: true))
					return ship;
			}
		}
		return null;
	}

	// After losing a beachhead, reinforcements can be marooned without
	// a ship. Prefer one idle regular over a random payroll loss.
	internal static MapUnit SurplusDetachment(Player player, GameData game, HashSet<MapUnit> assigned) {
		if (!PayrollAtRisk(player, game) || player.units.Any(u => NavalWarAI.Transport(u.unitType))
				|| player.cities.Any(c => c.itemBeingProduced is UnitPrototype ship && NavalWarAI.Transport(ship)))
			return null;

		MapUnit best = null;
		foreach (var stack in player.units.Where(u => !u.IsLoaded() && u.CanDefendOnLand()).GroupBy(u => u.location)) {
			Tile tile = stack.Key;
			if (stack.Count() <= 2 || tile.HasCity() || tile.HasFortress || ScenarioAI.ScoresForHolding(tile)
					|| player.cities.Any(c => c.location.continent == tile.continent)
					|| tile.unitsOnTile.Any(u => u.owner == player && (u.unitType.isSettler || u.flagOrigin != null))
					|| tile.GetTilesWithinRankDistance(3).Any(t => Tile.IsTileValid(t) && player.tileKnowledge.isActiveTile(t)
						&& (t.HasCity() || t.unitsOnTile.Any(u => u.owner != player && u.IsVisibleTo(player)))))
				continue;
			foreach (var unit in stack) {
				if (assigned.Contains(unit) || !CanRetire(unit, game))
					continue;
				if (best == null || unit.unitType.shieldCost < best.unitType.shieldCost)
					best = unit;
			}
		}
		return best;
	}

	// At maximum taxes try to avert a forced sale or disbandment. Otherwise
	// a scientist can keep research going within the planned budget.
	private static void AssignEmergencySpecialists(Player player, GameData game, bool researching, int minIncome = 0) {
		var flows = player.AggregateFlows();
		int shortfall = -player.gold - flows.Netflows();
		var options = player.GetKnownSpecialists(game);
		if (shortfall > 0 && RebalanceExpenses(player, game, options, emergency: true))
			return;
		// If the next two payrolls would exhaust the treasury, use
		// spare jobs before the forced sale. Do not draw down food stores.
		if (shortfall <= 0 && flows.unitSupport > 0 && flows.beakers == 0
				&& player.gold + 2L * flows.Netflows() < 0 && !player.isBarbarians) {
			var plan = new SpecialistPlan(game);
			if (plan.CollectTaxes(player, options.Where(t => t.Taxes > 0).MaxBy(t => t.Taxes), recurring: true))
				flows = player.AggregateFlows();
			else
				plan.RollBack();
		}
		if (researching && flows.beakers == 0) {
			var scientist = options.Where(t => t.Research > 0).MaxBy(t => t.Research);
			if (scientist == null || TryAssignScientist(player, game, scientist, 0, ScientistSource.Free)) return;
			// A slider step can cost more than one collector. Only spend a
			// recurring surplus after protecting payroll and the revolution fund.
			int spare = flows.Netflows() - Math.Max(0, minIncome);
			if (spare > 0 && TryAssignScientist(player, game, scientist, spare, ScientistSource.Collector)) return;
			if (spare >= 0)
				TryAssignScientist(player, game, scientist, spare, ScientistSource.Field);
		}
	}

	// At zero science evaluate lower luxury rates from the same assignments.
	// Only spend growth or specialist research to prevent a forced loss.
	private static bool RebalanceExpenses(Player player, GameData game, List<CitizenType> options, bool emergency, bool useStores = false) {
		var baseline = emergency ? default : player.AggregateFlows();
		var entertainer = options.Where(t => t.Luxuries > 0).MaxBy(t => t.Luxuries);
		var collector = options.Where(t => t.Taxes > 0).MaxBy(t => t.Taxes);
		int originalRate = player.luxuryRate;
		var plan = new SpecialistPlan(game, useStores);
		for (int rate = emergency ? originalRate : originalRate - 1; rate >= 0; --rate) {
			player.luxuryRate = rate;
			player.taxRate = 10 - rate;
			if (player.cities.All(city => plan.KeepOrder(city, entertainer, emergency))) {
				if (emergency) {
					if (plan.CollectTaxes(player, collector))
						return true;
					// Try extra commerce at this rate, sharing the original food
					// reserve with specialists. Roll back both if it falls short.
					if (useStores && player.PaysForDeficits(game) && (plan.HasChanges || rate != originalRate)
							&& CityTileAssignmentAI.CoverPayroll(player, game, plan.FoodFloor))
						return true;
				} else {
					var candidate = player.AggregateFlows();
					if (candidate.Netflows() > baseline.Netflows() && candidate.beakers >= baseline.beakers)
						return true;
				}
			}
			plan.RollBack();
		}
		player.luxuryRate = originalRate;
		player.taxRate = 10 - originalRate;
		foreach (var city in player.cities)
			city.RecalculateCitizenMoods(game);
		return false;
	}

	// When production goes straight to the treasury, shield losses
	// matter only through the gold the city actually converts.
	internal static bool ProducingWealth(City city) => city.itemBeingProduced is Inflow inflow
		&& inflow.localYield.Count == 1 && inflow.localYield[0].yieldType == InflowYield.commerce;

	private static int Revenue(City city) {
		var income = city.CurrentCommerceYield();
		return income.taxes + income.wealth;
	}

	// Trial assignments touch both the resident and the field. Undo in
	// reverse order since a new entertainer may also be tried as a taxman.
	private sealed class SpecialistPlan(GameData game, bool useStores = false) {
		// Keep two more turns in reserve and never deepen an existing
		// shortage. Use the same floor for entertainers and collectors.
		private readonly Dictionary<City, int> foodFloors = new();
		public int FoodFloor(City city) {
			if (!foodFloors.TryGetValue(city, out int floor)) {
				int surplus = city.FoodGrowthPerTurn();
				floor = surplus < 0 ? surplus : useStores ? -(city.foodStored / 3) : 0;
				foodFloors[city] = floor;
			}
			return floor;
		}

		private readonly Stack<(CityResident resident, Tile tile, CitizenType job)> changes = new();

		public bool HasChanges => changes.Count > 0;

		public void Assign(CityResident resident, CitizenType job) {
			changes.Push((resident, resident.tileWorked, resident.citizenType));
			if (resident.tileWorked != Tile.NONE)
				resident.tileWorked.personWorkingTile = null;
			resident.tileWorked = Tile.NONE;
			resident.citizenType = job;
		}

		public void Undo() {
			var (resident, tile, job) = changes.Pop();
			resident.citizenType = job;
			resident.tileWorked = tile;
			if (tile != Tile.NONE)
				tile.personWorkingTile = resident;
			resident.city.RecalculateCitizenMoods(game);
		}

		public void RollBack() {
			orderCostShield.Clear();
			while (changes.Count > 0)
				Undo();
		}

		private readonly HashSet<City> orderCostShield = new();

		private bool CanSpareShield(City city, int shields) =>
			useStores && city.owner.PaysForDeficits(game) && shields > 1 && !orderCostShield.Contains(city)
			&& (city.itemBeingProduced is UnitPrototype || city.itemBeingProduced is Building b
				&& !b.IsGreatWonder() && !b.isSmallWonder && b.spaceshipPart == null)
			&& city.TurnsUntilProductionFinished() > 1;

		public bool KeepOrder(City city, CitizenType entertainer, bool emergency) {
			if (city.RecalculateCitizenMoods(game) != City.Mood.Unhappy)
				return true;
			if (entertainer == null || city.Governor != GovernorFocus.Manual || city.isInCivilDisorder)
				return false;
			int shields = city.CurrentProductionYield().useful;
			int food = emergency ? FoodFloor(city) : city.FoodGrowthPerTurn();
			bool spareShield = CanSpareShield(city, shields);
			foreach (var resident in city.residents.Where(r => !r.isResisting && r.citizenType.Luxuries < entertainer.Luxuries)
					.OrderBy(r => r.tileWorked == Tile.NONE ? r.citizenType.Taxes : r.tileWorked.CommerceYield(city).yield)) {
				Assign(resident, entertainer);
				int cost = shields - city.CurrentProductionYield().useful;
				if (city.FoodGrowthPerTurn() < food
						|| (cost > 0 && !(cost == 1 && spareShield && city.FoodGrowthPerTurn() >= 0))) {
					Undo();
					continue;
				}
				if (city.RecalculateCitizenMoods(game) != City.Mood.Unhappy) {
					if (cost > 0) orderCostShield.Add(city);
					return true;
				}
			}
			return false;
		}

		public bool CollectTaxes(Player player, CitizenType collector, bool recurring = false) {
			int available = recurring ? 0 : player.gold;
			int needed = -available - player.CalculateGoldPerTurn();
			if (needed <= 0)
				return true;
			if (collector == null)
				return false;
			foreach (var city in player.cities.OrderByDescending(c => c.corruption)) {
				if (city.Governor != GovernorFocus.Manual || city.isInCivilDisorder)
					continue;
				// A hungry town can change an existing specialist's job without
				// losing another meal. Never deepen an existing shortage.
				int foodFloor = recurring ? city.FoodGrowthPerTurn() : FoodFloor(city);
				int shields = city.CurrentProductionYield().useful;
				// On the last attempt, one shield is cheaper than a forced
				// loss. Only allow it to close the entire outstanding gap.
				bool spareShield = CanSpareShield(city, shields);
				foreach (var resident in city.residents.Where(r => !r.isResisting && r.citizenType != collector)
						.OrderBy(r => r.tileWorked == Tile.NONE ? 0 : r.tileWorked.CommerceYield(city).yield)) {
					int taxes = Revenue(city);
					Assign(resident, collector);
					int gain = Revenue(city) - taxes;
					int cost = shields - city.CurrentProductionYield().useful;
					if (gain <= 0 || city.FoodGrowthPerTurn() < foodFloor
							|| (cost > 0 && !ProducingWealth(city) && !(cost == 1 && spareShield && gain >= needed && city.FoodGrowthPerTurn() >= 0))
							|| city.RecalculateCitizenMoods(game) == City.Mood.Unhappy) {
						Undo();
						continue;
					}
					needed -= gain;
					if (needed <= 0)
						return available + player.CalculateGoldPerTurn() >= 0;
				}
			}
			return false;
		}
	}

	private enum ScientistSource { Free, Collector, Field, Temporary }

	private static bool TryAssignScientist(Player player, GameData game, CitizenType specialist, int spare, ScientistSource source) {
		var plan = new SpecialistPlan(game);
		foreach (var city in player.cities.OrderByDescending(c => c.corruption)) {
			int surplus = city.FoodGrowthPerTurn();
			bool hungry = surplus < 0;
			bool temporary = source == ScientistSource.Temporary;
			if (city.isInCivilDisorder || (hungry && (!temporary || city.foodStored + surplus < 0)))
				continue;
			if (city.CanGrowPopulationBy(1, game))
				surplus = source == ScientistSource.Field || temporary ? Math.Max(0, surplus - 1) : 0;
			int taxes = Revenue(city);
			int shields = city.CurrentProductionYield().useful;
			foreach (var resident in city.residents) {
				var tile = resident.tileWorked;
				if (resident.isResisting) continue;
				if (hungry) {
					// Change only an existing specialist. Keep every farm.
					if (tile != Tile.NONE || (resident.citizenType.Luxuries <= 0 && resident.citizenType.Taxes <= 0)) continue;
				} else if (source == ScientistSource.Field || temporary) {
					if (tile == Tile.NONE || tile.FoodYield(city).yield > surplus) continue;
				} else if (source == ScientistSource.Collector) {
					if (tile != Tile.NONE || resident.citizenType.Taxes <= 0) continue;
				} else if (tile == Tile.NONE ? resident.citizenType.Luxuries <= 0 : tile.FoodYield(city).yield > surplus)
					continue;
				plan.Assign(resident, specialist);
				int gain = Revenue(city) - taxes;
				// Excess shields are discarded on completion. A scientist can
				// use them only if this harvest still finishes the project.
				int output = city.CurrentProductionYield().useful;
				bool finishes = temporary && output > 0 && city.itemBeingProduced is Building or UnitPrototype
					&& city.TurnsUntilProductionFinished() == 1;
				if (gain >= -spare && (output >= shields || finishes || (temporary && ProducingWealth(city)))
						&& city.RecalculateCitizenMoods(game) != City.Mood.Unhappy)
					return true;

				plan.Undo();
			}
		}
		return false;
	}
}
