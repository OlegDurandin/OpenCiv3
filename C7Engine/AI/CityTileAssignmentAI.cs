using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;

namespace C7Engine.AI;

public static class CityTileAssignmentAI {
	public static int DesiredFoodSurplusPerTurn = 2;

	// City buildings can change the relative value of two otherwise identical
	// tiles. Evaluate each square once per assignment pass, including the port,
	// offshore platform and wonder effects.
	private readonly record struct Output(Tile Tile, int Food, int Shields, int Commerce) {
		public double Score(int targetFood, GovernorFocus focus, bool capped = false, CityRole role = CityRole.Balanced) {
			int usefulFood = capped ? Math.Min(Math.Max(0, targetFood), Food) : Food;
			int score = usefulFood * 40 + Shields * 50 + Commerce * 30;
			score += focus switch {
				GovernorFocus.Growth => 80 * usefulFood,
				GovernorFocus.Production => 80 * Shields,
				GovernorFocus.Commerce => 80 * Commerce,
				_ => 0
			};
			score += role switch {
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
		if (manageMoods)
			AssignSpecialists(game, city, workers, role);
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
				&& tiles.Where(t => t.Tile.personWorkingTile == null).Sum(t => Math.Max(0, t.Food)) < City.FoodPerCitizen)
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
			resident.tileWorked = best;
			best.personWorkingTile = resident;
		} else {
			resident.citizenType = city.owner.GetKnownSpecialists(game).MaxBy(t => t.Luxuries) ?? resident.citizenType;
		}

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
		} while (city.RecalculateCitizenMoods(game) == City.Mood.Unhappy && !city.owner.isHuman
			&& city.residents.Count - city.ResisterCount() >= totalResidents);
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

	private static int FoodSurplusTarget(City city, int totalResidents) {
		int finalSize = Math.Max(city.residents.Count, totalResidents + city.ResisterCount());
		return city.CanGrowTo(finalSize + 1, city.owner.rules) ? DesiredFoodSurplusPerTurn : 0;
	}

	private static int FoodNeeded(City city, int totalResidents) =>
		Math.Max(totalResidents * City.FoodPerCitizen, city.FoodConsumedPerTurn()) - city.CurrentFoodYield();

	internal static int TargetTileFoodAmount(City city, int totalResidents) =>
		FoodNeeded(city, totalResidents) + FoodSurplusTarget(city, totalResidents);
}
