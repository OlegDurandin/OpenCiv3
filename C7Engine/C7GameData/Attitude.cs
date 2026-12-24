using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;

namespace C7GameData;

// How an AI leader feels about another civilization, shown in the diplomacy
// screen and weighed when it talks peace.
//
// Civ3 adds up points for and against the other civilization; the point
// values here are the ones measured in PTW's debug mode (by Bamspeedy on
// CivFanatics). More points make the AI colder:
//
//   -11 or less  Gracious
//   -10 to -1    Polite
//   0            Cautious
//   1 to 10      Annoyed
//   11 or more   Furious
public static class Attitude {
	public enum Band {
		Gracious,
		Polite,
		Cautious,
		Annoyed,
		Furious,
	}

	// How long a trade keeps the AI warmer.
	public const int RecentTradeTurns = 20;

	// The aggression modifier by difficulty and aggression level (-2..2).
	private static readonly int[] EasyAggression = [-1, -1, 0, 1, 2];     // Chieftain, Warlord
	private static readonly int[] MediumAggression = [-1, 0, 1, 2, 3];    // Regent, Monarch
	private static readonly int[] HardAggression = [0, 1, 2, 3, 3];       // Emperor and up

	public static Band BandFor(int points) {
		if (points <= -11) return Band.Gracious;
		if (points < 0) return Band.Polite;
		if (points == 0) return Band.Cautious;
		if (points <= 10) return Band.Annoyed;
		return Band.Furious;
	}

	public static Band Of(Player ai, Player other, GameData gameData) {
		return BandFor(Points(ai, other, gameData));
	}

	public static int Points(Player ai, Player other, GameData gameData) {
		int points = AggressionModifier(ai, gameData);

		CultureGroup ourGroup = ai.civilization?.cultureGroup;
		CultureGroup theirGroup = other.civilization?.cultureGroup;
		if (ourGroup != null && theirGroup != null && ourGroup.index == theirGroup.index) {
			points -= 1;
		}

		points += GovernmentModifier(ai, other);

		int ourCulture = CultureFlip.TotalCulture(ai);
		int theirCulture = CultureFlip.TotalCulture(other);
		if (theirCulture > ourCulture) {
			points -= 1;
		} else if (ourCulture > theirCulture) {
			points += 1;
		}

		if (PlayerRelationship.TryGetRelationship(ai, other, out PlayerRelationship relationship)) {
			if (relationship.lastTradeTurn >= 0 && gameData.turn - relationship.lastTradeTurn <= RecentTradeTurns) {
				points -= 1;
			}
			// Strategic resources and luxuries give one shared bonus while
			// deliveries last, regardless of quantity or direction.
			if (relationship.multiTurnDeals.Any(d => d.dealSubType is DealSubType.ResourcePerTurn or DealSubType.LuxuryPerTurn)) {
				points -= 5;
			}
			if (relationship.multiTurnDeals.Any(d => d.dealSubType == DealSubType.RightOfPassage)) {
				points -= 5;
			}
			if (relationship.multiTurnDeals.Any(d => d.dealSubType == DealSubType.MutualProtectionPact)) {
				points -= 10;
			}
			if (relationship.multiTurnDeals.Any(d => d.dealSubType == DealSubType.MilitaryAlliance)) {
				points -= 2;
			}
			if (Treaties.HasEmbassy(other, ai)) {
				points -= 2;
			}
			if (HaveCommonEnemy(ai, other, gameData)) {
				points -= 3;
			}
			if (Treaties.HasEmbargoAgainst(other, ai)) {
				points += 10;
			}
			points -= Math.Min(relationship.giftGold / 10, 10);
			points += relationship.attitudeMemory;
			points += relationship.warGrievance;
			points += Math.Min(relationship.warDeclarationsWitnessed, 2);
		}

		// A nuclear strike is never forgiven: its victim adds 32, every other
		// civ 16, met or not (Bamspeedy, PTW 1.01 debug mode).
		if (relationship?.nukedUs == true) {
			points += 32;
		} else if (other.usedNuclearWeapons) {
			points += 16;
		}

		return points;
	}

	private static bool HaveCommonEnemy(Player a, Player b, GameData gameData) {
		return gameData.players.Any(x => x != a && x != b && !x.isBarbarians && !x.defeated
			&& PlayerRelationship.TryGetRelationship(a, x, out PlayerRelationship ax) && ax.AtWar()
			&& PlayerRelationship.TryGetRelationship(b, x, out PlayerRelationship bx) && bx.AtWar());
	}

	private static int AggressionModifier(Player ai, GameData gameData) {
		int level = Math.Clamp(ai.civilization?.aggression ?? 0, -2, 2) + 2;
		int difficulty = gameData.difficulties.FindIndex(d => d.Name == gameData.gameDifficulty?.Name);
		if (difficulty < 0 || difficulty <= 1) {
			return EasyAggression[level];
		}
		if (difficulty <= 3) {
			return MediumAggression[level];
		}
		return HardAggression[level];
	}

	private static int GovernmentModifier(Player ai, Player other) {
		string ours = ai.government?.name;
		string theirs = other.government?.name;
		if (theirs == null) {
			return 0;
		}

		int points = 0;
		if (theirs == ours) {
			points -= theirs == ai.civilization?.favoriteGovernment ? 5 : 1;
		}
		if (theirs == ai.civilization?.shunnedGovernment) {
			points += 4;
		}
		return points;
	}

