using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine.AI;

namespace C7GameData;

// The deal screen's "What will you give us for this?" and "What do you want
// for this?" (Civ3 manual, chapter 12): the AI fills in its own side for
// what we offer, or ours for what we ask, with a deal it would accept (see
// Player.WouldAcceptDealFrom). Which items it picks is our own model: the
// most valuable that still fit, then gold to make up the difference.
public static class Negotiation {
	public enum Response { Accept, WeakRejection, NeutralRejection, StrongRejection, Refuse }

	// Conquests 0x440f60 compares integer thresholds strictly. In
	// particular, exactly seven eighths still gets the neutral response.
	internal static Response Compare(long offered, long needed) {
		if (offered >= needed) return Response.Accept;
		if (offered > needed * 7 / 8) return Response.WeakRejection;
		if (offered > needed / 2) return Response.NeutralRejection;
		return Response.StrongRejection;
	}

	public static Response Evaluate(GameData game, Player ai, Player other, TradeOffer otherGives, TradeOffer aiGives) {
		if (!Trade.CanSettleGold(ai, aiGives, other, otherGives)) return Response.Refuse;
		int? margin = RequiredMargin(game, ai, other, otherGives, aiGives);
		if (!margin.HasValue) return Response.Refuse;
		return Compare(otherGives.GoldEquivalentFor(game, ai, other), (long)aiGives.GoldEquivalentFor(game, other, ai) + margin.Value);
	}

	// Minimum net value the AI must receive. A losing side can pay for
	// peace. A null price means no amount of gold would change its mind.
	public static int? RequiredMargin(GameData game, Player ai, Player other, TradeOffer otherGives, TradeOffer aiGives) {
		if (!Trade.ValidDraft(game, ai, aiGives, other, otherGives)) return null;

		// Check both budgets even when the offer came directly from the
		// player. Computing a surplus can be expensive in large empires.
		bool peace = otherGives.partOfPeaceTreaty;
		if (otherGives.goldPerTurn > 0 && otherGives.goldPerTurn > Trade.MaxGoldPerTurn(other)) return null;
		if (aiGives.goldPerTurn > 0 && aiGives.goldPerTurn > Trade.MaxGoldPerTurn(ai) / (peace ? 2 : 1)) return null;
		// A peace treaty doesn't lift a third party's embargo.
		bool resources = aiGives.resources.Count > 0 || otherGives.resources.Count > 0;
		if (resources && Treaties.Embargoed(ai, other)) return null;
		// A draft may outlive its road, surplus or the buyer's shortage.
		// Wartime connectivity changes when the peace treaty takes effect.
		if (resources && !peace) {
			bool Available(Player from, Player to, TradeOffer offer) {
				if (offer.resources.Count == 0) return true;
				var available = Trade.ResourcesFor(game, from, to);
				return offer.resources.All(r => available.Remove(r));
			}
			if (!Available(ai, other, aiGives) || !Available(other, ai, otherGives)) return null;
		}
		if (peace) {
			if (!ai.WillAcceptCommunicationFrom(other, game.turn)) return null;
			// Conquests skips the ordinary credit veto for a peace offer.
			// Still reject promises invalidated by the separate peace itself.
			if ((Reputation.IsCredit(otherGives) && Treaties.HasAllianceAgainst(other, ai, game.turn))
					|| (Reputation.IsCredit(aiGives) && Treaties.HasAllianceAgainst(ai, other, game.turn))) {
				return null;
			}
			return PeaceTalks.Price(ai, other, game);
		}
		if (aiGives.cities.Count > 0 || Reputation.RefusesCredit(ai, other, otherGives, aiGives)
			|| aiGives.techs.Any(t => EconomicAI.WithholdTech(ai, other, t, game))) {
			return null;
		}
		if (resources) {
			if (ai.campaign?.Enemy == other.id
					|| aiGives.resources.Any(r => EconomicAI.WithholdResource(ai, other, r, game))) return null;
		}
		TradeOffer terms = otherGives.HasAgreements() ? otherGives : aiGives;
		return terms.HasAgreements() ? Treaties.Price(ai, other, terms, game) : 0;
	}

