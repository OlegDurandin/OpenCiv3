using System;
using System.Linq;
using C7Engine;
using C7GameData.Save;

namespace C7GameData;

// Oystein's measurements for Civ3, applied symmetrically to humans and AI.
// https://civfanatics.com/civ3/strategy/game-mechanics/how-does-war-weariness-work/
public static class WarWeariness {
	public const int TOLERATED_POINTS = 30;

	public static void OnWarDeclared(PlayerRelationship aggressor, PlayerRelationship defender, bool provoked = false) {
		aggressor.startedCurrentWar = true;
		defender.startedCurrentWar = false;
		if (!provoked)
			defender.warWearinessPoints = Math.Max(-30, defender.warWearinessPoints - 30);
	}

	public static void OnPeace(PlayerRelationship left, PlayerRelationship right) {
		// Stop both mood effects immediately, but retain the cost of a recent
		// war in case fighting resumes before it is forgotten.
		foreach (var relationship in new[] { left, right }) {
			relationship.warWearinessPoints = Math.Max(0, relationship.warWearinessPoints);
			relationship.startedCurrentWar = false;
		}
	}

	internal static void OnBattle(Player attacker, Player defender, bool attackerKilled) {
		AddPoints(defender, attacker, 2);
		if (attackerKilled) AddPoints(attacker, defender, 2);
	}

	internal static void OnCityLost(City city, Player attacker) =>
		AddPoints(city.owner, attacker, city.residents.Count == 1 ? 16 : 17);

	internal static void OnLoss(Player victim, Player attacker) => AddPoints(victim, attacker, 1);

	private static void AddPoints(Player victim, Player attacker, int points) {
		if (PlayerRelationship.TryGetRelationship(victim, attacker, out var relation) && relation.AtWar())
			relation.warWearinessPoints += points;
	}

	private static bool Inside(Player visitor, Player host) =>
		visitor.units.Any(u => u.location?.OwningPlayer() == host);

	// Follows the turns of the player's cities. The government falls over the
	// points the player saw, before this turn's are added (0x560cb8, 0x500b70).
	public static void DoTurn(Player player, GameData gameData) {
		if (WouldRevolt(player, player.government, gameData) && player.BeginRevolution(gameData, collapse: true)) {
			if (player.isHuman)
				new MsgShowTemporaryPopup(player.id, Translation.Tr("War weariness has brought down our government!"), player.cities[0].location).send();
		}
		AccumulateTurn(player, gameData);
	}

	public static void AccumulateTurn(Player player, GameData gameData) {
		foreach (Player enemy in gameData.players) {
			if (!PlayerRelationship.TryGetRelationship(player, enemy, out var r)) continue;
			int points = r.warWearinessPoints;
			// A quiet turn removes one additional point above the first
			// threshold. Both reductions use the starting score (121 -> 113).
			if (!r.AtWar() && points <= 0) continue;
			bool abroad = Inside(player, enemy);
			if (r.AtWar() && abroad)
				points++;
			else if (points > TOLERATED_POINTS && !abroad && !Inside(enemy, player))
				points--;
			if (!r.AtWar())
				points -= (int)Math.Ceiling(r.warWearinessPoints / 20.0);
			r.warWearinessPoints = points;
		}
	}

	// A government with high weariness collapses once the points of our wars,
	// averaged over every living civilization we know, at war with us or not,
	// exceed 90 (Conquests, 0x560cb8 and 0x500850). Nothing else topples a
	// government: riots never do.
	internal static bool WouldRevolt(Player player, Government government, GameData gameData) {
		if (government is not { warWeariness: >= 2, transitionType: false }) return false;
		int known = 0, points = 0;
		foreach (Player other in gameData.players) {
			if (other == player || other.isBarbarians || other.defeated
					|| !PlayerRelationship.TryGetRelationship(player, other, out var r)) continue;
			known++;
			if (r.AtWar()) points += r.warWearinessPoints;
		}
		return known > 0 && points / known > 90;
	}

	private static int Percent(int level, int points) {
		if (level <= 0 || points <= TOLERATED_POINTS) return 0;
		if (level >= 2) return points <= 60 ? 50 : 100;
		return points <= 60 ? 25 : points <= 120 ? 50 : 100;
	}

	// Peace negotiations compare unrest with and without a particular front.
	public static int UnhappyPercent(Player player, PlayerRelationship excluding = null) {
		int level = player.government?.warWeariness ?? 0;
		int total = 0;
		foreach (var r in player.playerRelationships.Values)
			if (r != excluding && r.AtWar()) total += Percent(level, r.warWearinessPoints);
		return Math.Min(100, total);
	}

	// Round each front separately, then apply city-wide relief. War happiness
	// also works under governments immune to weariness.
	public static int HappyCitizens(City city) {
		int count = city.residents.Count;
		if (count < 4) return 0;
		int fronts = city.owner.playerRelationships.Values.Count(r => r.AtWar() && r.warWearinessPoints < 0);
		return Math.Min(count, fronts * (count / 4));
	}

	public static int UnhappyCitizens(City city) {
		int level = city.owner.government?.warWeariness ?? 0;
		if (level <= 0) return 0;
		int count = city.residents.Count;
		int unhappy = 0;
		foreach (var r in city.owner.playerRelationships.Values)
			if (r.AtWar()) unhappy += count * Percent(level, r.warWearinessPoints) / 100;
		if (unhappy == 0) return 0;
		if (city.ActiveBuildings().Any(b => b.reducesWarWeariness)) unhappy -= count / 4;
		if (city.owner.OwnsBuilding(b => b.HasWonderFlag(SaveBuilding.WonderFlag.ReducesWarWearinessAllCities))) unhappy--;
		return Math.Clamp(unhappy, 0, count);
	}
}
