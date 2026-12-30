using System;
using System.Linq;
using System.Collections.Generic;
using C7Engine;
using Serilog;

namespace C7GameData;

// Demands for tribute. The Civ3 manual (chapter 12): a rival "might demand
// money, civilization advances, or other gifts ... just to prevent him from
// attacking you", sometimes bluffing; and you can demand tribute too, "one of
// the more effective ways of making the other leader dislike you" and "a good
// way to incite a declaration of war". PTW's debug mode shows a demand costs
// 2 attitude points with the one asked, and calling an AI's bluff 1.
//
// AI-to-AI targeting is specific to OpenCiv3.
// Escalation uses the single-player rank check from Conquests.
public static class Tribute {
	private static ILogger log = Log.ForContext(typeof(Tribute));

	public const int TurnsBetweenDemands = 20;

	// Attitude points a demand costs with the one asked.
	public const int DemandResentment = 2;

	public static bool CanDemand(GameData game, Player demander, Player victim) {
		if (!Treaties.CanThreatenWar(game, demander, victim)
				|| !PlayerRelationship.TryGetRelationship(victim, demander, out _)) {
			return false;
		}
		var relationship = demander.playerRelationships[victim.id];
		return (relationship.lastTributeDemandTurn < 0 || game.turn - relationship.lastTributeDemandTurn >= TurnsBetweenDemands)
			&& !relationship.multiTurnDeals.Any(d => d.dealSubType != DealSubType.Peace && d.dealType != DealType.Gold
				&& d.dealType != DealType.Resource && d.dealType != DealType.Luxury);
	}

	// Conquests 0x446fa3. Each AI accumulates a separate allowance for
	// each known rival. The threshold is tested before adding the increment.
	internal static void UpdateCredits(GameData game) {
		var ranks = PeaceTalks.PowerRanks(game);
		var land = ranks.Keys.ToDictionary(p => p,
			p => p.cities.Where(c => c.location != null && c.location != Tile.NONE)
				.Select(c => c.location.continent).ToHashSet());
		foreach (var (ai, rank) in ranks) {
			if (ai.isHuman) continue;
			foreach (var (rival, otherRank) in ranks) {
				if (ai == rival || !PlayerRelationship.TryGetRelationship(ai, rival, out var ours)
						|| !PlayerRelationship.TryGetRelationship(rival, ai, out var theirs)) continue;
				if (ours.initiativeDelay > 0) ours.initiativeDelay--;
				if (otherRank > rank || !land[ai].Overlaps(land[rival]) || ours.warDamage < theirs.warDamage)
					ours.tributeCredit /= 2;
				else if (ours.tributeCredit < 10L * rival.cities.Count)
					ours.tributeCredit += rank / (otherRank + 1);
			}
		}
	}

	// Previewing a demand never advances the random stream.
	public static TradeOffer DemandFor(Player ai, Player victim, GameData gameData) =>
		DemandFor(ai, victim, gameData, PeaceTalks.PowerRanks(gameData));

	private static TradeOffer DemandFor(Player ai, Player victim, GameData game, IReadOnlyDictionary<Player, int> ranks) {
		if (!CanDemand(game, ai, victim) || !ranks.TryGetValue(ai, out int rank)
				|| !ranks.TryGetValue(victim, out int targetRank)) return null;
		var relation = ai.playerRelationships[victim.id];
		if (relation.lastRenewalTurn == game.turn || relation.initiativeDelay > 0
				|| rank > 2 * targetRank || relation.warDamage > victim.playerRelationships[ai.id].warDamage)
			return null;

		// The human dialogue has its own rank and disposition rolls. Keep
		// the military threshold for OpenCiv3's separate AI-to-AI demands.
		if (!victim.isHuman) {
			if (StrengthRatio(ai, victim) < 1) return null;
			var band = Attitude.Of(ai, victim, game);
			if (band < Attitude.Band.Cautious || (band == Attitude.Band.Cautious && Attitude.AggressionModifier(ai, game) < 1))
				return null;
		}
		return BuildDemand(game, ai, victim);
	}

