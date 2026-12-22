using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using static C7Engine.Translation;

namespace C7GameData;

// A meltdown at a nuclear plant. What Civ3 does:
//
// - A building the editor marks "Can Explode or Meltdown" (the Nuclear Plant)
//   may melt down while its city is in civil disorder (manual pp.88 and 150).
// - Never on the turn the city falls into disorder, only once it has stayed
//   in disorder through a whole turn; then the manual's 50% a turn (CivFanatics
//   "Everything You Wanted to Know About Power Plants"; the author measured
//   less, 10-15%).
// - Half the people die and the city's eight neighbouring squares are
//   polluted. Units, buildings, the plant itself and the squares' roads and
//   mines all survive, so the plant may melt down again (same article; manual
//   p.88: "half of the city's population is destroyed").
// - Meltdowns warm the world like nuclear blasts (Civilopedia: global warming
//   comes from city pollution, nuclear blasts and nuclear plant accidents).
//
// Ours: only land squares are polluted, a city never drops below one
// citizen, and only the owner hears of it.
public static class NuclearMeltdown {
	public static bool CanMeltDown(City city) {
		return city.turnsInCivilDisorder >= 2 && city.GetBuildings().Any(b => b.building.canMeltdown);
	}

	public static void DoTurn(GameData gameData, Random random) {
		foreach (City city in gameData.players.SelectMany(p => p.cities).ToList()) {
			if (CanMeltDown(city) && random.Next(100) < gameData.rules.MeltdownChancePercent) {
				MeltDown(gameData, city);
			}
		}
	}

	public static void MeltDown(GameData gameData, City city) {
		int dead = city.residents.Count / 2;
		for (int i = 0; i < dead; i++) {
			city.RemoveRandomCitizen();
		}
		foreach (Tile tile in city.location.GetTilesWithinRankDistance(1)) {
			if (tile != city.location && Tile.IsTileValid(tile) && tile.IsLand()) {
				tile.Pollute();
			}
		}
		gameData.nuclearFallout += 1;
		if (city.owner.isHuman) {
			new MsgShowTemporaryPopup(city.owner.id, TrFormat("The nuclear plant in {0} has melted down! Half of the people are dead.", city.name), city.location).send();
		}
	}
}
