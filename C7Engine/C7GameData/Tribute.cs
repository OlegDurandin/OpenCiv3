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

	// What the AI would demand from the victim now, or null.
	public static TradeOffer DemandFor(Player ai, Player victim, GameData gameData) {
		if (ai == victim || ai.isBarbarians || victim.isBarbarians || victim.defeated) {
			return null;
		}
		if (!PlayerRelationship.TryGetRelationship(ai, victim, out PlayerRelationship relationship) || relationship.AtWar()
			|| gameData.AreInLockedPeace(ai, victim)) {
			return null;
		}
		// Not from a treaty partner.
		if (relationship.multiTurnDeals.Any(d => d.dealSubType != DealSubType.Peace && d.dealType != DealType.Gold
			&& d.dealType != DealType.Resource && d.dealType != DealType.Luxury)) {
			return null;
		}
		if (relationship.lastTributeDemandTurn >= 0 && gameData.turn - relationship.lastTributeDemandTurn < TurnsBetweenDemands) {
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

		int k = 100 * (Math.Max(0, ai.EraIndex()) + 1);
		int gold = Math.Min(victim.gold / 2, k) / 10 * 10;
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
		TradeOffer payment = new() { gold = demand.gold.HasValue ? Math.Min(demand.gold.Value, victim.gold) : null };
		payment.techs.AddRange(demand.techs.Where(t => victim.knownTechs.Contains(t.id)));
		ai.ExecuteDeal(gameData, victim, payment, new TradeOffer());
		log.Information($"{victim} paid {ai} tribute: {payment}");
	}

	// The victim refused: the AI attacks or its bluff is called.
	public static void Refused(GameData gameData, Player ai, Player victim, bool attack) {
		if (attack) {
			log.Information($"{victim} refused {ai}'s demand, and {ai} declares war");
			ai.DeclareWarOn(victim, gameData.turn);
			new MsgWarDeclarationNotification(ai, victim).send();
		} else if (PlayerRelationship.TryGetRelationship(ai, victim, out PlayerRelationship relationship)) {
			log.Information($"{victim} called {ai}'s bluff");
			relationship.attitudeMemory += 1;
		}
	}

	// Someone demands tribute from an AI: it resents the demand, and pays
	// only if it gives in. A furious AI that isn't weaker answers with war.
	// Returns whether it paid.
	public static bool DemandFromAI(GameData gameData, Player demander, Player ai, TradeOffer demand) {
		if (PlayerRelationship.TryGetRelationship(ai, demander, out PlayerRelationship relationship)) {
			relationship.attitudeMemory += DemandResentment;
		}
		// No threat makes an AI give up a city (see Trade.CitiesFor).
		if (demand.cities.Count == 0 && GivesIn(ai, demander, gameData)) {
			demander.ExecuteDeal(gameData, ai, demand, new TradeOffer());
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
