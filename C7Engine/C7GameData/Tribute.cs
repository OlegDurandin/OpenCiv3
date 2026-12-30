using System;
using System.Linq;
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
// Choosing what to demand and valuing a concession remain estimates.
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

	private static int GoldLimit(Player demander, Player victim) =>
		Math.Min(victim.gold / 2, 100 * (Math.Max(0, demander.EraIndex()) + 1));

	// What the AI would demand from the victim now, or null.
	public static TradeOffer DemandFor(Player ai, Player victim, GameData gameData) {
		if (!CanDemand(gameData, ai, victim)) {
			return null;
		}
		if (ai.playerRelationships[victim.id].lastRenewalTurn == gameData.turn
				|| StrengthRatio(ai, victim) < 1) {
			return null;
		}
		Attitude.Band band = Attitude.Of(ai, victim, gameData);
		bool hostile = band == Attitude.Band.Annoyed || band == Attitude.Band.Furious;
		if (!hostile && !(band == Attitude.Band.Cautious && (ai.civilization?.aggression ?? 0) >= 1)) {
			return null;
		}

		Tech tech = gameData.techs
			.Where(t => Trade.CanTransferTech(victim, ai, t))
			.OrderBy(t => gameData.TechCostFor(t, ai))
			.FirstOrDefault();
		if (tech != null) {
			TradeOffer techDemand = new();
			techDemand.techs.Add(tech);
			return techDemand;
		}

		int gold = GoldLimit(ai, victim) / 10 * 10;
		return gold >= 20 ? new TradeOffer() { gold = gold } : null;
	}

	// log2 of how many times stronger a is than b.
	public static double StrengthRatio(Player a, Player b) {
		return Math.Log2(a.CalculateMilitaryStrength() / b.CalculateMilitaryStrength());
	}

	// Whether an AI gives in to a demand: when it is at most half as strong
	// as the one demanding and doesn't hate it.
	public static bool GivesIn(Player ai, Player demander, GameData gameData) {
		return StrengthRatio(demander, ai) >= 1 && Attitude.Of(ai, demander, gameData) != Attitude.Band.Furious;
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

	// The victim hands over what was demanded, if it still has it.
	public static void Pay(GameData gameData, Player ai, Player victim, TradeOffer demand) {
		TradeOffer payment = new();
		if (demand.gold > 0 && victim.gold > 0) {
			payment.gold = Math.Min(demand.gold.Value, victim.gold);
		}
		payment.techs.AddRange(demand.techs.Where(t => Trade.CanTransferTech(victim, ai, t)));
		if (payment.IsEmpty()) {
			return;
		}
		ai.ExecuteDeal(gameData, victim, payment, new TradeOffer(), tribute: true);
		log.Information($"{victim} paid {ai} tribute: {payment}");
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
		if (!CanDemand(gameData, demander, ai) || !IsSingleDemand(demand) || demand.gold > ai.gold
				|| !Trade.ValidDraft(gameData, ai, demand, demander, new())) {
			return false;
		}
		demander.playerRelationships[ai.id].lastTributeDemandTurn = gameData.turn;
		ai.playerRelationships[demander.id].attitudeMemory += DemandResentment;
		if (GivesIn(ai, demander, gameData) && demand.gold.GetValueOrDefault() <= GoldLimit(demander, ai)) {
			demander.ExecuteDeal(gameData, ai, demand, new TradeOffer(), tribute: true);
			log.Information($"{ai} gave in to {demander}'s demand: {demand}");
			return true;
		}
		if (Escalates(gameData, ai, demander)) {
			log.Information($"{ai} answers {demander}'s demand with war");
			ai.DeclareWarOn(demander, gameData.turn);
			new MsgWarDeclarationNotification(ai, demander).send();
		}
		return false;
	}
}
