using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

// What the Foreign Advisor shows a player about the civs it has met: who is
// at war or allied with whom, and, through an embassy, the details of a
// civ (per the Civ3 manual, an embassy gives the Foreign Advisor much more
// to report on).
public static class ForeignRelations {
	public enum Link { None, War, Alliance }

	// The civs the viewer has met and that are still in the game.
	public static List<Player> KnownCivs(Player viewer, GameData gameData) {
		return gameData.players
			.Where(p => p != viewer && !p.isBarbarians && !p.defeated && p.isIncludedInGame && viewer.playerRelationships.ContainsKey(p.id))
			.ToList();
	}

	// How two civs stand with each other: at war, bound by a pact or an
	// alliance, or neither.
	public static Link Between(Player a, Player b) {
		if (!PlayerRelationship.TryGetRelationship(a, b, out PlayerRelationship r)) {
			return Link.None;
		}
		if (r.AtWar()) {
			return Link.War;
		}
		if (r.multiTurnDeals.Any(d => d.dealSubType == DealSubType.MilitaryAlliance || d.dealSubType == DealSubType.MutualProtectionPact)) {
			return Link.Alliance;
		}
		return Link.None;
	}

	// Whether the viewer has an embassy or a spy to learn the other's details
	// from; a spy keeps reporting in war (see Espionage).
	public static bool CanSeeDetails(Player viewer, Player other) => Treaties.HasEmbassy(viewer, other) || Espionage.HasSpy(viewer, other);

	// The civs the other is at war with, of those the viewer has met.
	public static List<Player> EnemiesOf(Player other, Player viewer, GameData gameData) {
		return KnownCivs(viewer, gameData).Where(p => p != other && Between(other, p) == Link.War)
			.Concat(Between(other, viewer) == Link.War ? new[] { viewer } : new Player[0])
			.ToList();
	}

	// The gold per turn and resource deals running between the two, from
	// the viewer's side: whether the viewer gives, and what.
	public static List<(MultiTurnDeal deal, bool viewerGives)> DealsBetween(Player viewer, Player other) {
		if (!PlayerRelationship.TryGetRelationship(viewer, other, out PlayerRelationship r)) {
			return new();
		}
		return r.multiTurnDeals
			.Where(d => d.dealSubType == DealSubType.GoldPerTurn || d.dealSubType == DealSubType.ResourcePerTurn
				|| d.dealSubType == DealSubType.LuxuryPerTurn)
			.Select(d => (d, d.dealDetails == DealDetails.Outbound))
			.ToList();
	}
}
