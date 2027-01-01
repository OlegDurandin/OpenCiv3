using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

// The barbarians' "city names" in the rules are their tribes: fifteen for
// each of the five culture groups, then a name for those without a tribe.
// Read from Civ3Conquests.exe (0x55fb9d-0x55fc64).
public static class BarbarianTribes {
	public const int PerCultureGroup = 15;
	public const int Nameless = 75;

	public static string Name(GameData gameData, int tribe) {
		Civilization barbarians = gameData.players.Find(p => p.isBarbarians).civilization;
		return tribe >= 0 && tribe < barbarians.cityNames.Count ? barbarians.cityNames[tribe] : barbarians.adjective;
	}

	// A tribe of the culture group that has no camp yet, looking from a random
	// one onwards.
	public static int Choose(GameData gameData, Player kin) {
		if (kin?.civilization?.cultureGroup is not { index: >= 0 and < Nameless / PerCultureGroup } culture) return Nameless;
		HashSet<int> settled = gameData.map.barbarianCamps.Select(c => c.barbarianTribe).ToHashSet();
		int first = GameData.rng.Next(PerCultureGroup);
		return Enumerable.Range(0, PerCultureGroup)
			.Select(i => (first + i) % PerCultureGroup + PerCultureGroup * culture.index)
			.Where(t => !settled.Contains(t)).DefaultIfEmpty(Nameless).First();
	}

	// A new camp takes after the civilization whose city is nearest.
	public static int ForCamp(GameData gameData, Tile camp) =>
		Choose(gameData, gameData.cities.MinBy(c => c.location.DistanceTo(camp))?.owner);
}
