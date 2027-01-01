using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;

namespace C7Engine.AI;

public static class CityTileAssignmentAI {
	public static int DesiredFoodSurplusPerTurn = 2;
	private const int ShieldWeight = 50;
	private const int CommerceWeight = 30;

	// City buildings can change the relative value of two otherwise identical
	// tiles. Evaluate each square once per assignment pass, including the port,
	// offshore platform and wonder effects.
	private readonly record struct Output(Tile Tile, int Food, int Shields, int Commerce) {
		public double Score(int targetFood, GovernorFocus focus, bool capped = false, CityRole role = CityRole.Balanced) {
			int usefulFood = capped ? Math.Min(Math.Max(0, targetFood), Food) : Food;
			int score = usefulFood * 40 + Shields * ShieldWeight + Commerce * CommerceWeight;
			score += focus switch {
				GovernorFocus.Growth => 80 * usefulFood,
				GovernorFocus.Production => 80 * Shields,
				GovernorFocus.Commerce => 80 * Commerce,
				_ => 0
			};
			score += role switch {
				CityRole.Growth => 30 * usefulFood,
				CityRole.Production => 25 * Shields,
				CityRole.Trade or CityRole.Research => 25 * Commerce,
				_ => 0
			};
			return score / Math.Pow(2, Math.Max(0, targetFood - Food));
		}
	}

	// Workers can also compare unclaimed tiles outside a city.
	public static double CalculateTileYieldScore(Tile t, int targetFoodAmount, Player player, GovernorFocus focus = GovernorFocus.Manual) =>
		new Output(t, t.FoodYield(player).yield, t.ProductionYield(player).yield, t.CommerceYield(player).yield)
			.Score(targetFoodAmount, focus);

	private static Output Evaluate(Tile t, City city) =>
		new(t, t.FoodYield(city).yield, t.ProductionYield(city).yield, t.CommerceYield(city).yield);

	private static List<Output> AvailableTiles(City city) => city.GetWorkableTiles()
		.Where(t => t.personWorkingTile == null)
		.Select(t => Evaluate(t, city)).ToList();

	public static void AssignNewCitizenToTile(GameData gameData, CityResident newResident, bool manageMoods = false, int totalResidents = 0) =>
		Assign(gameData, newResident, manageMoods, totalResidents, AvailableTiles(newResident.city), DomesticAI.RoleFor(newResident.city));

	internal static void Reassign(GameData game, City city, List<CityResident> workers, bool manageMoods, CityRole role) {
		var tiles = AvailableTiles(city);
		foreach (var worker in workers) {
			city.AddCitizen(worker);
			Assign(game, worker, manageMoods, workers.Count, tiles, role);
		}
		if (manageMoods) {
			AvoidUnsustainableGrowth(game, city, tiles);
			AssignSpecialists(game, city, workers, role);
		}
	}

	private static void Assign(GameData game, CityResident resident, bool manageMoods, int totalResidents, List<Output> tiles, CityRole role) {
		City city = resident.city;
		int needed = FoodNeeded(city, totalResidents);
		int target = needed + FoodSurplusTarget(city, totalResidents);
		// In a food-poor town, one spare food with no remaining farm
		// would simply grow a citizen who starves the following turn.
		// Prefer a productive alternative unless growth was requested.
		if (manageMoods && city.Governor != GovernorFocus.Growth && needed == 0 && target > 0
				&& city.residents.Count - city.ResisterCount() == totalResidents
				&& tiles.Where(t => t.Tile.personWorkingTile == null).Sum(t => Math.Max(0, t.Food)) < city.FoodPerCitizen)
			target = 0;
		Tile best = Tile.NONE;
		int bestFood = 0;
		double bestScore = 0;
		foreach (var tile in tiles) {
			if (tile.Tile.personWorkingTile != null)
				continue;
			// Cover subsistence before optimizing surplus, shields and trade.
			// A production focus must not choose mines over the last food source.
			int food = Math.Min(Math.Max(0, needed), tile.Food);
			double score = tile.Score(target, city.Governor, capped: target == needed, role: role);
			if (food > bestFood || (food == bestFood && score > bestScore)) {
				best = tile.Tile;
				bestScore = score;
				bestFood = food;
			}
		}

		if (best != Tile.NONE) {
			Work(resident, best);
		} else {
			resident.citizenType = city.owner.GetKnownSpecialists(game).MaxBy(t => t.Luxuries) ?? resident.citizenType;
		}

		// During a full reassignment later workers can still add luxury
		// income. Judge order only once the whole population is in place.
		if (city.residents.Count - city.ResisterCount() < totalResidents)
			return;
		if (city.RecalculateCitizenMoods(game) != City.Mood.Unhappy || !manageMoods)
			return;

		var entertainer = city.owner.GetKnownSpecialists(game).MaxBy(t => t.Luxuries);
		if (entertainer == null)
			return;
		// If a worker has to leave a tile, minimize the resulting food deficit.
		do {
			int balance = -FoodNeeded(city, totalResidents);
			var replacement = city.residents.Where(r => r.tileWorked != Tile.NONE)
				.MinBy(r => {
					var tile = Evaluate(r.tileWorked, city);
					return (Math.Max(0, tile.Food - balance), tile.Score(0, city.Governor, role: role));
				});
			if (replacement == null)
				return;
			replacement.tileWorked.personWorkingTile = null;
			replacement.tileWorked = Tile.NONE;
			replacement.citizenType = entertainer;
			// Losing a worked tile can also cost luxury income. Once all
			// workers are placed, recheck the whole town after each change.
		} while (city.RecalculateCitizenMoods(game) == City.Mood.Unhappy
			&& (!city.owner.isHuman || city.Governor != GovernorFocus.Manual));
	}

