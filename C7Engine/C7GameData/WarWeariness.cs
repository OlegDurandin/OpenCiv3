using System;
using System.Linq;
using C7GameData.Save;

namespace C7GameData;

// War weariness: citizens of representative governments growing unhappy
// during long wars.
//
// What Civ3 documents (manual and Civilopedia):
// - It only applies under some governments: in the Civ3 rules Republic and
//   Feudalism have a low level, Democracy a high one (Government.warWeariness).
// - It grows with time spent at war, our units in the enemy's territory,
//   enemy units in our territory, declaring war and fighting battles.
// - If we started the war, people tolerate it for a while and then become
//   very unhappy. If war was declared on us, they are more tolerant, and
//   being declared on decreases war weariness.
// - Police Stations reduce it in their city, Universal Suffrage in all
//   cities, and the only way to end it is to end the war.
// - Civ3 tracks war weariness points per opponent and turns them into a
//   percentage of each city's citizens made unhappy.
//
// The exact Civ3 numbers aren't documented, so the constants below are our
// own approximation of that behavior.
public static class WarWeariness {
	// Points gained per turn of a war we started.
	public const int POINTS_PER_TURN_AS_AGGRESSOR = 1;
	// Points gained per turn while we have units in the enemy's territory,
	// and while they have units in ours.
	public const int POINTS_PER_TURN_FOR_UNITS_IN_ENEMY_TERRITORY = 1;
	public const int POINTS_PER_TURN_FOR_ENEMY_UNITS_IN_OUR_TERRITORY = 1;
	// Points gained by both sides for each battle between them.
	public const int POINTS_PER_BATTLE = 1;
	// Points that are tolerated before anyone becomes unhappy.
	public const int TOLERATED_POINTS = 10;
	// Percent of citizens made unhappy per point above the tolerated amount,
	// multiplied by the government's war weariness level.
	public const int UNHAPPY_PERCENT_PER_POINT = 1;
	public const int MAX_UNHAPPY_PERCENT = 100;

	public static void OnWarDeclared(PlayerRelationship aggressorToDefender, PlayerRelationship defenderToAggressor) {
		aggressorToDefender.startedCurrentWar = true;
		defenderToAggressor.startedCurrentWar = false;
		// Being declared on calms people down.
		defenderToAggressor.warWearinessPoints /= 2;
	}

	public static void OnPeace(PlayerRelationship left, PlayerRelationship right) {
		foreach (PlayerRelationship relationship in new[] { left, right }) {
			relationship.warWearinessPoints = 0;
			relationship.startedCurrentWar = false;
		}
	}

	public static void OnBattle(Player attacker, Player defender) {
		AddPoints(attacker, defender, POINTS_PER_BATTLE);
		AddPoints(defender, attacker, POINTS_PER_BATTLE);
	}

	// Called once per turn for each player.
	public static void AccumulateTurn(Player player, GameData gameData) {
		foreach (Player enemy in gameData.players) {
			if (enemy == player || enemy.isBarbarians || !PlayerRelationship.TryGetRelationship(player, enemy, out PlayerRelationship relationship)
				|| !relationship.AtWar()) {
				continue;
			}

			if (relationship.startedCurrentWar) {
				relationship.warWearinessPoints += POINTS_PER_TURN_AS_AGGRESSOR;
			}
			if (player.units.Any(u => u.IsCombatUnit() && u.location?.OwningPlayer() == enemy)) {
				relationship.warWearinessPoints += POINTS_PER_TURN_FOR_UNITS_IN_ENEMY_TERRITORY;
			}
			if (enemy.units.Any(u => u.IsCombatUnit() && u.location?.OwningPlayer() == player)) {
				relationship.warWearinessPoints += POINTS_PER_TURN_FOR_ENEMY_UNITS_IN_OUR_TERRITORY;
			}
		}
	}

	// The percent of each city's citizens that war weariness makes unhappy,
	// before Police Stations and Universal Suffrage.
	public static int UnhappyPercent(Player player, PlayerRelationship excluding = null) {
		int level = player.government?.warWeariness ?? 0;
		if (level <= 0) {
			return 0;
		}

		int points = player.playerRelationships.Values.Where(r => r != excluding && r.AtWar()).Sum(r => r.warWearinessPoints);
		int percent = (points - TOLERATED_POINTS) * UNHAPPY_PERCENT_PER_POINT * level;
		return Math.Clamp(percent, 0, MAX_UNHAPPY_PERCENT);
	}

	// The number of citizens in the city made unhappy by war weariness.
	public static int UnhappyCitizens(City city) {
		int percent = UnhappyPercent(city.owner);
		if (percent == 0) {
			return 0;
		}

		bool reduced = city.GetBuildings().Any(cb => !cb.building.IsObsolete(city.owner) && cb.building.reducesWarWeariness)
			|| city.owner.OwnsBuilding(b => b.HasWonderFlag(SaveBuilding.WonderFlag.ReducesWarWearinessAllCities));
		if (reduced) {
			percent /= 2;
		}
		return city.residents.Count * percent / 100;
	}

	private static void AddPoints(Player player, Player enemy, int points) {
		if (player.isBarbarians || enemy.isBarbarians) {
			return;
		}
		if (PlayerRelationship.TryGetRelationship(player, enemy, out PlayerRelationship relationship)) {
			relationship.warWearinessPoints += points;
		}
	}
}