	internal static (Player victim, TradeOffer demand) ChooseDemand(GameData game, Player ai) {
		var ranks = PeaceTalks.PowerRanks(game);
		// Give the human contact phase its own chance before looking at
		// AI partners. A failed roll against one rival does not block others.
		foreach (var victim in game.players.OrderByDescending(p => p.isHuman)) {
			var demand = DemandFor(ai, victim, game, ranks);
			if (demand == null || !Available(game, ai, victim, demand)) continue;
			if (victim.isHuman && (GameData.rng.Next(ranks[ai]) != 0
					|| GameData.rng.Next(Math.Max(1, -Attitude.Points(ai, victim, game))) != 0
					|| GameData.rng.Next(Math.Max(1, 2 - Attitude.AggressionModifier(ai, game))) != 0))
				continue;
			return (victim, demand);
		}
		return (null, null);
	}

	// Conquests 0x43b900. Fill a target value of 20 in priority order.
	// A single item can exceed the target. Gold fills any remaining gap
	// and adds a twentieth of the unspent treasury, up to 100 gold.
	internal static TradeOffer BuildDemand(GameData game, Player ai, Player victim) {
		const int target = 20;
		TradeOffer offer = new();
		int value = 0;
		var contact = Trade.ContactsFor(game, victim, ai).FirstOrDefault();
		if (contact != null) {
			offer.contacts.Add(contact);
			value = Trade.ContactValue(ai);
		}
		if (value < target && ai.cities.Count > 0 && victim.cities.Count > 0 && game.Resources.Count > 0) {
			var stock = Trade.ResourcesFor(game, victim, ai);
			foreach (var category in new[] { ResourceCategory.STRATEGIC, ResourceCategory.LUXURY }) {
				var best = stock.Where(r => r.Category == category)
					.Select(r => (item: r, price: Trade.ResourceValue(game, r, ai)))
					.OrderByDescending(pair => pair.price).FirstOrDefault();
				if (best.price <= 0) continue;
				offer.resources.Add(best.item);
				value += best.price;
				if (value >= target) break;
			}
		}
		if (value < target) {
			int price = 0;
			Tech choice = null;
			foreach (var tech in game.techs.Where(t => Trade.CanTransferTech(victim, ai, t))) {
				int cost = Trade.TechnologyValue(game, tech, ai);
				// Within the gap prefer the higher price. An oversized
				// choice can only be replaced by a cheaper oversized one.
				bool fits = cost <= target - value;
				if (choice == null || (fits ? cost > price : cost < price)) {
					price = cost;
					choice = tech;
				}
			}
			if (choice != null) {
				offer.techs.Add(choice);
				value += price;
			}
		}
		if (value < target && Trade.CanGiveWorldMap(victim, ai)) {
			int price = Trade.MapValue(game, victim, ai, true);
			offer.territoryMap = price > 0 && Trade.CanGiveTerritoryMap(victim, ai);
			if (!offer.territoryMap) price = Trade.MapValue(game, victim, ai, false);
			offer.worldMap = !offer.territoryMap && price > 0;
			value += price;
		}
		if (value < target && victim.gold > 0) {
			int gap = target - value;
			offer.gold = Math.Min(100, Math.Min(victim.gold, gap + Math.Max(0, victim.gold - gap) / 20));
		}
		return offer.IsEmpty() ? null : offer;
	}

	// log2 of how many times stronger a is than b.
	public static double StrengthRatio(Player a, Player b) {
		return Math.Log2(a.CalculateMilitaryStrength() / b.CalculateMilitaryStrength());
	}

	// Conquests 0x440be0. Rank one is strongest. Draw only after
	// checking the treaties, and only once per actual confrontation.
	internal static bool Escalates(GameData game, Player ai, Player rival) {
		if (!Treaties.CanThreatenWar(game, ai, rival)
				|| !PlayerRelationship.TryGetRelationship(rival, ai, out var opposite)) return false;
		var ranks = PeaceTalks.PowerRanks(game);
		if (!ranks.TryGetValue(ai, out int ourRank) || !ranks.TryGetValue(rival, out int theirRank))
			return false;
		int disposition = Attitude.Of(ai, rival, game) switch {
			Attitude.Band.Gracious => 1 - ranks.Count,
			Attitude.Band.Polite => -1,
			Attitude.Band.Annoyed => 1,
			Attitude.Band.Furious => ranks.Count - 1,
			_ => 0
		};
		int weariness = ai.government?.warWeariness ?? 0;
		int excess = ai.playerRelationships[rival.id].warDamage - opposite.warDamage;
		int losses = Math.Max(0, excess) / Math.Max(1, ai.cities.Count);
		int modifier = Attitude.AggressionModifier(ai, game) + disposition - losses;
		if (weariness is 1 or 2) modifier -= weariness;
		return ourRank <= GameData.rng.Next(theirRank) + modifier;
	}