	// With one spare food and no unworked food left, the next citizen
	// would immediately put the town in deficit. Fill the granary first,
	// then try to hold at break-even until a new field becomes available.
	private static void AvoidUnsustainableGrowth(GameData game, City city, List<Output> tiles) {
		if (city.owner.isHuman || city.Governor != GovernorFocus.Manual || city.owner.isBarbarians
				|| city.itemBeingProduced?.populationCost > 0 || city.ResisterCount() > 0
				|| city.foodStored != city.FoodNeededToGrow() - 1 || !city.CanGrowPopulationBy(1, game)
				|| city.FoodGrowthPerTurn() != 1 || tiles.Any(t => t.Tile.personWorkingTile == null && t.Food > 0))
			return;

		// Do not empty the food box on a growth tick just to lose the new
		// resident next turn. On the final harvest normal yields resume soon.
		if (city.owner.government.transitionType && (city.HasGranary() || city.owner.inAnarchyUntilTurn - game.turn <= 1))
			return;
		var field = tiles.Where(t => t.Food == 1 && t.Tile.personWorkingTile != null)
			.OrderBy(t => t.Score(0, city.Governor)).FirstOrDefault().Tile;
		if (field == null)
			return;
		var worker = field.personWorkingTile;
		var specialist = city.owner.GetKnownSpecialists(game).MaxBy(t => t.Luxuries);
		if (specialist == null)
			return;
		var original = worker.citizenType;
		field.personWorkingTile = null;
		worker.tileWorked = Tile.NONE;
		worker.citizenType = specialist;
		if (city.RecalculateCitizenMoods(game) == City.Mood.Unhappy) {
			worker.citizenType = original;
			Work(worker, field);
			city.RecalculateCitizenMoods(game);
		} else if (city.owner.government.transitionType)
			game.scenarioTrace?.Invoke(city.owner, "transition-growth");
	}

	// Recheck each entertainer against the whole population. Keep those
	// needed for order and give the others a job available under current techs.
	private static void AssignSpecialists(GameData game, City city, List<CityResident> workers, CityRole role) {
		if (!workers.Any(r => !r.citizenType.IsDefaultCitizen))
			return;
		var options = city.owner.GetKnownSpecialists(game);
		bool treasuryLow = city.owner.gold < 5 * city.owner.cities.Count;
		bool researching = city.owner.currentlyResearchedTech != null;
		bool building = city.itemBeingProduced is Building && !city.owner.government.transitionType;
		int Value(CitizenType type) =>
			type.Taxes * (treasuryLow || role == CityRole.Trade || city.Governor == GovernorFocus.Commerce ? 3 : 1)
			+ (researching ? type.Research * (role == CityRole.Research ? 2 : 1) : 0)
			+ (building ? type.Construction * (role == CityRole.Production || city.Governor == GovernorFocus.Production ? 4 : 2) : 0);
		var preferred = options.MaxBy(Value);
		if (preferred == null || Value(preferred) <= 0)
			return;
		foreach (var resident in workers.Where(r => !r.citizenType.IsDefaultCitizen)) {
			var original = resident.citizenType;
			resident.citizenType = preferred;
			if (city.RecalculateCitizenMoods(game) == City.Mood.Unhappy) {
				resident.citizenType = original;
				city.RecalculateCitizenMoods(game);
				break;
			}
		}
	}

	// Check the city's own fields, including those no longer available
	// for assignment. Do not plan around an unseen enemy.
	internal static bool FieldsOccupied(City city) =>
		city.GetWorkableTiles(includeOccupied: true).Any(t => city.owner.tileKnowledge.isActiveTile(t)
			&& MapUnit.HasHostileUnits(t, city.owner));

	// One quelling round is an upper bound, not another resistance roll.
	internal static int PotentialReturns(City city, GameData game) {
		int resisting = city.ResisterCount();
		return resisting == 0 ? 0 : Math.Min(resisting, Resistance.QuellingUnits(city) * Resistance.ResidentsPerUnit(city.owner, game));
	}

	// Ignore moods to detect shortages even perfect assignments cannot
	// solve. An extra field must beat the weakest one it would displace.
	internal static (int deficit, int displaced) HarvestLimit(City city, int workers) {
		var best = city.GetWorkableTiles().Where(t => t.personWorkingTile == null || t.personWorkingTile.city == city)
			.Select(t => t.FoodYield(city).yield).OrderDescending().Take(workers).ToList();
		int need = workers * city.FoodPerCitizen - city.location.FoodYield(city).yield;
		return (need - best.Sum(), workers > 0 && best.Count == workers ? best[^1] : 0);
	}

	// Plan after this turn's quelling roll. The next group to resume
	// eating may have no usable fields. Bank a real surplus before then.
	internal static bool PrepareForReturningResidents(City city, GameData game) {
		if (city.owner.isHuman || city.owner.isBarbarians || !city.RecentlyConquered(game)
				|| city.Governor != GovernorFocus.Manual || city.isInCivilDisorder) return false;
		int returning = PotentialReturns(city, game);
		if (returning == 0) return false;
		int balance = city.FoodGrowthPerTurn();
		int stored = city.foodStored + balance;
		// This harvest's closing stock must also cover the existing
		// shortfall when the returning residents eat next turn.
		if (stored < 0 || stored + Math.Min(0, balance) >= returning * city.FoodPerCitizen) return false;
		if (TryImproveHarvest(city, game, HarvestPolicy.Stockpile)) return true;

		// A field may be vacant even when no farmer can improve their
		// yield. Check if a specialist can work it until resistance ends.
		if (!city.residents.Any(r => !r.isResisting && r.tileWorked == Tile.NONE)) return false;
		var before = city.owner.AggregateFlows();
		int shields = city.CurrentProductionYield().useful;
		bool CanSpareSpecialist() {
			if (city.foodStored + city.FoodGrowthPerTurn() >= city.FoodNeededToGrow()
					|| city.CurrentProductionYield().useful < shields) return false;
			var trial = city.owner.AggregateFlows();
			return trial.beakers >= before.beakers && trial.Netflows() >= Math.Min(0, before.Netflows());
		}
		if (!TryReturnSpecialists(city, game, 1, CanSpareSpecialist)) {
			// A specialist may need a different farmer on the trade tile
			// to keep order. Only bank food that survives the growth check.
			if (!TryReplanHarvest(city, game, 1, before, CanSpareSpecialist)) return false;
			game.scenarioTrace?.Invoke(city.owner, "occupation-reserve-plan");
			return true;
		}
		game.scenarioTrace?.Invoke(city.owner, "occupation-specialist");
		return true;
	}

	// Recheck specialist jobs after other players have moved. Only commit
	// the change if this harvest actually prevents a population loss.
	internal static bool RescueHarvest(City city, GameData game) {
		var player = city.owner;
		if (player.isHuman || player.isBarbarians || city.Governor != GovernorFocus.Manual
				|| city.residents.Count <= 1 || city.isInCivilDisorder)
			return false;
		int missing = -city.foodStored - city.FoodGrowthPerTurn();
		if (missing <= 0) return false;

		// Occupation, a newly freed worker or a blockade can change the
		// available fields after the normal planning pass.
		return TryImproveHarvest(city, game, HarvestPolicy.Rescue)
			|| TryReturnSpecialists(city, game, missing)
			|| TryImproveHarvest(city, game, HarvestPolicy.Borrow)
			|| ((player.government.transitionType || city.RecentlyConquered(game) || FieldsOccupied(city))
				&& TryFreeSharedField(city, game, missing))
			|| TryShareSurplus(city, game, missing)
			|| (city.RecentlyConquered(game) && TryFundHarvest(city, game, missing))
			|| TryReplanHarvest(city, game, missing)
			|| (city.RecentlyConquered(game) && TryFreeSharedField(city, game, missing, replan: true))
			|| TryYieldLastField(city, game, missing)
			|| TryImproveHarvest(city, game, HarvestPolicy.Reserves)
			|| (city.RecentlyConquered(game) && (TryFundHarvest(city, game, missing, replan: true)
				|| TryPlanSharedHarvest(city, game, missing)));
	}

