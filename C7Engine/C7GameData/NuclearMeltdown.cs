using System;
using System.Linq;
using C7Engine;
using static C7Engine.Translation;

namespace C7GameData;

// Conquests checks each active plant until one fails. At most one
// accident occurs per city per turn, without destroying the plant.
public static class NuclearMeltdown {
	private static int PlantsAtRisk(City city) =>
		city.isInCivilDisorder ? city.ActiveBuildings().Count(b => b.canMeltdown) : 0;

	public static bool CanMeltDown(City city) => PlantsAtRisk(city) > 0;

	public static void DoTurn(GameData gameData, Random random) {
		foreach (City city in gameData.players.SelectMany(p => p.cities)) {
			int plants = PlantsAtRisk(city);
			for (int i = 0; i < plants; i++) {
				if (random.Next(100) < gameData.rules.MeltdownChancePercent) {
					MeltDown(gameData, city, random);
					break;
				}
			}
		}
	}

	public static void MeltDown(GameData gameData, City city, Random random = null) {
		int dead = city.residents.Count / 2;
		for (int i = 0; i < dead; i++) {
			city.RemoveRandomCitizen(random);
		}
		foreach (Tile tile in city.location.GetTilesWithinRankDistance(1)) {
			if (Tile.IsTileValid(tile) && tile.CanReceivePollution()) {
				tile.Pollute();
			}
		}
		gameData.nuclearFallout += 1;
		if (city.owner.isHuman) {
			new MsgShowTemporaryPopup(city.owner.id, TrFormat("The nuclear plant in {0} has melted down! Half of the people are dead.", city.name), city.location).send();
		}
	}
}
