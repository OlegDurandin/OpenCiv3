using System.Linq;
using Serilog;

namespace C7GameData;

// A civilization's reputation for keeping its word, apart from what each
// leader feels about it (see Attitude). Per the Civ3 manual, a civ that
// breaks its deals finds that the other leaders no longer trust it: they
// will not take its payments over time (gold per turn, resources), only
// what it pays at once. Every leader knows it, and it is not forgotten.
//
// What counts as breaking one's word is our model: declaring war while
// agreements or per-turn deals with the victim are in force, cancelling an
// agreement before its term, a separate peace that breaks an alliance, and
// failing to pay the gold per turn one owes.
public static class Reputation {
	private static ILogger log = Log.ForContext(typeof(Reputation));

	public static void OnWordBroken(Player p, string how) {
		p.dealsBroken++;
		log.Information($"{p} broke its word ({how}); deals broken: {p.dealsBroken}");
	}

	public static bool TrustedWithCredit(Player p) => p.dealsBroken == 0;

	// Payments over time in the offer: gold per turn and resources.
	public static bool IsCredit(TradeOffer offer) => offer.goldPerTurn is > 0 || offer.resources.Count > 0;

	// Whether the AI refuses the other's offer because it pays over time and
	// the other can't be trusted to keep paying.
	public static bool RefusesCredit(Player other, TradeOffer otherGives) {
		return !TrustedWithCredit(other) && IsCredit(otherGives);
	}

	// Whether a war the aggressor declares on the defender breaks its word:
	// agreements or deals over time between them are cut short.
	public static bool WarBreaksDeals(Player aggressor, Player defender, int treatiesBroken) {
		return treatiesBroken > 0
			|| (PlayerRelationship.TryGetRelationship(aggressor, defender, out PlayerRelationship r)
				&& r.multiTurnDeals.Any(d => d.dealSubType is DealSubType.GoldPerTurn or DealSubType.ResourcePerTurn or DealSubType.LuxuryPerTurn));
	}
}
