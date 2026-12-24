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
// When an AI demands, whom from, what, and whether it attacks when refused
// are our own model: it picks on civs half as strong as it or weaker that it
// doesn't like, asks for the cheapest tech it lacks or some gold, and isn't
// always bluffing - the more aggressive the leader, the less.
public static class Tribute {
	private static ILogger log = Log.ForContext(typeof(Tribute));

	public const int TurnsBetweenDemands = 20;

	// Attitude points a demand costs with the one asked.
	public const int DemandResentment = 2;

	public static bool CanDemand(GameData game, Player demander, Player victim) {
		if (!Treaties.CanThreatenWar(game, demander, victim)) {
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
		if (StrengthRatio(ai, victim) < 1) {
			return null;
		}
		Attitude.Band band = Attitude.Of(ai, victim, gameData);
		bool hostile = band == Attitude.Band.Annoyed || band == Attitude.Band.Furious;
		if (!hostile && !(band == Attitude.Band.Cautious && (ai.civilization?.aggression ?? 0) >= 1)) {
			return null;
		}

		Tech tech = gameData.techs
			.Where(t => victim.knownTechs.Contains(t.id) && !ai.knownTechs.Contains(t.id))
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

	// Whether the AI makes good on its threat: always when furious, else
	// with a chance of 20% per aggression level above the most peaceful.
	// roll is a number from 0 to 99.
	public static bool AttacksWhenRefused(Player ai, Player victim, GameData gameData, int roll) {
		if (Attitude.Of(ai, victim, gameData) == Attitude.Band.Furious) {
			return true;
		}
		int level = Math.Clamp(ai.civilization?.aggression ?? 0, -2, 2) + 2;
		return roll < 20 * level;
	}

	// The victim hands over what was demanded, if it still has it.
	public static void Pay(GameData gameData, Player ai, Player victim, TradeOffer demand) {
		TradeOffer payment = new();
		if (demand.gold > 0 && victim.gold > 0) {
			payment.gold = Math.Min(demand.gold.Value, victim.gold);
		}
		payment.techs.AddRange(demand.techs.Where(t => victim.knownTechs.Contains(t.id) && !ai.knownTechs.Contains(t.id)));
		if (payment.IsEmpty()) {
			return;
		}
		ai.ExecuteDeal(gameData, victim, payment, new TradeOffer(), tribute: true);
		log.Information($"{victim} paid {ai} tribute: {payment}");
	}

	// The victim refused: the AI attacks or its bluff is called.
	public static void Refused(GameData gameData, Player ai, Player victim, bool attack) {
		if (!Treaties.CanThreatenWar(gameData, ai, victim)) {
			return;
		}
		if (attack) {
			log.Information($"{victim} refused {ai}'s demand, and {ai} declares war");
			ai.DeclareWarOn(victim, gameData.turn);
			new MsgWarDeclarationNotification(ai, victim).send();
		} else if (PlayerRelationship.TryGetRelationship(ai, victim, out PlayerRelationship relationship)) {
			log.Information($"{victim} called {ai}'s bluff");
			relationship.attitudeMemory += 1;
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

	private static bool CanPay(GameData game, Player demander, Player ai, TradeOffer offer) {
		if (offer.gold > 0) return offer.gold <= GoldLimit(demander, ai);
		if (offer.worldMap) return Trade.CanGiveWorldMap(ai, demander);
		if (offer.territoryMap) return Trade.CanGiveTerritoryMap(ai, demander);
		if (offer.contacts.Count > 0) return Trade.ContactsFor(game, ai, demander).Contains(offer.contacts[0]);
		if (offer.workers.Count > 0) return Trade.WorkersFor(ai).Contains(offer.workers[0]);
		Tech tech = offer.techs[0];
		return ai.knownTechs.Contains(tech.id) && !demander.knownTechs.Contains(tech.id);
	}

	// Someone demands tribute from an AI: it resents the demand, and pays
	// only if it gives in. A furious AI that isn't weaker answers with war.
	// Returns whether it paid.
	public static bool DemandFromAI(GameData gameData, Player demander, Player ai, TradeOffer demand) {
		if (!CanDemand(gameData, demander, ai) || !IsSingleDemand(demand)) {
			return false;
		}
		demander.playerRelationships[ai.id].lastTributeDemandTurn = gameData.turn;
		ai.playerRelationships[demander.id].attitudeMemory += DemandResentment;
		if (GivesIn(ai, demander, gameData) && CanPay(gameData, demander, ai, demand)) {
			demander.ExecuteDeal(gameData, ai, demand, new TradeOffer(), tribute: true);
			log.Information($"{ai} gave in to {demander}'s demand: {demand}");
			return true;
		}
		if (Attitude.Of(ai, demander, gameData) == Attitude.Band.Furious && StrengthRatio(ai, demander) >= 0) {
			log.Information($"{ai} answers {demander}'s demand with war");
			ai.DeclareWarOn(demander, gameData.turn);
			new MsgWarDeclarationNotification(ai, demander).send();
		}
		return false;
	}
}
