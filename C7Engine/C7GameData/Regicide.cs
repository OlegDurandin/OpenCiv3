using System.Linq;
using C7Engine;
using Serilog;

namespace C7GameData;

// Civ3's regicide, mass regicide and elimination (manual pp. 176-177,
// Civilopedia GCON_Short_Game_Modes).
//
// Regicide: "every civilization starts the game with a 'king' unit. Each
// civilization's king is its great leader - for example, the American's
// king is Abraham Lincoln. ... When your king is killed, your civilization
// is eliminated from the game." Mass regicide: "every civilization starts
// the game with multiple king units. Your civilization is eliminated when
// all of your king units are killed." The manual gives no number; players
// report seven (Rules.MassRegicideKings).
//
// Elimination: "when you lose a city - any city - your entire civilization
// is eliminated from the game." The editor lets a scenario allow more lost
// cities (Rules.CityEliminationCount). We count the cities enemies capture or
// raze and those that defect to another civ's culture, not those traded
// away.
//
// An eliminated civilization's "troops, workers, colonies, airfields and
// cities vanish or turn into ruins" (Civilopedia). In all three modes the
// last civilization standing wins (ConquestVictory).
public static class Regicide {
	private static readonly ILogger log = Log.ForContext(typeof(Regicide));

	public static bool KingsMatter(GameData gameData) {
		return gameData.victoryConditions is { Regicide: true } or { MassRegicide: true };
	}

	public static bool EliminationOn(GameData gameData) {
		return gameData.victoryConditions is { CityElimination: true };
	}

	// Whether the game is played until one civilization is left, which
	// these modes need even without the conquest victory.
	public static bool LastCivStandingWins(VictoryConditions conditions) {
		return conditions is { AllowConquestVictory: true } or { Regicide: true } or { MassRegicide: true } or { CityElimination: true };
	}

	// How many kings each civilization starts with, 0 without regicide.
	public static int StartingKings(VictoryConditions conditions, Rules rules) {
		if (conditions is { MassRegicide: true }) {
			return System.Math.Max(1, rules.MassRegicideKings);
		}
		return conditions is { Regicide: true } ? 1 : 0;
	}

	public static bool LostLastKing(GameData gameData, Player player) {
		return KingsMatter(gameData) && !player.units.Any(u => u.unitType.isKing);
	}

	// `loser` lost a city to another civilization.
	public static void OnCityLost(GameData gameData, Player loser) {
		if (!EliminationOn(gameData) || loser.isBarbarians || loser.defeated) {
			return;
		}
		++loser.citiesLost;
		if (loser.citiesLost >= System.Math.Max(1, gameData.rules.CityEliminationCount)) {
			log.Information($"{loser} has lost {loser.citiesLost} cities and is eliminated");
			Eliminate(gameData, loser);
		}
	}

	// Ends the civilization: its cities are destroyed, then its units.
	public static void Eliminate(GameData gameData, Player player) {
		if (player.defeated) {
			return;
		}
		log.Information($"{player} is eliminated");
		foreach (City city in player.cities.ToList()) {
			if (player.defeated) {
				break;
			}
			CityInteractions.DestroyCity(city);
		}
		gameData.DestroyCivilization(player);
	}
}