	// A single transfer can fall short, or a neighbour may need to
	// rearrange several jobs to release one field. Try one, then two
	// productive fields. Let donors use land vacated by the recipient.
	private static bool TryPlanSharedHarvest(City city, GameData game, int missing) {
		var owner = city.owner;
		var fields = city.GetWorkableTiles().Where(t => t.personWorkingTile is { IsLaborer: true } r
			&& r.city != city && r.city.owner == owner && r.city.Governor == GovernorFocus.Manual
			&& !r.city.isInCivilDisorder && r.city.ResisterCount() == 0
			&& t.FoodYield(city).yield > 0 && r.city.FoodGrowthPerTurn() >= 0)
			.OrderByDescending(t => t.FoodYield(city).yield).ToList();
		if (fields.Count == 0) return false;
		var before = owner.AggregateFlows();
		int nextWorkers = city.residents.Count - city.ResisterCount() + PotentialReturns(city, game);

		bool TryRelease(params Tile[] plots) {
			var farmers = plots.Select(t => t.personWorkingTile).ToArray();
			var donors = farmers.Select(r => r.city).Distinct().Select(c => (
				town: c, trade: c.UsefulTileCommerce(), surplus: c.RecentlyConquered(game) ? c.FoodGrowthPerTurn() : 0,
				finishing: c.itemBeingProduced is Building or UnitPrototype && c.TurnsUntilProductionFinished() == 1
			)).ToArray();

			// Each planner restores its own assignments on failure. Accept
			// only the complete plan, including the last donor's budget.
			bool FeedDonors(int index) {
				if (index == donors.Length) {
					// Once everyone has claimed their fields, the next workforce
					// must be sustainable without drawing down the granary.
					if (HarvestLimit(city, nextWorkers).deficit > 0)
						return false;
					var trial = owner.AggregateFlows();
					return trial.beakers >= before.beakers && trial.Netflows() >= Math.Min(0, before.Netflows());
				}
				var (town, trade, surplus, finishing) = donors[index];
				int need = Math.Max(0, surplus - town.FoodGrowthPerTurn());
				return TryReplanHarvest(town, game, need, before, () => town.FoodGrowthPerTurn() >= surplus
					&& town.UsefulTileCommerce() >= trade && (!finishing || town.TurnsUntilProductionFinished() == 1)
					&& FeedDonors(index + 1));
			}

			bool accepted = false;
			foreach (var farmer in farmers) {
				farmer.tileWorked.personWorkingTile = null;
				farmer.tileWorked = Tile.NONE;
			}
			try {
				accepted = TryReplanHarvest(city, game, missing, before, () =>
					plots.All(t => t.personWorkingTile?.city == city) && FeedDonors(0));
				if (accepted) game.scenarioTrace?.Invoke(owner, plots.Length == 1 ? "harvest-neighbor" : "harvest-shared-pair");
				return accepted;
			} finally {
				if (!accepted)
					for (int i = 0; i < plots.Length; i++) Work(farmers[i], plots[i]);
			}
		}

		foreach (var field in fields)
			if (TryRelease(field)) return true;
		for (int i = 0; i < fields.Count; i++)
			for (int j = i + 1; j < fields.Count; j++)
				if (TryRelease(fields[i], fields[j])) return true;
		return false;
	}

	// A crowded neighbour may have no vacant field for its farmer.
	// Check the harvest of both towns with that farmer as a specialist.
	private static bool TryYieldLastField(City city, GameData game, int missing) {
		var owner = city.owner;
		if (!city.residents.Any(r => r.tileWorked != Tile.NONE)) return false;
		int turns = owner.government.transitionType ? Math.Max(3, owner.inAnarchyUntilTurn - game.turn) : 3;
		var jobs = owner.GetKnownSpecialists(game).OrderByDescending(t => t.Research + t.Taxes).ToList();
		if (jobs.Count == 0) return false;
		foreach (var field in city.GetWorkableTiles()) {
			var farmer = field.personWorkingTile;
			var donor = farmer?.city;
			if (donor == null || donor == city || donor.owner != owner || !farmer.IsLaborer
					|| donor.Governor != GovernorFocus.Manual || donor.isInCivilDisorder || donor.ResisterCount() != 0
					|| donor.RecentlyConquered(game) || field.FoodYield(city).yield <= 0) continue;
			int balance = donor.FoodGrowthPerTurn() - field.FoodYield(donor).yield;
			if (balance < 0 && (donor.foodStored < -(long)turns * balance || FieldsOccupied(donor))) continue;
			if (donor.GetWorkableTiles().Any(t => t.personWorkingTile == null)) continue;
			bool finishing = donor.itemBeingProduced is Building or UnitPrototype && donor.TurnsUntilProductionFinished() == 1;
			var before = owner.AggregateFlows();
			var old = farmer.citizenType;
			var moods = donor.residents.Select(r => (r, r.mood, r.hasImportedMood)).ToList();
			field.personWorkingTile = null;
			farmer.tileWorked = Tile.NONE;
			foreach (var job in jobs) {
				farmer.citizenType = job;
				if (donor.RecalculateCitizenMoods(game) == City.Mood.Unhappy
						|| (finishing && donor.TurnsUntilProductionFinished() != 1)) continue;
				if (TryReplanHarvest(city, game, missing, before)) {
					game.scenarioTrace?.Invoke(owner, "harvest-rest");
					return true;
				}
			}
			farmer.citizenType = old;
			Work(farmer, field);
			foreach (var (resident, mood, imported) in moods)
				(resident.mood, resident.hasImportedMood) = (mood, imported);
		}
		return false;
	}

