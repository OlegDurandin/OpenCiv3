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
		if (VictoryPlan.LaunchThreat(seller, buyer, game) > 0
				&& new VictoryPlan(VictoryAim.Space).ResearchPath(buyer, game).Contains(tech))
			return true;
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

	private static bool ShipInput(Player buyer, Resource resource, GameData game) =>
		resource.Category == ResourceCategory.STRATEGIC && game.Buildings.Any(b => b.spaceshipPart != null
			&& b.requiredResources.Contains(resource) && !SpaceRace.HasPart(buyer, b));

	internal static bool WithholdResource(Player seller, Player buyer, Resource resource, GameData game) =>
		!seller.isHuman && ShipInput(buyer, resource, game) && VictoryPlan.LaunchThreat(seller, buyer, game) > 0;

	// One missing input can complete a production chain. Do not pay a
	// scarcity premium for oil if the tank still needs unavailable rubber.
	internal static bool UnlocksProduction(Player buyer, Resource resource, GameData game) =>
		InputPriority(buyer, resource, game) > 0;

	// A rail input serves the entire connected network. Read the actual
	// worker action so scenarios can change both its tech and its inputs.
	internal static int InputPriority(Player buyer, Resource resource, GameData game) {
		if (resource.Category != ResourceCategory.STRATEGIC) return 0;
		if (game.Terraforms.Any(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD
				&& t.RequiredResources.Contains(resource) && buyer.HasTech(t.RequiredTech)
				&& t.RequiredResources.All(r => r == resource || game.GetTradeNetwork().CapitalHasAccess(buyer, r))))
			return 2;
		bool Ready(IProducible item) => item.requiredResources.Contains(resource)
			&& buyer.HasRequiredTechnology(item) && item.requiredResources.All(r =>
				r == resource || game.GetTradeNetwork().CapitalHasAccess(buyer, r));
		bool usable = game.unitPrototypes.Any(u => !u.unproducible && u.producibleBy.Contains(buyer.civilization) && Ready(u))
			|| game.Buildings.Any(b => Ready(b) && (b.spaceshipPart == null || !SpaceRace.HasPart(buyer, b)));
		return usable ? 1 : 0;
	}

	// Quote one extra gold per turn for a critical input with no competing
	// supplier known to both parties and connected to the buyer.
	internal static int ScarcityPremium(Player seller, Player buyer, Resource resource, GameData game) {
		if (!UnlocksProduction(buyer, resource, game)) return 0;
		var network = game.GetTradeNetwork();
		bool alternative = game.GetKnownRivals(buyer).Any(p => p != seller && p.isIncludedInGame
			&& seller.playerRelationships.ContainsKey(p.id) && p.KnowsAboutResource(resource)
			&& !PlayerRelationship.AtWar(p, buyer) && !Treaties.Embargoed(p, buyer)
			&& network.SurplusOf(p, resource) > 0 && network.CapitalsConnected(p, buyer)
			// A buyer refusing this supplier's promises cannot use it to
			// negotiate a lower price. Don't inspect private campaign plans.
			&& (buyer.isHuman || Reputation.TrustedWithCredit(p, buyer)));
		return alternative ? 0 : Trade.DealDuration(game);
	}

	internal static IEnumerable<Resource> Imports(Player buyer, Player seller, GameData game, HashSet<Resource> priorities) =>
		Trade.ResourcesFor(game, seller, buyer).OrderByDescending(r => priorities.Contains(r))
			.ThenByDescending(r => InputPriority(buyer, r, game))
			.ThenByDescending(r => r.Category == ResourceCategory.STRATEGIC);

	// Try barter first, then cash. Compare each side's minimum before
	// moving money, including compensation for a more valuable export.
	internal static (TradeOffer goods, TradeOffer payment)? ResourceDeal(Player seller, Player buyer,
			Resource resource, GameData game, bool proposal = false) {
		if (!Reputation.TrustedWithCredit(seller, buyer) || seller.campaign?.Enemy == buyer.id
			|| (!proposal && buyer.campaign?.Enemy == seller.id)) return null;
		var priorities = VictoryPlan.Evaluate(seller, game).PriorityResources(seller, game);
		var swaps = Imports(seller, buyer, game, priorities);
		foreach (var swap in swaps.Append(null)) {
			TradeOffer goods = new() { resources = { resource } };
			TradeOffer payment = new();
			if (swap != null) payment.resources.Add(swap);
			int? margin = Negotiation.RequiredMargin(game, seller, buyer, payment, goods);
			if (margin == null) continue;
			int due = goods.GoldEquivalentFor(game, seller) - payment.GoldEquivalentFor(game, seller) + margin.Value;
			if (!proposal) {
				int? reverse = Negotiation.RequiredMargin(game, buyer, seller, goods, payment);
				if (reverse == null) continue;
				int limit = goods.GoldEquivalentFor(game, buyer) - payment.GoldEquivalentFor(game, buyer) - reverse.Value;
				if (due > limit) continue;
				due = Math.Clamp(0, due, limit);
			}
			Player payer = due < 0 ? seller : buyer;
			TradeOffer side = due < 0 ? goods : payment;
			int price = Math.Abs(due);
			if (price > 0) {
				int cash = Math.Max(0, DomesticAI.SpendableGold(payer, game));
				if (cash < price) {
					int term = Trade.DealDuration(game);
					int perTurn = (price - cash + term - 1) / term;
					if (perTurn > Trade.MaxGoldPerTurn(payer) / 2 || perTurn * term > price) continue;
					side.goldPerTurn = perTurn;
					price -= perTurn * term;
				}
				if (price > 0) side.gold = price;
			}
			if (Reputation.RefusesCredit(seller, buyer, payment, goods)) continue;
			return (goods, payment);
		}
		return null;
	}

	// Only current deliveries without a domestic replacement give a
	// supplier leverage. Consider the remaining turns, not a fresh term.
	private static IEnumerable<(Resource resource, int turns)> Dependencies(GameData game, Player buyer, Player supplier) {
		if (!PlayerRelationship.TryGetRelationship(buyer, supplier, out var trade)) yield break;
		foreach (var deal in trade.multiTurnDeals) {
			if (deal.dealDetails != DealDetails.Inbound || deal.TurnsRemaining(game.turn) == 0
				|| deal.dealSubType is not (DealSubType.ResourcePerTurn or DealSubType.LuxuryPerTurn)) continue;
			var r = game.Resources.Find(r => r.Key == deal.resourcePerTurn);
			if (r != null && game.GetTradeNetwork().DependsOnImport(buyer, r))
				yield return (r, deal.TurnsRemaining(game.turn));
		}
	}

	internal static bool ReliesOnSupplier(GameData game, Player buyer, Player supplier) =>
		Dependencies(game, buyer, supplier).Any(d => UnlocksProduction(buyer, d.resource, game));

	internal static int EmbargoValue(GameData game, Player us, Player supplier, Player target) {
		if (PlayerRelationship.AtWar(supplier, target) || Treaties.Embargoed(supplier, target)) return 0;
		bool opponent = PlayerRelationship.AtWar(us, target) || us.campaign?.Enemy == target.id;
		int lead = VictoryPlan.LaunchThreat(us, target, game);
		if (!opponent && lead == 0) return 0;
		int value = 0;
		foreach (var (resource, turns) in Dependencies(game, target, supplier)) {
			if (!us.KnowsAboutResource(resource)) continue;
			if (lead > 0 && ShipInput(target, resource, game))
				value += turns * (lead / 5);
			else if (opponent)
				value += turns * (UnlocksProduction(target, resource, game) ? 6
					: resource.Category == ResourceCategory.STRATEGIC ? 3 : 1);
		}
		return value;
	}

	// Compare actual supply cuts across all suppliers before spending
	// the diplomatic budget. A paper embargo is worth nothing.
	internal static TradeOffer SeekEmbargo(Player us, GameData game) {
		if (us.campaign == null && !PlayerRelationship.IsInAnyWar(us, game.players)
				&& !game.GetKnownRivals(us).Any(p => VictoryPlan.LaunchThreat(us, p, game) > 0)) return null;
		int budget = DomesticAI.SpendableGold(us, game) / 2;
		var options = from partner in game.GetKnownRivals(us)
			where !partner.isHuman && partner.isIncludedInGame
			from target in Treaties.Available(game, us, partner).embargoTargets
			let value = EmbargoValue(game, us, partner, target)
			where value > 0
			let offer = new TradeOffer { embargoAgainst = target }
			let price = Treaties.Price(partner, us, offer, game)
			where price.HasValue && price <= budget && price < value && Treaties.Price(us, partner, offer, game) != null
			orderby value - price.Value descending
			select (partner, offer, price.Value);
		foreach (var (partner, offer, price) in options.Take(1)) {
			TradeOffer payment = new() { embargoAgainst = offer.embargoAgainst, gold = price > 0 ? price : null };
			us.ExecuteDeal(game, partner, offer, payment);
			return offer;
		}
		return null;
	}

	private record Advance(Tech Tech, int Price);

	private static List<Advance> Purchases(Player buyer, Player seller, GameData game) {
		var options = game.techs.Where(t => Trade.CanTransferTech(seller, buyer, t)
			&& !WithholdTech(seller, buyer, t, game));
		// A human sees the AI's asking price. Between AIs, use the same
		// number of remaining beakers for both sides of the ledger.
		var choices = options.Select(t => new Advance(t, game.TechCostFor(t, buyer.isHuman ? seller : buyer)))
			.Where(a => a.Price > 0 && (buyer.isHuman || buyer.currentlyResearchedTech != a.Tech.id
				// TechCostFor already deducted accumulated beakers.
				|| (a.Price > 1 && buyer.EstimateTurnsToResearch(game, a.Tech) > 1))).ToList();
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
