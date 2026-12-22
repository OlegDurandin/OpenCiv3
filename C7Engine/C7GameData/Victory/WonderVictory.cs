using System.Collections.Generic;
using System.Linq;
using C7Engine;

namespace C7GameData;

// Conquests' wonder victory. Its readme: "The 'Wonder Victory' is actually a
// Time Limit type of victory condition; i.e., when the Wonder Victory is in
// effect, the game ends immediately upon completion of the last Great
// Wonder." As at the time limit, the civilization with the best score wins,
// or with victory point scoring the most victory points (see
// TurnHandling.CheckVictory).
//
// A great wonder that every civilization still in the game has made obsolete
// can never be built; we count it as done, or the game could never end this
// way.
public class WonderVictory : IVictory {
	public string Header() => "Wonder";

	public static List<Building> GreatWonders(GameData gameData) {
		return gameData.Buildings.Where(b => b.greatWonderProperties != null).ToList();
	}

	public static bool CanStillBeBuilt(GameData gameData, Building wonder) {
		if (gameData.GreatWondersBuilt.Contains(wonder.name)) {
			return false;
		}
		return wonder.renderedObsoleteBy == null
			|| gameData.players.Any(p => !p.isBarbarians && !p.defeated && !p.knownTechs.Contains(wonder.renderedObsoleteBy.id));
	}

	public static bool AllBuilt(GameData gameData) {
		List<Building> wonders = GreatWonders(gameData);
		return wonders.Count > 0 && !wonders.Any(w => CanStillBeBuilt(gameData, w));
	}

	public VictoryStatus Evaluate(Player player, GameData gameData) {
		List<Building> wonders = GreatWonders(gameData);
		return new VictoryStatus {
			Player = player,
			GreatWonders = wonders.Count,
			GreatWondersBuilt = wonders.Count(w => gameData.GreatWondersBuilt.Contains(w.name)),
			GreatWondersOwned = player.cities.Sum(c => c.constructed_buildings.Count(cb => cb.building.greatWonderProperties != null)),
			AllGreatWondersDone = AllBuilt(gameData),
		};
	}

	public bool HasVictory(VictoryStatus status) => status.AllGreatWondersDone;

	public IEnumerable<string[]> GenerateStatusRows(VictoryStatus status, List<VictoryStatus> rivalStatuses) {
		VictoryStatus topRival = rivalStatuses.OrderByDescending(r => r.GreatWondersOwned).FirstOrDefault();
		yield return [
			"Great wonders in all:",
			$"{status.GreatWonders}",
			"Wonders built:",
			$"{status.GreatWondersBuilt}",
			"",
			"",
		];
		yield return [
			"",
			"",
			"Your wonders:",
			$"{status.GreatWondersOwned}",
			topRival?.Player?.civilization?.name ?? "",
			topRival is null ? "" : $"{topRival.GreatWondersOwned}",
		];
		yield return ["The game ends when the last is built; the best score wins.", "", "", "", "", ""];
	}
}