	// Check every item again after the dialogue. Never silently drop
	// goods from a bundle or charge credit for a failed transfer.
	private static bool Available(GameData game, Player demander, Player victim, TradeOffer demand) =>
		!demand.IsEmpty() && Treaties.CanThreatenWar(game, demander, victim)
		&& Trade.CanSettleGold(demander, new(), victim, demand)
		&& Trade.ValidDraft(game, victim, demand, demander, new())
		&& (demand.resources.Count == 0 || demand.resources.All(Trade.ResourcesFor(game, victim, demander).Remove));

	// Conquests 0x440f10 uses a strict inequality. A furious leader
	// refuses even a small demand. Only the debtor's credit is spent.
	internal static bool TryConcede(GameData game, Player demander, Player ai, TradeOffer demand) {
		if (!Available(game, demander, ai, demand)) return false;
		return Concede(game, demander, ai, demand);
	}

	private static bool Concede(GameData game, Player demander, Player ai, TradeOffer demand) {
		var response = ai.playerRelationships[demander.id];
		response.attitudeMemory += DemandResentment;
		int cost = demand.GoldEquivalentFor(game, demander, ai);
		if (cost < 0 || cost >= response.tributeCredit || Attitude.Of(ai, demander, game) == Attitude.Band.Furious)
			return false;
		response.tributeCredit -= cost;
		Transfer(game, demander, ai, demand);
		return true;
	}

	// The human decides whether to pay regardless of the AI allowance.
	public static void Pay(GameData game, Player ai, Player victim, TradeOffer demand) {
		if (Available(game, ai, victim, demand)) Transfer(game, ai, victim, demand);
	}

	private static void Transfer(GameData game, Player demander, Player victim, TradeOffer demand) {
		demander.ExecuteDeal(game, victim, demand, new(), tribute: true);
		demander.playerRelationships[victim.id].attitudeMemory--;
		log.Information($"{victim} paid {demander} tribute: {demand}");
	}

	// The victim refused: the AI attacks or its bluff is called.
	public static void Refused(GameData gameData, Player ai, Player victim) {
		if (!Treaties.CanThreatenWar(gameData, ai, victim)) {
			return;
		}
		// Even a refusal that triggers war is remembered. It can move
		// the leader into a different band before the decision.
		ai.playerRelationships[victim.id].attitudeMemory++;
		if (Escalates(gameData, ai, victim)) {
			log.Information($"{victim} refused {ai}'s demand, and {ai} declares war");
			ai.DeclareWarOn(victim, gameData.turn);
			new MsgWarDeclarationNotification(ai, victim).send();
		} else {
			log.Information($"{victim} called {ai}'s bluff");
		}
	}

	// A threat may extract a single immediate concession, never a city
	// or a long-term obligation. Recheck ownership before transferring it.
	public static bool IsSingleDemand(TradeOffer offer) {
		return !offer.HasAgreements() && !offer.partOfPeaceTreaty && offer.cities.Count == 0
			&& offer.resources.Count == 0 && offer.goldPerTurn == null && !(offer.gold < 0)
			&& offer.techs.Count + offer.contacts.Count + offer.workers.Count + (offer.worldMap ? 1 : 0)
				+ (offer.territoryMap ? 1 : 0) + (offer.gold > 0 ? 1 : 0) == 1;
	}

	// A stale item in the diplomacy window is not a threat. Only a
	// valid demand costs attitude and starts the cooldown.
	public static bool DemandFromAI(GameData gameData, Player demander, Player ai, TradeOffer demand) {
		if (!CanDemand(gameData, demander, ai) || !IsSingleDemand(demand)
				|| !Available(gameData, demander, ai, demand)) return false;
		var request = demander.playerRelationships[ai.id];
		request.lastTributeDemandTurn = gameData.turn;
		if (Concede(gameData, demander, ai, demand)) return true;
		request.attitudeMemory++;
		if (Escalates(gameData, ai, demander)) {
			log.Information($"{ai} answers {demander}'s demand with war");
			ai.DeclareWarOn(demander, gameData.turn);
			new MsgWarDeclarationNotification(ai, demander).send();
		}
		return false;
	}
}