	// The aggressor's victim remembers each declaration, more for repeats;
	// everyone else who knows the aggressor holds the first two against it.
	// Each agreement the war breaks costs more still, with everyone. A war
	// a pact or an alliance obliges one to costs only the victim's memory.
	internal static void OnWarDeclared(Player aggressor, Player defender, Treaties.WarBreaches breaches, bool honoringTreaty, IEnumerable<Player> players) {
		if (PlayerRelationship.TryGetRelationship(defender, aggressor, out PlayerRelationship victim)) {
			victim.attitudeMemory += 4 * Math.Min(victim.warDeclarationCount, 3);
			victim.attitudeMemory += breaches.VictimPenalty;
		}
		if (honoringTreaty) {
			return;
		}

		foreach (Player witness in players) {
			if (witness == aggressor || witness == defender) {
				continue;
			}
			if (PlayerRelationship.TryGetRelationship(witness, aggressor, out PlayerRelationship seen)) {
				seen.warDeclarationsWitnessed = Math.Min(seen.warDeclarationsWitnessed + 1, 2);
				seen.attitudeMemory += breaches.WitnessPenalty;
			}
		}
	}

	// A separate peace that breaks a military alliance, or an agreement
	// cancelled before its term is up.
	public static void OnAgreementBroken(Player traitor, Player ally, DealSubType type, IEnumerable<Player> players) {
		var breach = new Treaties.WarBreaches(1, type == DealSubType.MilitaryAlliance ? 1 : 0, false);
		foreach (Player witness in players) {
			if (witness != traitor && PlayerRelationship.TryGetRelationship(witness, traitor, out PlayerRelationship seen)) {
				seen.attitudeMemory += witness == ally ? breach.VictimPenalty : breach.WitnessPenalty;
			}
		}
	}

	public static void OnUnitKilled(Player loser, Player winner) {
		if (PlayerRelationship.TryGetRelationship(loser, winner, out PlayerRelationship relationship) && relationship.AtWar()) {
			relationship.unitsLostThisWar++;
			relationship.warGrievance++;
		}
	}

	public static void OnCityCaptured(Player loser, Player winner) {
		if (PlayerRelationship.TryGetRelationship(loser, winner, out PlayerRelationship relationship)) {
			relationship.citiesLostThisWar++;
			relationship.warGrievance += 3;
		}
	}

	// A city razed on purpose angers its owner, and a little everyone else.
	public static void OnCityRazed(Player loser, Player razer, IEnumerable<Player> players) {
		if (PlayerRelationship.TryGetRelationship(loser, razer, out PlayerRelationship relationship)) {
			relationship.citiesLostThisWar++;
			relationship.attitudeMemory += 12;
		}
		foreach (Player witness in players) {
			if (witness != loser && witness != razer
				&& PlayerRelationship.TryGetRelationship(witness, razer, out PlayerRelationship seen)) {
				seen.attitudeMemory += 1;
			}
		}
	}

	// Gifts warm the receiver up temporarily. Larger gifts extend the
	// duration of the capped bonus. aGets is what a receives
	// from b, bGets what b receives from a.
	public static void OnDeal(GameData gameData, Player a, Player b, TradeOffer aGets, TradeOffer bGets) {
		// Signing only agreements or a plain peace is no trade.
		if (IsEmpty(aGets) && IsEmpty(bGets)) {
			return;
		}
		bool peace = aGets.partOfPeaceTreaty || bGets.partOfPeaceTreaty || aGets.HasAgreements() || bGets.HasAgreements();
		if (!peace && IsEmpty(bGets) && !IsEmpty(aGets)) {
			OnGift(gameData, a, b, aGets);
		} else if (!peace && IsEmpty(aGets) && !IsEmpty(bGets)) {
			OnGift(gameData, b, a, bGets);
		} else {
			if (PlayerRelationship.TryGetRelationship(a, b, out PlayerRelationship ab)) {
				ab.lastTradeTurn = gameData.turn;
			}
			if (PlayerRelationship.TryGetRelationship(b, a, out PlayerRelationship ba)) {
				ba.lastTradeTurn = gameData.turn;
			}
		}
	}

	private static bool IsEmpty(TradeOffer offer) => offer.IsEmpty();

	private static void OnGift(GameData gameData, Player receiver, Player giver, TradeOffer gift) {
		if (PlayerRelationship.TryGetRelationship(receiver, giver, out PlayerRelationship relationship)) {
			// Resource deliveries are already counted for the duration of the deal.
			int value = gift.GoldAndTechValueFor(gameData, receiver);
			relationship.giftGold = (int)Math.Min(int.MaxValue, (long)relationship.giftGold + value);
		}
	}

	// Gifts are forgotten 10 gold a turn, and the harm of a war one point a
	// turn once it is over.
	public static void DoTurn(Player player) {
		foreach (PlayerRelationship relationship in player.playerRelationships.Values) {
			relationship.giftGold = Math.Max(0, relationship.giftGold - 10);
			if (!relationship.AtWar()) {
				relationship.warGrievance = Math.Max(0, relationship.warGrievance - 1);
			}
		}
	}
}