	// Compare the same food-sufficient assignments with and without new
	// amenities. A happy city can still be sacrificing farmers for order.
	internal static bool RestoresHarvest(City city, GameData game, Building building = null, int newLuxuries = 0) {
		if (city.owner.isHuman || city.owner.isBarbarians || !city.RecentlyConquered(game)
				|| city.Governor != GovernorFocus.Manual || city.isInCivilDisorder
				|| !city.residents.Any(r => !r.isResisting && !r.IsLaborer)) return false;
		int need = -city.FoodGrowthPerTurn();
		if (need <= 0) return false;
		int police = city.MilitaryPoliceCount();
		bool now = false, improved = false;
		TryReplanHarvest(city, game, need, preview: () => {
			now |= city.RecalculateCitizenMoods(game, police) == City.Mood.Happy;
			// A road or building takes time. Order must survive the next
			// budget reset even if temporary luxury spending disappears.
			if (!now && !improved)
				improved = city.RecalculateCitizenMoods(game, police, building, newLuxuries, ignoreLuxuryRate: true) == City.Mood.Happy;
		});
		return improved && !now;
	}

	// Preview the next harvest without rolling resistance or changing jobs.
	// Count only police that can actually unlock a sufficient harvest.
	internal static int PoliceForHarvest(City city, GameData game) {
		int limit = city.owner.government.militaryPoliceLimit;
		if (limit <= 0 || city.Governor != GovernorFocus.Manual || city.isInCivilDisorder
				|| city.owner.isHuman || city.owner.isBarbarians || !city.RecentlyConquered(game)
				|| city.residents.Count < 2) return 0;
		// Extra police can also quell more resisters. Do not send them
		// for food relief if that could increase this harvest's demand.
		if (PotentialReturns(city, game) < city.ResisterCount()) return 0;
		var returning = city.residents.Where(r => r.isResisting).ToList();
		int missing = returning.Count * city.FoodPerCitizen - city.foodStored - city.FoodGrowthPerTurn();
		if (missing <= 0 || (returning.Count == 0 && !city.residents.Any(r => !r.isResisting && !r.IsLaborer)))
			return 0;
		int best = limit + 1;
		// The army moves before AdjustSliders resets luxury spending.
		// Require the garrison to work even without last turn's funding.
		var owner = city.owner;
		var rates = (owner.luxuryRate, owner.taxRate);
		try {
			owner.taxRate += owner.luxuryRate;
			owner.luxuryRate = 0;
			foreach (var resident in returning) resident.isResisting = false;
			TryReplanHarvest(city, game, missing, preview: () => {
				for (int count = 0; count < best; ++count) {
					if (city.RecalculateCitizenMoods(game, count) == City.Mood.Unhappy) continue;
					best = count;
					break;
				}
			});
		} finally {
			(owner.luxuryRate, owner.taxRate) = rates;
			foreach (var resident in returning) resident.isResisting = true;
		}
		return best <= limit ? best : 0;
	}

	// A single move may either leave a food deficit or cost the commerce
	// that keeps order. For each workforce size and useful food total, keep
	// the most trade, breaking ties on shields. Only use this town's fields.
	private static bool TryReplanHarvest(City city, GameData game, int missing,
			PlayerCommerceBreakdown? originalBudget = null, Func<bool> affordable = null, Action preview = null) {
		var player = city.owner;
		var residents = city.residents.Where(r => !r.isResisting)
			.OrderBy(r => Resistance.AtWarWithHome(r, player, game)).ToList();
		var fields = city.GetWorkableTiles().Where(t => t.personWorkingTile == null || t.personWorkingTile.city == city)
			.Select(t => Evaluate(t, city)).ToList();
		int need = missing + residents.Where(r => r.tileWorked != Tile.NONE).Sum(r => r.tileWorked.FoodYield(city).yield);
		if (fields.Select(f => f.Food).OrderDescending().Take(residents.Count).Sum() < need) return false;
		var laborer = game.citizenTypes.Find(t => t.IsDefaultCitizen);
		if (laborer == null) return false;
		var entertainer = player.GetKnownSpecialists(game).MaxBy(t => t.Luxuries);
		var plans = new Dictionary<(int count, int food), (int trade, int shields, List<Tile> tiles)> {
			[(0, 0)] = (0, 0, [])
		};
		foreach (var field in fields) {
			foreach (var (key, plan) in plans.ToArray()) {
				if (key.count >= residents.Count) continue;
				var next = (key.count + 1, Math.Min(need, key.food + field.Food));
				int trade = plan.trade + field.Commerce;
				int shields = plan.shields + field.Shields;
				if (!plans.TryGetValue(next, out var best) || (trade, shields).CompareTo((best.trade, best.shields)) > 0)
					plans[next] = (trade, shields, [.. plan.tiles, field.Tile]);
			}
		}

		var before = preview == null ? originalBudget ?? player.AggregateFlows() : default;
		// During anarchy the only beakers may come from specialists. Permit
		// one to farm if ongoing research will still receive beakers.
		int scienceFloor = before.beakers;
		if (originalBudget == null && player.government.transitionType && scienceFloor > 0)
			scienceFloor = Math.Max(1, scienceFloor - residents.Max(r => r.citizenType.Research));
		var jobs = residents.Select(r => (r, r.citizenType, r.tileWorked, r.mood, r.hasImportedMood)).ToList();
		bool accepted = false;
		void Clear() {
			foreach (var r in residents)
				if (r.tileWorked != Tile.NONE) r.tileWorked.personWorkingTile = null;
		}
		try {
			for (int n = Math.Min(fields.Count, residents.Count); n > 0; n--) {
				if (!plans.TryGetValue((n, need), out var plan) || (n < residents.Count && entertainer == null)) continue;
				Clear();
				for (int i = 0; i < residents.Count; i++) {
					var r = residents[i];
					r.citizenType = i < n ? laborer : entertainer;
					if (i < n) Work(r, plan.tiles[i]);
					else r.tileWorked = Tile.NONE;
				}
				if (city.foodStored + city.FoodGrowthPerTurn() < 0) continue;
				if (preview != null) {
					preview();
					continue;
				}
				if (city.RecalculateCitizenMoods(game) == City.Mood.Unhappy) continue;
				if (n < residents.Count) AssignSpecialists(game, city, residents, DomesticAI.RoleFor(city));
				if (affordable != null) {
					if (!affordable()) continue;
				} else {
					var trial = player.AggregateFlows();
					if (trial.Netflows() < Math.Min(0, before.Netflows()) || trial.beakers < scienceFloor) continue;
				}
				accepted = true;
				game.scenarioTrace?.Invoke(player, "harvest-replan");
				return true;
			}
			return false;
		} finally {
			if (!accepted) {
				Clear();
				foreach (var (r, job, tile, mood, imported) in jobs) {
					(r.citizenType, r.tileWorked, r.mood, r.hasImportedMood) = (job, tile, mood, imported);
					if (tile != Tile.NONE) tile.personWorkingTile = r;
				}
			}
		}
	}