	// Quote a price for the exact items on the table. The caller can
	// preview or discard the quote without changing either original offer.
	public static (TradeOffer otherGives, TradeOffer aiGives)? CounterOffer(GameData game, Player ai, Player other,
			TradeOffer otherGives, TradeOffer aiGives) {
		int? margin = RequiredMargin(game, ai, other, otherGives, aiGives);
		if (!margin.HasValue) {
			return null;
		}

		TradeOffer payment = new();
		TradeOffer goods = new();
		payment.ReplaceWith(otherGives);
		goods.ReplaceWith(aiGives);
		payment.gold = goods.gold = null;
		int due = goods.GoldEquivalentFor(game, other, ai) + margin.Value - payment.GoldEquivalentFor(game, ai, other);
		// Match unsolicited peace terms when neither side has already
		// specified installments. Keep all non-cash items on the table.
		if (payment.partOfPeaceTreaty && payment.goldPerTurn == null && goods.goldPerTurn == null) {
			var terms = due > 0 ? PeaceTalks.Payment(other, ai, due, game)
				: PeaceTalks.Payment(ai, other, -due, game);
			if (terms != null) {
				var payer = due > 0 ? payment : goods;
				payer.gold = terms.gold;
				payer.goldPerTurn = terms.goldPerTurn;
				return (payment, goods);
			}
		}
		if (due > Math.Max(0, other.gold)) {
			if (PlayerRelationship.AtWar(ai, other) || goods.goldPerTurn > 0) {
				return null;
			}
			int duration = Trade.InstallmentValue(game);
			int extra = (due - Math.Max(0, other.gold) + duration - 1) / duration;
			int perTurn = (payment.goldPerTurn ?? 0) + extra;
			if (perTurn > Trade.MaxGoldPerTurn(other)) {
				return null;
			}
			payment.goldPerTurn = perTurn;
			due = Math.Max(0, due - extra * duration);
		}
		if (due > 0) {
			payment.gold = due;
		} else if (due < 0) {
			int available = payment.partOfPeaceTreaty ? ai.gold : DomesticAI.SpendableGold(ai, game);
			if (available > 0) goods.gold = Math.Min(-due, available);
		}
		// Never turn a request into an unsolicited gift or an empty deal.
		if (goods.IsEmpty() && !goods.HasAgreements() && !goods.partOfPeaceTreaty) {
			return null;
		}
		// Repricing can turn an exchange of ongoing supplies into a loan.
		return ai.WouldAcceptDealFrom(game, other, payment, goods) ? (payment, goods) : null;
	}

	// The items the giver could hand the receiver at peace, one offer each.
	private static List<TradeOffer> ItemsOf(GameData gameData, Player giver, Player receiver) {
		List<TradeOffer> items = new();
		items.AddRange(gameData.techs
			.Where(t => Trade.CanTransferTech(giver, receiver, t)
				&& !EconomicAI.WithholdTech(giver, receiver, t, gameData))
			.Select(t => new TradeOffer { techs = { t } }));
		items.AddRange(Trade.ResourcesFor(gameData, giver, receiver)
			.Where(r => !EconomicAI.WithholdResource(giver, receiver, r, gameData))
			.Select(r => new TradeOffer { resources = { r } }));
		if (Trade.CanGiveWorldMap(giver, receiver)) {
			items.Add(new TradeOffer { worldMap = true });
		} else if (Trade.CanGiveTerritoryMap(giver, receiver)) {
			items.Add(new TradeOffer { territoryMap = true });
		}
		items.AddRange(Trade.ContactsFor(gameData, giver, receiver).Select(p => new TradeOffer { contacts = { p } }));
		items.AddRange(Trade.WorkersFor(giver).Select(w => new TradeOffer { workers = { w } }));
		return items;
	}

	private static void Add(TradeOffer to, TradeOffer item) {
		to.techs.AddRange(item.techs);
		to.resources.AddRange(item.resources);
		to.worldMap |= item.worldMap;
		to.territoryMap |= item.territoryMap;
		to.contacts.AddRange(item.contacts);
		to.workers.AddRange(item.workers);
	}

