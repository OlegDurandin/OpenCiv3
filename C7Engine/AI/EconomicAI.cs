using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;

namespace C7Engine.AI;

internal static class EconomicAI {
	// A war plan is private. Only the seller uses its own intentions when
	// deciding which advances it is willing to share.
	internal static bool WithholdTech(Player seller, Player buyer, Tech tech, GameData game) {
		if (seller.isHuman) return false;
		bool military = tech.EnablesConscription || game.unitPrototypes.Any(u => u.requiredTech == tech
			&& !u.unproducible && u.producibleBy.Contains(buyer.civilization)
			&& (u.attack > 0 || u.defense > 0 || u.bombard > 0));
		if (!military) return false;
		if (seller.campaign?.Enemy == buyer.id) return true;
		// Selling an exclusive military advance to the strongest power
		// removes the one advantage our smaller army can still exploit.
		return !game.GetKnownRivals(seller).Any(p => p.isIncludedInGame && p.knownTechs.Contains(tech.id))
			&& Treaties.MilitaryLeader(game, seller, buyer);
	}

	private record Advance(Tech Tech, int Price);

	private static List<Advance> Purchases(Player buyer, Player seller, GameData game) {
		var options = game.techs.Where(t => seller.knownTechs.Contains(t.id) && !buyer.HasTech(t.id)
			&& t.Prerequisites.All(required => buyer.HasTech(required.id))
			&& !WithholdTech(seller, buyer, t, game));
		// A human sees the AI's asking price. Between AIs, use the same
		// number of remaining beakers for both sides of the ledger.
		var choices = options.Select(t => new Advance(t, game.TechCostFor(t, buyer.isHuman ? seller : buyer)))
			.Where(a => a.Price > 0 && (buyer.isHuman || buyer.currentlyResearchedTech != a.Tech.id
				|| buyer.beakers < a.Price)).ToList();
		if (choices.Count <= 1) return choices;
		if (buyer.isHuman) return choices.OrderByDescending(a => a.Price).ToList();
		var priority = DomesticAI.ResearchPriority(buyer, game);
		return choices.OrderByDescending(a => priority(a.Tech)).ThenByDescending(a => a.Price).ToList();
	}

	internal static (TradeOffer want, TradeOffer give)? TechnologyExchange(Player us, Player them, GameData game) {
		var imports = Purchases(us, them, game);
		var exports = Purchases(them, us, game);
		if (imports.Count == 0 && exports.Count == 0) return null;
		int cash = Math.Max(0, DomesticAI.SpendableGold(us, game));
		int theirs = Math.Max(0, DomesticAI.SpendableGold(them, game));
		int rate = them.isHuman ? 100 : Math.Max(100, game.gameDifficulty.AIToAITradeRate);

		// Match the highest priorities first. A difficulty bonus may bridge
		// a small gap in a swap, but can never turn a sale into a gift.
		static List<Advance> Select(List<Advance> options, long budget) {
			List<Advance> selected = new();
			foreach (var item in options) {
				if (item.Price > budget) continue;
				selected.Add(item);
				budget -= item.Price;
			}
			return selected;
		}
		var buy = Select(imports, cash + exports.Sum(a => (long)a.Price) * rate / 100);
		var sell = Select(exports, theirs + buy.Sum(a => (long)a.Price) * rate / 100);
		long net = buy.Sum(a => (long)a.Price) - sell.Sum(a => (long)a.Price);
		// An indivisible advance may not fit. Drop the lowest priorities
		// until the cash difference is affordable for both parties.
		while (net > cash || -net > theirs) {
			if (buy.Count > 0 && sell.Count > 0 && Math.Max(net - cash, -net - theirs) * 100
				<= Math.Min(buy.Sum(a => (long)a.Price), sell.Sum(a => (long)a.Price)) * (rate - 100)) break;
			var side = net > 0 ? buy : sell;
			net += net > 0 ? -side[^1].Price : side[^1].Price;
			side.RemoveAt(side.Count - 1);
		}
		if (buy.Count == 0 && sell.Count == 0) return null;
		TradeOffer want = new() { techs = buy.Select(a => a.Tech).ToList() };
		TradeOffer give = new() { techs = sell.Select(a => a.Tech).ToList() };
		int payment = (int)Math.Clamp(net, -theirs, cash);
		if (payment > 0) give.gold = payment;
		if (payment < 0) want.gold = -payment;
		return (want, give);
	}
}