	// A town boxed in by other cities can have only specialists. When
	// it has no fields to trade, exchange jobs instead of fields.
	// The neighbour must be able to feed itself without drawing on stores.
	private static bool TryShareSurplus(City city, GameData game, int missing) {
		if (city.residents.Any(r => r.tileWorked != Tile.NONE)) return false;
		var fields = city.GetWorkableTiles();
		if (fields.Any(t => t.personWorkingTile == null && t.FoodYield(city).yield > 0)) return false;
		var player = city.owner;
		var known = player.GetKnownSpecialists(game);
		var specialists = city.residents.Where(r => !r.isResisting && known.Contains(r.citizenType)).ToList();
		if (specialists.Count == 0) return false;
		var budget = player.AggregateFlows();
		foreach (var field in fields) {
			var farmer = field.personWorkingTile;
			var donor = farmer?.city;
			if (donor == null || donor == city || donor.owner != player || !farmer.IsLaborer
					|| donor.Governor != GovernorFocus.Manual || donor.isInCivilDisorder
					|| donor.ResisterCount() > 0 || field.FoodYield(city).yield < missing
					|| donor.FoodGrowthPerTurn() < field.FoodYield(donor).yield) continue;
			bool finishing = donor.itemBeingProduced is Building or UnitPrototype && donor.TurnsUntilProductionFinished() == 1;
			foreach (var receiver in specialists) {
				var mood = (receiver.mood, receiver.hasImportedMood);
				ExchangeJobs(farmer, receiver);
				if (city.RecalculateCitizenMoods(game) != City.Mood.Unhappy && donor.RecalculateCitizenMoods(game) != City.Mood.Unhappy
						&& (!finishing || donor.TurnsUntilProductionFinished() == 1)) {
					var trial = player.AggregateFlows();
					if (trial.Netflows() >= Math.Min(0, budget.Netflows()) && (budget.beakers == 0 || trial.beakers > 0)) {
						game.scenarioTrace?.Invoke(player, "harvest-jobs");
						return true;
					}
				}
				ExchangeJobs(receiver, farmer);
				(receiver.mood, receiver.hasImportedMood) = mood;
				donor.RecalculateCitizenMoods(game);
			}
		}
		return false;
	}

	// Only assignments move. Each citizen stays in their own city.
	private static void ExchangeJobs(CityResident farmer, CityResident specialist) {
		(farmer.citizenType, specialist.citizenType) = (specialist.citizenType, farmer.citizenType);
		Work(specialist, farmer.tileWorked);
		farmer.tileWorked = Tile.NONE;
	}

	// Quelling happens after the sliders were set. Even a scientist or
	// collector can be keeping order by not counting as an unhappy laborer.
	private static bool TryFundHarvest(City city, GameData game, int missing, bool replan = false) {
		var player = city.owner;
		if (player.government.transitionType || player.luxuryRate >= PlayerAI.MAX_AI_LUXURY_SLIDER
				|| (player.taxRate <= 0 && player.scienceRate <= 1)
				|| !city.residents.Any(r => !r.isResisting && r.tileWorked == Tile.NONE))
			return false;
		// Savings must cover five turns of deficit and one army payment.
		var budget = player.AggregateFlows();
		int floor = -Math.Max(0, player.gold - budget.unitSupport) / 5;
		var original = (player.luxuryRate, player.taxRate, player.scienceRate);
		// War with a resident's homeland can cost an extra happy face.
		// With little trade, rounding can put even the second face
		// several steps away. Try the full range only on the final replan.
		int steps = PlayerAI.MAX_AI_LUXURY_SLIDER - original.luxuryRate;
		if (Resistance.HomeCountryUnhappiness(city, game) == 0) steps = 1;
		else if (!replan) steps = Math.Min(steps, 2);

		bool TryRates(int step, int science) {
			if (step - science > original.taxRate || (science > 0 && original.scienceRate <= 1))
				return false;
			player.taxRate = original.taxRate - step + science;
			player.scienceRate = original.scienceRate - science;
			player.luxuryRate = original.luxuryRate + step;
			// The new field can itself supply the missing commerce.
			bool Affordable() {
				var trial = player.AggregateFlows();
				// Larger increases must fit in current income, even if
				// the treasury could temporarily cover a deficit.
				if (step > 2 && trial.Netflows() < 0) return false;
				// A full reassignment may put the last scientist on a farm
				// even when all the extra luxuries come from taxes.
				if (trial.Netflows() < floor || ((science > 0 || replan) && budget.beakers > 0 && trial.beakers == 0))
					return false;
				// Keep the ordinary single tax step when current income
				// covers it. Price the extra measures against one resident.
				if (step == 1 && science == 0 && trial.Netflows() >= 0 && !replan) return true;
				// A national slider can spend hundreds of coins on one town.
				// Value a resident using the scenario's shield equivalent and
				// the same weights as a field assignment.
				long cost = Math.Max(0L, (long)budget.Netflows() - trial.Netflows())
					+ Math.Max(0L, (long)budget.beakers - trial.beakers);
				int value = game.rules.CitizenValueInShields;
				return value <= 0 || cost * CommerceWeight <= (long)value * ShieldWeight;
			}
			if (replan) {
				if (!TryReplanHarvest(city, game, missing, budget, Affordable)) return false;
				game.scenarioTrace?.Invoke(player, "harvest-funded-plan");
			} else if (!TryReturnSpecialists(city, game, missing, Affordable)) return false;
			game.scenarioTrace?.Invoke(player, science == 0 ? "harvest-taxes" : "harvest-science");
			return true;
		}

		// Use taxes alone for large increases. For small adjustments
		// we can still divert one step from research as a last resort.
		for (int step = 1; step <= steps; ++step) {
			if (TryRates(step, 0) || (step <= 2 && TryRates(step, 1))) return true;
		}
		(player.luxuryRate, player.taxRate, player.scienceRate) = original;
		city.RecalculateCitizenMoods(game);
		return false;
	}

