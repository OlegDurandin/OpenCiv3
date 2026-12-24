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
	// Minimum net value the AI must receive. A losing side can pay for
	// peace. A null price means no amount of gold would change its mind.
	public static int? RequiredMargin(GameData game, Player ai, Player other, TradeOffer otherGives, TradeOffer aiGives) {
		if (otherGives.partOfPeaceTreaty || aiGives.partOfPeaceTreaty || PlayerRelationship.AtWar(ai, other)) {
			if (aiGives.goldPerTurn > 0 && aiGives.goldPerTurn > Trade.MaxGoldPerTurn(ai) / 2) {
				return null;
			}
			if (Reputation.IsCredit(otherGives) && (!PeaceTalks.CanPromisePayments(other, ai, game)
				|| otherGives.goldPerTurn > Trade.MaxGoldPerTurn(other))) {
				return null;
			}
			return otherGives.partOfPeaceTreaty && aiGives.partOfPeaceTreaty && PlayerRelationship.AtWar(ai, other)
				? PeaceTalks.Price(ai, other, game) : null;
		}
		if (aiGives.cities.Count > 0 || Reputation.RefusesCredit(other, otherGives)
			|| aiGives.techs.Any(t => EconomicAI.WithholdTech(ai, other, t, game))) {
			return null;
		}
		if (aiGives.resources.Count > 0 || otherGives.resources.Count > 0) {
			if (ai.campaign?.Enemy == other.id || Treaties.Embargoed(ai, other)
					|| aiGives.resources.Any(r => EconomicAI.WithholdResource(ai, other, r, game))) return null;
		}
		TradeOffer terms = otherGives.HasAgreements() ? otherGives : aiGives;
		int? margin = terms.HasAgreements() ? Treaties.Price(ai, other, terms, game) : 0;
		return margin + aiGives.resources.Sum(r => EconomicAI.ScarcityPremium(ai, other, r, game))
			- otherGives.resources.Sum(r => EconomicAI.ScarcityPremium(other, ai, r, game));
	}

	// Quote a price for the exact items on the table. The caller can
	// preview or discard the quote without changing either original offer.
	public static (TradeOffer otherGives, TradeOffer aiGives)? CounterOffer(GameData game, Player ai, Player other,
			TradeOffer otherGives, TradeOffer aiGives) {
		int? margin = RequiredMargin(game, ai, other, otherGives, aiGives);
		if (!margin.HasValue || otherGives.goldPerTurn > Trade.MaxGoldPerTurn(other) || aiGives.goldPerTurn > Trade.MaxGoldPerTurn(ai)) {
			return null;
		}

		TradeOffer payment = new();
		TradeOffer goods = new();
		payment.ReplaceWith(otherGives);
		goods.ReplaceWith(aiGives);
		payment.gold = goods.gold = null;
		int due = goods.GoldEquivalentFor(game, ai) + margin.Value - payment.GoldEquivalentFor(game, ai);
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
			if (PlayerRelationship.AtWar(ai, other) || !Reputation.TrustedWithCredit(other) || goods.goldPerTurn > 0) {
				return null;
			}
			int duration = Trade.DealDuration(game);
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
		} else if (due < 0 && ai.gold > 0) {
			goods.gold = Math.Min(-due, ai.gold);
		}
		// Never turn a request into an unsolicited gift or an empty deal.
		if (goods.IsEmpty() && !goods.HasAgreements() && !goods.partOfPeaceTreaty) {
			return null;
		}
		return (payment, goods);
	}

	// The items the giver could hand the receiver at peace, one offer each.
	private static List<TradeOffer> ItemsOf(GameData gameData, Player giver, Player receiver) {
		List<TradeOffer> items = new();
		items.AddRange(gameData.techs
			.Where(t => giver.knownTechs.Contains(t.id) && !receiver.knownTechs.Contains(t.id)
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
		int budget = otherGives.GoldEquivalentFor(gameData, ai);
		if (otherGives.HasAgreements()) {
			int? price = Treaties.Price(ai, other, otherGives, gameData);
			if (!price.HasValue) {
				return null;
			}
			budget -= price.Value;
		}

		TradeOffer result = AgreementsOf(otherGives);
		foreach (TradeOffer item in ItemsOf(gameData, ai, other).OrderByDescending(i => i.GoldEquivalentFor(gameData, ai))) {
			int value = item.GoldEquivalentFor(gameData, ai)
				+ item.resources.Sum(r => EconomicAI.ScarcityPremium(ai, other, r, gameData));
			if (value <= budget) {
				Add(result, item);
				budget -= value;
			}
		}
		int gold = Math.Min(budget, Math.Max(0, ai.gold));
		if (gold > 0) {
			result.gold = gold;
		}
		return !result.IsEmpty() && ai.WouldAcceptDealFrom(gameData, other, otherGives, result) ? result : null;
	}

	// What the AI would want from the other for what it asks, or null if the
	// other has nothing that would do: its most valuable items that don't
	// overshoot, then gold, then gold per turn, and if that is still not
	// enough, the cheapest item that covers the rest.
	public static TradeOffer WhatDoYouWant(GameData gameData, Player ai, Player other, TradeOffer aiGives) {
		int need = aiGives.GoldEquivalentFor(gameData, ai)
			+ aiGives.resources.Sum(r => EconomicAI.ScarcityPremium(ai, other, r, gameData));
		if (aiGives.HasAgreements()) {
			int? price = Treaties.Price(ai, other, aiGives, gameData);
			if (!price.HasValue) {
				return null;
			}
			need += price.Value;
		}

		TradeOffer result = AgreementsOf(aiGives);
		bool credit = Reputation.TrustedWithCredit(other);
		List<TradeOffer> items = ItemsOf(gameData, other, ai)
			.Where(i => credit || !Reputation.IsCredit(i))
			.OrderByDescending(i => i.GoldEquivalentFor(gameData, ai)).ToList();
		foreach (TradeOffer item in items.ToList()) {
			int value = item.GoldEquivalentFor(gameData, ai);
			if (need > 0 && value <= need) {
				Add(result, item);
				items.Remove(item);
				need -= value;
			}
		}
		if (need > 0 && other.gold > 0) {
			int gold = Math.Min(need, other.gold);
			result.gold = gold;
			need -= gold;
		}
		if (need > 0 && credit) {
			int duration = Trade.DealDuration(gameData);
			int perTurn = (need + duration - 1) / duration;
			if (perTurn <= Trade.MaxGoldPerTurn(other)) {
				result.goldPerTurn = perTurn;
				need = 0;
			}
		}
		if (need > 0) {
			TradeOffer cover = items.Where(i => i.GoldEquivalentFor(gameData, ai) >= need)
				.OrderBy(i => i.GoldEquivalentFor(gameData, ai)).FirstOrDefault();
			if (cover == null) {
				return null;
			}
			Add(result, cover);
		}
		return (!result.IsEmpty() || result.HasAgreements()) && ai.WouldAcceptDealFrom(gameData, other, result, aiGives)
			? result : null;
	}
}
