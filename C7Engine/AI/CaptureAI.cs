using System.Linq;
using C7GameData;

namespace C7Engine.AI;

// Whether an AI keeps or razes a city it has just taken, as Conquests decides
// it (Civ3Conquests.exe 0x443be0).
internal static class CaptureAI {
	// Two rolls below this are added up against the surplus of hostile citizens.
	private const int NerveRoll = 15;

	internal static bool Razes(Player ai, City city, GameData gameData) {
		Player owner = city.owner;
		if (owner.cities.Count == 1 || IsAloneOnContinent(ai, city) || HasMissingResource(ai, city, gameData)) {
			return false;
		}

		var wonders = city.constructed_buildings.Where(b => b.building.IsGreatWonder()).ToList();
		if (wonders.Any(b => b.building.IsActiveFor(ai) || b.builtByPlayer == ai)) {
			return false;
		}
		int ours = city.residents.Count(r => r.nationality == ai.civilization);
		int theirs = city.residents.Count(r => r.nationality == owner.civilization);
		int half = (city.residents.Count + 1) / 2;
		if (ours >= half) {
			return false;
		}

		// Only wonders that are of no use are left.
		if (wonders.Count > 0) {
			return true;
		}
		// A hostile city that may well want to go back.
		if (theirs >= half && city.GetCultureFor(owner) > city.GetCultureFor(ai)
			&& (CultureFlip.TotalCulture(owner) > 2L * CultureFlip.TotalCulture(ai)
				|| theirs - ours >= GameData.rng.Next(NerveRoll) + GameData.rng.Next(NerveRoll))) {
			return true;
		}
		return ai.cities.Count >= 2 * ai.GetAdjustedOptimalCityNumber(gameData);
	}

	// Neither side has another city on the landmass.
	private static bool IsAloneOnContinent(Player ai, City city) =>
		ai.cities.Concat(city.owner.cities).Count(c => c.location.continent == city.location.continent) == 1;

	// A luxury or strategic resource in the city's radius that the AI's
	// capital has no access to.
	private static bool HasMissingResource(Player ai, City city, GameData gameData) {
		City capital = ai.cities.Find(c => c.IsCapital());
		if (capital == null) return false;
		var resources = city.location.GetTilesWithinRankDistance(ai.rules.MaxRankOfWorkableTiles)
			.Select(t => t.Resource)
			.Where(r => r != null && r.Category is ResourceCategory.STRATEGIC or ResourceCategory.LUXURY)
			.ToList();
		if (resources.Count == 0) return false;
		var available = gameData.GetTradeNetwork().GetResourcesAvailableToCity(ai, capital);
		return resources.Any(r => !available.ContainsKey(r));
	}
}