	// A neighbour can move a farmer to a vacant tile. First try returning
	// a specialist. As a last resort, combine the plot with local moves.
	private static bool TryFreeSharedField(City city, GameData game, int missing, bool replan = false) {
		if (!replan && !city.residents.Any(r => !r.isResisting && r.tileWorked == Tile.NONE))
			return false;
		foreach (var field in city.GetWorkableTiles()) {
			var farmer = field.personWorkingTile;
			var donor = farmer?.city;
			if (donor == null || donor == city || donor.owner != city.owner || !farmer.IsLaborer
					|| donor.Governor != GovernorFocus.Manual || donor.isInCivilDisorder || field.FoodYield(city).yield <= 0)
				continue;
			int surplus = donor.FoodGrowthPerTurn();
			// Even a town drawing on its stores can move to an idle
			// square. Protect three harvests and any build due this turn.
			bool loan = surplus < 0;
			if (loan && (!replan || donor.RecentlyConquered(game) || donor.ResisterCount() != 0
					|| donor.owner.government.transitionType || FieldsOccupied(donor))) continue;
			int given = field.FoodYield(donor).yield;
			int needed = given - surplus;
			// A newly occupied town may have no spare field to offer in
			// exchange. Apply the same reserve floor as a farmer-to-farmer
			// loan, without using stores earmarked for another occupation.
			if (needed > 0 && city.RecentlyConquered(game) && !donor.RecentlyConquered(game)
					&& donor.ResisterCount() == 0 && !donor.owner.government.transitionType)
				needed -= donor.foodStored / 3;
			int commerce = donor.UsefulTileCommerce();
			bool finishing = loan && donor.itemBeingProduced is Building or UnitPrototype
				&& donor.TurnsUntilProductionFinished() == 1;
			var moods = donor.residents.Select(r => (r, r.mood, r.hasImportedMood)).ToList();
			foreach (var replacement in AvailableTiles(donor).Where(t => t.Food >= needed)
					.OrderByDescending(t => t.Score(0, donor.Governor))) {
				if (loan && given - replacement.Food > missing) continue;
				field.personWorkingTile = null;
				Work(farmer, replacement.Tile);
				if ((!finishing || donor.TurnsUntilProductionFinished() == 1)
						&& donor.UsefulTileCommerce() >= commerce && donor.RecalculateCitizenMoods(game) != City.Mood.Unhappy
						&& (replan ? TryReplanHarvest(city, game, missing) : TryReturnSpecialists(city, game, missing))) {
					if (loan) game.scenarioTrace?.Invoke(city.owner, "harvest-loan-plan");
					if (replan) game.scenarioTrace?.Invoke(city.owner, "harvest-combined");
					game.scenarioTrace?.Invoke(city.owner, "harvest-shared");
					if (game.scenarioTrace != null && FieldsOccupied(city))
						game.scenarioTrace(city.owner, "siege-supply");
					return true;
				}
				replacement.Tile.personWorkingTile = null;
				Work(farmer, field);
				foreach (var (resident, mood, imported) in moods)
					(resident.mood, resident.hasImportedMood) = (mood, imported);
			}
		}
		return false;
	}

	private static bool TryReturnSpecialists(City city, GameData game, int missing, Func<bool> affordable = null) {
		var player = city.owner;
		var laborer = game.citizenTypes.Find(t => t.IsDefaultCitizen);
		if (laborer == null) return false;
		var workers = city.residents.Where(r => !r.isResisting && r.tileWorked == Tile.NONE)
			.OrderBy(r => r.citizenType.Taxes + r.citizenType.Research)
			.ThenBy(r => r.citizenType.Luxuries).ToList();
		if (workers.Count == 0) return false;
		var fields = AvailableTiles(city).Where(t => t.Food > 0)
			.OrderByDescending(t => t.Food).ThenByDescending(t => t.Commerce).ToList();
		if (fields.Take(workers.Count).Sum(t => t.Food) < missing) return false;

		// The last scientist may be the only source of research at zero funding.
		bool preserveResearch = !player.government.transitionType && player.currentlyResearchedTech != null
			&& workers.Any(r => r.citizenType.Research > 0) && player.AggregateFlows().beakers > 0;
		var changes = new List<(CityResident Resident, CitizenType Job)>();
		void Restore(CityResident resident, CitizenType job) {
			resident.tileWorked.personWorkingTile = null;
			resident.tileWorked = Tile.NONE;
			resident.citizenType = job;
		}

		bool TryFarm(CityResident worker, CitizenType secondJob = null, CitizenType thirdJob = null, bool allowPartial = false) {
			var job = worker.citizenType;
			bool losingTaxes = job.Taxes > 0 || secondJob?.Taxes > 0 || thirdJob?.Taxes > 0;
			bool losingScience = job.Research > 0 || secondJob?.Research > 0 || thirdJob?.Research > 0;
			foreach (var field in fields) {
				if (!allowPartial && field.Food < missing) break;
				if (field.Tile.personWorkingTile != null) continue;
				worker.citizenType = laborer;
				Work(worker, field.Tile);
				if (city.RecalculateCitizenMoods(game) == City.Mood.Unhappy
						|| (field.Food >= missing && affordable?.Invoke() == false)
						|| (losingTaxes && player.gold + player.CalculateGoldPerTurn() < 0)
						|| (preserveResearch && losingScience && player.AggregateFlows().beakers == 0)) {
					Restore(worker, job);
					continue;
				}
				missing -= field.Food;
				if (missing <= 0) return true;
				changes.Add((worker, job));
				break;
			}
			return false;
		}

		foreach (var worker in workers)
			if (TryFarm(worker, allowPartial: true)) return true;

		// Try a pair only if simpler assignments failed. In a newly taken town
		// a second specialist can keep order as the last farmer returns.
		if (workers.Count - changes.Count >= 2 && city.RecentlyConquered(game) && city.lastConquestTurn != game.turn
				&& player.GetKnownSpecialists(game).MaxBy(t => t.Luxuries) is { Luxuries: > 0 } entertainer) {
			foreach (var other in workers) {
				if (other.tileWorked != Tile.NONE || other.citizenType.Luxuries >= entertainer.Luxuries) continue;
				var previous = other.citizenType;
				other.citizenType = entertainer;
				if (workers.Any(r => r != other && r.tileWorked == Tile.NONE && TryFarm(r, previous))) {
					game.scenarioTrace?.Invoke(player, "harvest-pair");
					return true;
				}
				other.citizenType = previous;
			}
			// A local entertainer may be the only resident who can farm
			// without adding homeland unrest. Cover both their previous
			// job and the extra laborer before checking the final mood.
			var helpers = workers.Where(r => r.tileWorked == Tile.NONE && r.citizenType.Luxuries < entertainer.Luxuries).ToList();
			foreach (var farmer in workers.Where(r => r.tileWorked == Tile.NONE && r.citizenType.Luxuries > 0)) {
				var pair = helpers.Where(r => r != farmer).Take(2).ToList();
				if (pair.Count < 2) continue;
				var first = pair[0].citizenType;
				var second = pair[1].citizenType;
				pair[0].citizenType = pair[1].citizenType = entertainer;
				if (TryFarm(farmer, first, second)) {
					game.scenarioTrace?.Invoke(player, "harvest-trio");
					return true;
				}
				pair[0].citizenType = first;
				pair[1].citizenType = second;
			}
		}

		// War with a resident's homeland can outlast the occupation. Swap
		// an existing job with a local specialist to make room for one
		// more farmer without paying for a second entertainer.
		if (workers.Count - changes.Count >= 2 && city.residents.FirstOrDefault(r => r.IsLaborer
				&& r.tileWorked != Tile.NONE && !workers.Contains(r) && Resistance.AtWarWithHome(r, player, game)) is { } farmerAtWar) {
			foreach (var local in workers.Where(r => r.tileWorked == Tile.NONE && !Resistance.AtWarWithHome(r, player, game))) {
				var mood = (local.mood, local.hasImportedMood);
				ExchangeJobs(farmerAtWar, local);
				if (workers.Any(r => r.tileWorked == Tile.NONE && TryFarm(r))) {
					game.scenarioTrace?.Invoke(player, "harvest-rotation");
					return true;
				}
				ExchangeJobs(local, farmerAtWar);
				(local.mood, local.hasImportedMood) = mood;
			}
		}

		foreach (var (resident, job) in changes)
			Restore(resident, job);
		city.RecalculateCitizenMoods(game);
		return false;
	}

