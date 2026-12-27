using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;

namespace C7Engine.AI;

// The AI's own offers of maps and of contacts with other civilizations. The
// Civ3 manual says rulers trade both, once each side knows the advance that
// allows it; which deals an AI looks for is our own model.
internal static class KnowledgeTradeAI {
	// Every explored square makes a map "new". Only a map that shows its
	// receiver at least this share of the world is worth a conversation.
	private const double WorthwhileShare = 0.03;

	// A straight swap is best, since it costs nobody anything. Otherwise one
	// side pays gold: first for introductions, then for maps.
	internal static (TradeOffer want, TradeOffer give)? Exchange(Player us, Player them, GameData game) {
		if (Refuses(us, them, game) || (!them.isHuman && Refuses(them, us, game))) return null;

		TradeOffer theirContacts = Contacts(them, us, game), ourContacts = Contacts(us, them, game);
		TradeOffer theirMap = Map(them, us, game), ourMap = Map(us, them, game);
		TradeOffer nothing = new();
		List<(TradeOffer want, TradeOffer give)> packages = [
			(Both(theirContacts, theirMap), Both(ourContacts, ourMap)),
			(theirContacts, ourContacts),
			(theirMap, ourMap),
			(theirContacts, ourMap),
			(theirMap, ourContacts),
			(theirContacts, nothing),
			(nothing, ourContacts),
			(theirMap, nothing),
			(nothing, ourMap),
		];
		// A bundle of introductions can exceed the budget even though
		// the contact needed for a charted expedition is affordable.
		// Only split legal offers. Keep the usual price and refusal checks.
		if (game.victoryConditions?.ReverseCaptureTheFlag == true && theirContacts.contacts.Count > 1
				&& us.units.Any(u => u.flagOrigin != null && !u.unitType.isFlag)) {
			foreach (Player contact in theirContacts.contacts.Where(p =>
					p.cities.Any(c => us.tileKnowledge.isTileKnown(c.location) && VictoryPoints.IsLocation(c.location)))) {
				var introduction = new TradeOffer { contacts = [contact] };
				packages.Add((introduction, ourMap));
				packages.Add((introduction, nothing));
			}
		}
		foreach (var (want, give) in packages) {
			if (want.IsEmpty() && give.IsEmpty()) continue;
			if (Priced(us, them, want, give, game) is { } deal) return deal;
		}
		return null;
	}

	// Neither a map nor an introduction goes to somebody we are about to
	// attack, or cannot stand.
	private static bool Refuses(Player giver, Player receiver, GameData game) =>
		PlayerRelationship.AtWar(giver, receiver) || giver.campaign?.Enemy == receiver.id
		|| Attitude.Of(giver, receiver, game) == Attitude.Band.Furious;

	// An enemy of the giver gets no new trading partners from it.
	private static TradeOffer Contacts(Player giver, Player receiver, GameData game) => new() {
		contacts = Trade.ContactsFor(game, giver, receiver)
			.Where(p => giver.isHuman || !PlayerRelationship.AtWar(giver, p)).ToList(),
	};

	private static TradeOffer Map(Player giver, Player receiver, GameData game) {
		if (!Trade.CanTradeMaps(giver) || !Trade.CanTradeMaps(receiver)) return new();
		double enough = game.map.tiles.Count * WorthwhileShare;
		int news = giver.tileKnowledge.knownTiles.Count(t => !receiver.tileKnowledge.isTileKnown(t));
		return new() { worldMap = news > 0 && news >= enough };
	}

	private static TradeOffer Both(TradeOffer contacts, TradeOffer map) => new() {
		contacts = contacts.contacts.ToList(),
		worldMap = map.worldMap,
	};

	// Settles the difference in gold. A human is asked for our price and may
	// haggle; another AI has to find the price worth paying too.
	private static (TradeOffer want, TradeOffer give)? Priced(Player us, Player them, TradeOffer want, TradeOffer give, GameData game) {
		int? margin = Negotiation.RequiredMargin(game, us, them, want, give);
		if (margin == null) return null;
		int due = give.GoldEquivalentFor(game, us) - want.GoldEquivalentFor(game, us) + margin.Value;
		if (!them.isHuman) {
			int? reverse = Negotiation.RequiredMargin(game, them, us, give, want);
			if (reverse == null) return null;
			int limit = give.GoldEquivalentFor(game, them) - want.GoldEquivalentFor(game, them) - reverse.Value;
			if (due > limit) return null;
			due = Math.Clamp(0, due, limit);
		}
		// Knowledge is a convenience: neither AI spends more than half of
		// what it can spare on it.
		Player payer = due > 0 ? them : us;
		int budget = payer.isHuman ? payer.gold : DomesticAI.SpendableGold(payer, game) / 2;
		if (Math.Abs(due) > Math.Max(0, budget)) return null;
		TradeOffer theirs = new(), ours = new();
		theirs.ReplaceWith(want);
		ours.ReplaceWith(give);
		if (due > 0) theirs.gold = due;
		if (due < 0) ours.gold = -due;
		return (theirs, ours);
	}

	// At most one such deal with each civilization at a time. Humans get
	// their offers through PlayerAI.ProposalFor, with its cooldown.
	internal static void TradeWithAIs(Player us, GameData game) {
		if (us.isHuman) return;
		foreach (Player them in game.GetKnownRivals(us)) {
			if (them.isHuman || !them.isIncludedInGame) continue;
			if (Exchange(us, them, game) is { } deal)
				us.ExecuteDeal(game, them, deal.want, deal.give);
		}
	}
}