	private static TradeOffer AgreementsOf(TradeOffer offer) {
		return new TradeOffer {
			rightOfPassage = offer.rightOfPassage,
			mutualProtection = offer.mutualProtection,
			allianceAgainst = offer.allianceAgainst,
			embargoAgainst = offer.embargoAgainst,
		};
	}

	// What the AI would give for what the other offers, or null if nothing:
	// as much as the offer is worth to it, less what it asks for the
	// agreements on the table.
	public static TradeOffer WhatWillYouGive(GameData gameData, Player ai, Player other, TradeOffer otherGives) {
		TradeOffer result = AgreementsOf(otherGives);
		int? margin = RequiredMargin(gameData, ai, other, otherGives, result);
		if (!margin.HasValue) return null;
		int budget = otherGives.GoldEquivalentFor(gameData, ai, other) - margin.Value;
		var items = ItemsOf(gameData, ai, other)
			.Where(i => !Reputation.RefusesCredit(ai, other, otherGives, i))
			.Select(i => (item: i, value: i.GoldEquivalentFor(gameData, other, ai)));
		foreach (var (item, value) in items.OrderByDescending(i => i.value)) {
			if (value > 0 && value <= budget) {
				Add(result, item);
				budget -= value;
			}
		}
		int gold = Math.Min(budget, Math.Max(0, DomesticAI.SpendableGold(ai, gameData)));
		if (gold > 0) {
			result.gold = gold;
			if (Reputation.RefusesCredit(ai, other, otherGives, result)) result.gold = null;
		}
		return !result.IsEmpty() && ai.WouldAcceptDealFrom(gameData, other, otherGives, result) ? result : null;
	}

	// What the AI would want from the other for what it asks, or null if the
	// other has nothing that would do: its most valuable items that don't
	// overshoot, then gold, then gold per turn, and if that is still not
	// enough, the cheapest item that covers the rest.
	public static TradeOffer WhatDoYouWant(GameData gameData, Player ai, Player other, TradeOffer aiGives) {
		TradeOffer result = AgreementsOf(aiGives);
		int? margin = RequiredMargin(gameData, ai, other, result, aiGives);
		if (!margin.HasValue) return null;
		int need = aiGives.GoldEquivalentFor(gameData, other, ai) + margin.Value;
		var items = ItemsOf(gameData, other, ai)
			.Where(i => !Reputation.RefusesCredit(ai, other, i, aiGives))
			.Select(i => (item: i, value: i.GoldEquivalentFor(gameData, ai, other)))
			.OrderByDescending(i => i.value);
		List<(TradeOffer item, int value)> selected = new();
		TradeOffer cover = null;
		int coverPrice = 0;
		foreach (var (item, value) in items) {
			if (need <= 0 || value <= 0) break;
			if (value > need) {
				// Descending prices leave the cheapest unused item as a fallback.
				cover = item;
				coverPrice = value;
				continue;
			}
			selected.Add((item, value));
			Add(result, item);
			need -= value;
		}
		if (need > 0) {
			int duration = Trade.InstallmentValue(gameData);
			int shortfall = Math.Max(0, need - Math.Max(0, other.gold));
			int perTurn = (shortfall + duration - 1) / duration;
			if (perTurn > 0) result.goldPerTurn = perTurn;
			// Subtract the entire installment stream before asking for cash.
			// E.g. 39 in the treasury and a price of 40 means 22 now + 1/turn.
			int cash = need - perTurn * duration;
			if (cash > 0) result.gold = cash;
			if (perTurn > 0 && (perTurn > Trade.MaxGoldPerTurn(other)
					|| Reputation.RefusesCredit(ai, other, result, aiGives))) {
				if (cover == null) return null;
				result = AgreementsOf(aiGives);
				Add(result, cover);
				// Drop earlier items the larger fallback made unnecessary.
				int excess = coverPrice - need;
				foreach (var (item, value) in selected) {
					if (value <= excess) excess -= value;
					else Add(result, item);
				}
			}
		}
		return (!result.IsEmpty() || result.HasAgreements()) && ai.WouldAcceptDealFrom(gameData, other, result, aiGives)
			? result : null;
	}
}
