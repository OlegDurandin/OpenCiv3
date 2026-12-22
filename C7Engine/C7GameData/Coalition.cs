using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

// Civ3's coalition victory. A scenario with locked alliances may set its
// victory type to "Coalition" (the editor's Locked Alliances page, BIQ GAME
// AllianceVictoryType = 1) rather than "Individual". Then "the criteria
// (score, victory points, culture and so on) are summed for all the players
// of a locked alliance. As soon as the coalition meets the scenario's victory
// conditions the game ends, and all the allies are winners" (Civilopedia
// GCON_Locked_Alliances). Civs outside any locked alliance play for
// themselves, as do all civs when the victory type is "Individual"; ordinary
// military alliances never share a victory.
public static class Coalition {
	public static bool On(GameData gameData) {
		return gameData.victoryConditions?.CoalitionVictory == true;
	}

	public static bool SameSide(GameData gameData, Player one, Player other) {
		return one == other
			|| (On(gameData) && one.alliance != null && other.alliance != null && one.alliance.name == other.alliance.name);
	}

	// The civs that win or lose together with this one, itself included,
	// and also those already destroyed.
	public static List<Player> Members(GameData gameData, Player player) {
		if (!On(gameData) || player.alliance == null) {
			return [player];
		}
		return gameData.players.Where(p => !p.isBarbarians && SameSide(gameData, player, p)).ToList();
	}

	public static List<Player> LivingMembers(GameData gameData, Player player) {
		return Members(gameData, player).Where(p => !p.defeated).ToList();
	}

	// The other sides still in the game: each a coalition or a lone civ.
	public static List<List<Player>> OtherSides(GameData gameData, Player player) {
		List<List<Player>> sides = [];
		foreach (Player p in gameData.players.Where(p => !p.isBarbarians && !p.defeated && !SameSide(gameData, player, p))) {
			if (!sides.Any(side => SameSide(gameData, side[0], p))) {
				sides.Add(LivingMembers(gameData, p));
			}
		}
		return sides;
	}

	// The score that decides between winners, summed over the coalition.
	public static float Score(GameData gameData, Player player) {
		return Members(gameData, player).Sum(p => gameData.history != null && gameData.history.TryGetValue(p.id.ToString(), out List<HistTurnRecord> h)
			? h.LastOrDefault()?.Score ?? 0 : 0);
	}
}
