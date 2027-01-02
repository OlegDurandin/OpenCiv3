using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;

namespace C7Engine;

// What happens in a city between two turns, in the order of Conquests
// (0x4bea00). Civilizations follow one another, and each finishes with one
// city before it turns to the next (0x560000):
//
// 1. The city may go over to another civilization. The disorder or the
//    celebration of last turn counts. A city that leaves does nothing more for
//    its old owner, but works for the new one if their turn is still to come.
// 2. Foreigners assimilate and resisters are quelled.
// 3. Pollution, disease, and a meltdown if last turn ended in disorder.
// 4. Disorder begins, goes on with a riot, or ends. Then celebrations do.
//    Both act at once on what the city makes this turn.
// 5. The city grows, builds, and last of all makes culture, also from what it
//    has just built. New squares are there for the next turn.
//
// Ours: wonders that produce units do so after production rather than after
// step 1, as they go by the calendar and not by a count of their own.
public static class CityTurn {
	// The turns of all the cities of a player.
	public static async Task PlayAll(Player player, GameData gameData, Random random) {
		// A copy: cities can change hands on the way.
		foreach (City city in player.cities.ToList()) {
			if (city.owner == player && gameData.cities.Contains(city)) {
				await Play(city, gameData, random);
			}
		}
		// The loss of a capital weakens the other cities once (0x560055).
		player.justLostCapital = false;
	}

	public static async Task Play(City city, GameData gameData, Random random) {
		if (await CultureFlip.CheckCity(city, gameData)) {
			return;
		}

		Resistance.Assimilate(city);
		Resistance.QuellResisters(city, gameData);

		CityPollution.DoTurn(city, gameData, random);
		TropicalDisease.StrikeCity(city, random);
		NuclearMeltdown.DoTurn(gameData, city, random);

		city.UpdateDisorder(gameData);
		Riots.DoTurn(city, gameData, random);
		city.UpdateCelebration();
		// The anger the player saw during the turn has had its effect.
		city.WearOffAnger();

		city.HandleCityGrowth(gameData);
		city.HandleCityProduction(gameData);
		WonderEffects.ProduceUnits(gameData, city, city.GetAccessibleResources(gameData));

		if (city.UpdateCultureAndCheckForExpansion()) {
			gameData.UpdateTileOwners();
			new MsgShowTemporaryPopup(city.owner.id, Translation.Tr("Our cultural influence is expanding!"), city.location).send();
			// A new resource may now be part of the trade network.
			gameData.InvalidateCachedTradeNetwork();
		}
	}
}