	// Towns assign workers one at a time. A field in two city radii may
	// still be occupied when the town that needs it most takes its turn.
	internal static void ShareFoodTiles(Player player, GameData game) {
		if (player.isHuman)
			return;

		// During a revolution the food penalty is temporary. Let the town
		// use its own stores if they will last until the new government.
		int turns = player.government.transitionType ? Math.Max(1, player.inAnarchyUntilTurn - game.turn) : 1;
		foreach (var city in player.cities.Where(c => c.Governor == GovernorFocus.Manual && c.FoodGrowthPerTurn() < 0)
				.OrderBy(c => c.foodStored + c.FoodGrowthPerTurn())) {
			// Each successful move reduces the total deficit by at least one.
			int deficit;
			while ((deficit = -city.FoodGrowthPerTurn()) > 0) {
				if (player.government.transitionType && city.foodStored >= turns * deficit)
					break;
				if (TryImproveHarvest(city, game))
					continue;
				if (player.government.transitionType && city.residents.Count > 1
						&& TryImproveHarvest(city, game, HarvestPolicy.Anarchy)) {
					game.scenarioTrace?.Invoke(player, "transition-share");
					continue;
				}
				// A donor may pause growth but must still feed all residents.
				// Extend the provincial allowance to a besieged or captured town
				// only when a single harvest remains in reserve.
				bool province = city.rankIndex >= 10 || city.SizeLevel() == 3;
				if (!player.government.transitionType && city.foodStored >= deficit && city.foodStored < 3 * deficit
						&& (province || (city.residents.Count > 1 && city.foodStored < 2 * deficit
							&& (city.RecentlyConquered(game) || FieldsOccupied(city))))
						&& TryImproveHarvest(city, game, HarvestPolicy.Preventive)) {
					if (game.scenarioTrace != null && FieldsOccupied(city))
						game.scenarioTrace(player, "siege-supply");
					continue;
				}
				// A neighbouring city can live on its stockpile while a
				// starving town borrows a field for this harvest.
				if (city.residents.Count > 1 && city.foodStored < deficit)
					TryImproveHarvest(city, game, HarvestPolicy.Borrow);
				break;
			}
		}
	}

	private readonly record struct Exchange(CityResident Farmer, Tile Field, Tile Replacement, int Gain, double Score);
	private enum HarvestPolicy { Normal, Preventive, Borrow, Rescue, Stockpile, Anarchy, Reserves }

	internal static bool Stockpile(City city, GameData game) =>
		!city.owner.isHuman && !city.owner.isBarbarians && !city.owner.government.transitionType
		&& city.Governor == GovernorFocus.Manual && !city.isInCivilDisorder && city.ResisterCount() == 0
		&& city.FoodGrowthPerTurn() == 0 && TryImproveHarvest(city, game, HarvestPolicy.Stockpile);

	private static bool TryImproveHarvest(City city, GameData game, HarvestPolicy policy = HarvestPolicy.Normal) {
		bool reserves = policy == HarvestPolicy.Reserves;
		bool borrow = policy == HarvestPolicy.Borrow || reserves;
		bool stocking = policy == HarvestPolicy.Stockpile;
		bool preventive = policy == HarvestPolicy.Preventive || stocking;
		int remaining = city.owner.government.transitionType ? Math.Max(1, city.owner.inAnarchyUntilTurn - game.turn) : 0;
		var farmers = city.residents.Where(r => r.IsLaborer && r.tileWorked != Tile.NONE)
			.Select(r => Evaluate(r.tileWorked, city)).ToList();
		if (farmers.Count == 0)
			return false;
		int deficit = stocking ? 1 : -city.FoodGrowthPerTurn();
		bool urgent = !stocking && city.foodStored < deficit;
		var choices = new List<Exchange>();
		foreach (var field in city.GetWorkableTiles()) {
			var other = field.personWorkingTile;
			var neighbor = other?.city;
			if (other != null && (!other.IsLaborer || neighbor == city || neighbor.owner != city.owner
					|| neighbor.Governor != GovernorFocus.Manual))
				continue;

			var harvest = Evaluate(field, city);
			if (!farmers.Any(f => f.Food < harvest.Food))
				continue;
			var alternatives = neighbor?.GetWorkableTiles();
			int spare = neighbor?.FoodGrowthPerTurn() ?? 0;
			if (reserves) {
				// A neighbour already drawing on stores can still have many
				// harvests left. Protect towns recovering from a conquest.
				if (spare >= 0 || neighbor.isInCivilDisorder || neighbor.RecentlyConquered(game)
						|| neighbor.ResisterCount() != 0) continue;
			} else if (spare < 0 && policy != HarvestPolicy.Anarchy) continue;
			var given = neighbor == null ? default : Evaluate(field, neighbor);
			foreach (var current in farmers) {
				var farmer = current.Tile.personWorkingTile;
				if (stocking && city.foodStored + city.FoodGrowthPerTurn() + harvest.Food - current.Food >= city.FoodNeededToGrow())
					continue;
				int gain = Math.Min(deficit, harvest.Food - current.Food);
				if (gain <= 0)
					continue;
				if (policy == HarvestPolicy.Rescue && gain + city.foodStored < deficit)
					continue;
				if (preventive && gain < deficit)
					continue;
				double score = harvest.Score(0, city.Governor) - current.Score(0, city.Governor);
				if (borrow && (neighbor == null || gain + city.foodStored < deficit))
					continue;
				if (neighbor == null) {
					choices.Add(new(farmer, field, null, gain, score));
					continue;
				}

				foreach (var tile in alternatives) {
					if (tile.personWorkingTile != null && tile.personWorkingTile != farmer)
						continue;
					var received = Evaluate(tile, neighbor);
					// Keep the other town growing while this one has reserves.
					int balance = spare + received.Food - given.Food;
					if (reserves && balance + gain < spare) continue;
					if (policy == HarvestPolicy.Anarchy) {
						// Share the cost across granaries only if both towns
						// can eat through the last harvest of anarchy.
						if (neighbor.isInCivilDisorder || neighbor.foodStored + (long)remaining * balance < 0
								|| city.foodStored < (long)remaining * (deficit - gain))
							continue;
					} else if (borrow ? balance >= 0 || neighbor.foodStored < -(long)Math.Max(3, remaining) * balance
							: balance < 0 || (!urgent && !preventive && spare > 0 && balance == 0 && neighbor.CanGrowPopulationBy(1, game)))
						continue;
					choices.Add(new(farmer, field, tile, gain,
						score + received.Score(0, neighbor.Governor) - given.Score(0, neighbor.Governor)));
				}
			}
		}

		return choices.OrderByDescending(c => c.Gain).ThenByDescending(c => c.Score)
			.Any(choice => TryExchange(choice, urgent, game, policy));
	}

