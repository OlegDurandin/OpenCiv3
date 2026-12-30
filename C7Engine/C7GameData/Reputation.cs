using System;
using System.Linq;
using C7Engine;
using Serilog;

namespace C7GameData;

// A civilization's reputation for keeping its word, apart from what each
// leader feels about it (see Attitude). Per the Civ3 manual, breaking
// alliances or treaties blackens it in the eyes of everyone, makes it
// "difficult, if not impossible, to get anyone to trust you", and the black
// marks are only partially erased over long periods of keeping one's word.
//
// The rest is our model, after what players report of Civ3: the leaders no
// longer advance goods against promises from an unreliable partner.
// Breaking one's word means
// declaring war while agreements or per-turn deals with the victim are in
// force, cancelling an agreement before its term, a separate peace that
// breaks an alliance, or failing to pay the gold per turn one owes. A mark
// fades after MarkFadesAfterTurns turns without a new one.
public static class Reputation {
	private static ILogger log = Log.ForContext(typeof(Reputation));

	public const int MarkFadesAfterTurns = 50;

	public static void OnWordBroken(Player p, string how, Player victim = null) {
		if (victim != null)
			p.brokenDealPartners.Add(victim.id);
		p.dealsBroken++;
		p.lastWordBrokenTurn = EngineStorage.gameData?.turn ?? 0;
		log.Information($"{p} broke its word ({how}); deals broken: {p.dealsBroken}");
	}

	// Pre-history saves recorded only a count. Keep those marks global
	// until they fade. A known victim's current enemies discount its report.
	public static int KnownBreaches(Player p, Player observer) {
		if (observer == null || observer == p || p.dealsBroken == 0) return p.dealsBroken;
		return p.dealsBroken - p.brokenDealPartners.Count
			+ p.brokenDealPartners.Count(id => HearsReport(observer, id));
	}

	private static bool HearsReport(Player observer, ID victim) {
		if (observer.id == victim) return true;
		if (observer.playerRelationships.TryGetValue(victim, out var relation)) return !relation.AtWar();
		// Eliminated leaders retain their own contact lists.
		return EngineStorage.gameData?.GetPlayer(victim) is { defeated: true } former
			&& former.playerRelationships.ContainsKey(observer.id);
	}

	internal static bool KnowsPassageAbuse(Player observer, Player other, GameData game) =>
		other.abusedRightOfPassage && KnowsViolation(observer, other, game, r => r.passageAbuseCount, true);

	internal static bool KnowsBrokenAlliance(Player observer, Player other, GameData game) =>
		KnowsViolation(observer, other, game, r => r.brokenAllianceCount, false);

	private static bool KnowsViolation(Player observer, Player other, GameData game,
			Func<PlayerRelationship, int> count, bool legacyFlag) {
		bool attributed = false;
		foreach (var victim in game.players) {
			if (!victim.playerRelationships.TryGetValue(other.id, out var report) || count(report) <= 0)
				continue;
			attributed = true;
			if (HearsReport(observer, victim.id)) return true;
		}
		return legacyFlag && !attributed; // Old saves have only the global passage flag.
	}

	public static bool TrustedWithCredit(Player p, Player observer = null) => KnownBreaches(p, observer) == 0;

	// The turns until the player's next mark fades, or 0 if it has none.
	public static int TurnsUntilAMarkFades(Player p, int turn) {
		return p.dealsBroken == 0 ? 0 : Math.Max(1, p.lastWordBrokenTurn + MarkFadesAfterTurns - turn);
	}

	// Each turn, a civ that has kept its word long enough loses a mark.
	public static void DoTurn(GameData gameData) {
		foreach (Player p in gameData.players) {
			if (p.dealsBroken > 0 && gameData.turn - p.lastWordBrokenTurn >= MarkFadesAfterTurns) {
				// Unattributed marks from old saves precede the recorded ones.
				if (p.dealsBroken == p.brokenDealPartners.Count)
					p.brokenDealPartners.RemoveAt(0);
				p.dealsBroken--;
				p.lastWordBrokenTurn = gameData.turn;
			}
		}
	}

	// Payments over time in the offer: gold per turn and resources.
	public static bool IsCredit(TradeOffer offer) => offer.goldPerTurn is > 0 || offer.resources.Count > 0;

	// A resource export always risks the supplier's reputation. Paying
	// installments for ongoing imports leaves no up-front goods at risk.
	// https://civfanatics.com/civ3/strategy/game-mechanics/trading-reputation/
	public static bool RefusesCredit(Player ai, Player other, TradeOffer otherGives, TradeOffer aiGives) {
		if (TrustedWithCredit(other, ai)) return false;
		if (otherGives.partOfPeaceTreaty || aiGives.partOfPeaceTreaty) return false;
		return otherGives.resources.Count > 0
			|| (otherGives.goldPerTurn > 0 && aiGives.HasUpfrontGoods());
	}

	// Whether a war the aggressor declares on the defender breaks its word:
	// agreements or deals over time between them are cut short.
	public static bool WarBreaksDeals(Player aggressor, Player defender, int treatiesBroken, int turn) {
		return treatiesBroken > 0
			|| (PlayerRelationship.TryGetRelationship(aggressor, defender, out PlayerRelationship r)
				&& r.multiTurnDeals.Any(d => d.dealDetails == DealDetails.Outbound && d.TurnsRemaining(turn) > 0
					&& (d.dealSubType is DealSubType.ResourcePerTurn or DealSubType.LuxuryPerTurn
						|| (d.dealSubType == DealSubType.GoldPerTurn && !d.paysForResources))));
	}
}