	// Compare useful output after corruption and waste. For preventive
	// relief accept at most one lost shield OR commerce, never both.
	private static bool TryExchange(Exchange choice, bool urgent, GameData game, HarvestPolicy policy) {
		var city = choice.Farmer.city;
		var original = choice.Farmer.tileWorked;
		var other = choice.Field.personWorkingTile;
		int Trade() => city.UsefulTileCommerce() + (other?.city.UsefulTileCommerce() ?? 0);
		int Shields() => city.CurrentProductionYield().useful + (other?.city.CurrentProductionYield().useful ?? 0);
		int trade = urgent ? 0 : Trade();
		int shields = urgent ? 0 : Shields();
		// A point of tile commerce can be rounded away or multiplied.
		// Check the actual science and treasury impact before stockpiling.
		bool stocking = policy == HarvestPolicy.Stockpile;
		bool checkBudget = stocking || policy == HarvestPolicy.Reserves;
		var budget = checkBudget ? city.owner.AggregateFlows() : default;

		original.personWorkingTile = null;
		Work(choice.Farmer, choice.Field);
		if (other != null)
			Work(other, choice.Replacement);

		// Moving a worker can cost luxury income in either city.
		bool affordable = urgent || (stocking || policy == HarvestPolicy.Preventive
			? Math.Max(0, trade - Trade()) + Math.Max(0, shields - Shields()) <= 1
			: Trade() >= trade && Shields() >= shields);
		if (checkBudget && affordable) {
			var trial = city.owner.AggregateFlows();
			affordable = trial.beakers >= budget.beakers && trial.Netflows() >= Math.Min(0, budget.Netflows());
		}
		if (affordable
				&& city.RecalculateCitizenMoods(game) != City.Mood.Unhappy
				&& other?.city.RecalculateCitizenMoods(game) != City.Mood.Unhappy) {
			if (policy == HarvestPolicy.Reserves) game.scenarioTrace?.Invoke(city.owner, "harvest-reserves");
			return true;
		}

		choice.Field.personWorkingTile = null;
		if (other != null) {
			choice.Replacement.personWorkingTile = null;
			Work(other, choice.Field);
		}
		Work(choice.Farmer, original);
		other?.city.RecalculateCitizenMoods(game);
		city.RecalculateCitizenMoods(game);
		return false;
	}

	// A road, river or resource can earn more than a tax collector. Test
	// the actual net budget after corruption and the conversion of shields.
	internal static bool CoverPayroll(Player player, GameData game, Func<City, int> foodFloor) {
		var moves = new Stack<(CityResident farmer, Tile original)>();
		int balance = player.gold + player.CalculateGoldPerTurn();
		foreach (var city in player.cities) {
			if (city.Governor != GovernorFocus.Manual || city.isInCivilDisorder || city.ResisterCount() > 0)
				continue;
			int floor = foodFloor(city);
			bool wealth = DomesticAI.ProducingWealth(city);
			int shields = city.CurrentProductionYield().useful;
			var fields = AvailableTiles(city).OrderByDescending(t => t.Commerce).ThenByDescending(t => t.Food).ToList();
			foreach (var farmer in city.residents.Where(r => r.IsLaborer && r.tileWorked != Tile.NONE)) {
				var original = Evaluate(farmer.tileWorked, city);
				int surplus = city.FoodGrowthPerTurn();
				foreach (var field in fields) {
					// With Wealth, shields are already included in the treasury
					// calculation. Compare coins after conversion in both directions.
					if (field.Tile.personWorkingTile != null
							|| (field.Commerce <= original.Commerce && !(wealth && field.Shields > original.Shields))
							|| surplus + field.Food - original.Food < floor)
						continue;
					original.Tile.personWorkingTile = null;
					Work(farmer, field.Tile);
					if ((wealth || city.CurrentProductionYield().useful >= shields) && city.FoodGrowthPerTurn() >= floor
							&& city.RecalculateCitizenMoods(game) != City.Mood.Unhappy) {
						int next = player.gold + player.CalculateGoldPerTurn();
						if (next >= 0)
							return true;
						if (next > balance) {
							moves.Push((farmer, original.Tile));
							balance = next;
							break;
						}
					}
					field.Tile.personWorkingTile = null;
					Work(farmer, original.Tile);
					city.RecalculateCitizenMoods(game);
				}
			}
		}
		// A neighboring city may now be working a field we vacated.
		while (moves.TryPop(out var move)) {
			move.farmer.tileWorked.personWorkingTile = null;
			Work(move.farmer, move.original);
			move.farmer.city.RecalculateCitizenMoods(game);
		}
		return false;
	}

	private static void Work(CityResident resident, Tile tile) {
		resident.tileWorked = tile;
		tile.personWorkingTile = resident;
	}

	private static int FoodSurplusTarget(City city, int totalResidents) {
		int finalSize = Math.Max(city.residents.Count, totalResidents + city.ResisterCount());
		return city.CanGrowTo(finalSize + 1, city.owner.rules) ? DesiredFoodSurplusPerTurn : 0;
	}

	private static int FoodNeeded(City city, int totalResidents) =>
		Math.Max(totalResidents * city.FoodPerCitizen, city.FoodConsumedPerTurn()) - city.CurrentFoodYield();

	internal static int TargetTileFoodAmount(City city, int totalResidents) =>
		FoodNeeded(city, totalResidents) + FoodSurplusTarget(city, totalResidents);
}
