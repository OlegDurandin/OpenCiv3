using System;
using System.Linq;

namespace C7GameData;

// What an AI at war asks for peace.
//
// Civ3's own formula is unknown: the AI is known to want more the better the
// war goes for it, to hold out longer when it is aggressive and hates the
// enemy, and to refuse talks for some turns after a war starts. This is our
// own model of that:
//
//   s = log2(our strength / their strength) + (their losses - our losses) / 5
//
// where losses are units killed plus 4 for each city lost in this war, clamped
// to [-3, 3]. A furious AI counts itself one better off, a polite one half
// worse. With k = 100 gold per era (100 in the ancient times, 400 in the
// modern era) the AI asks (s - 0.5) * k when s > 0.5, offers (-s - 0.5) * k
// when s < -0.5, and takes a plain peace in between. An AI that started the
// war and isn't losing it won't stop before 5 + 3 * (aggression + 2) turns.
public static class PeaceTalks {
	// The price of peace in gold for the AI: positive when it wants paying,
	// negative when it would pay, and null when it won't make peace yet.
	public static int? Price(Player ai, Player enemy, GameData gameData) {
		if (gameData.AreInLockedWar(ai, enemy)) {
			return null;
		}
		if (!PlayerRelationship.TryGetRelationship(ai, enemy, out PlayerRelationship ours) || !ours.AtWar()) {
			return 0;
		}

		double s = Standing(ai, enemy);
		Attitude.Band band = Attitude.Of(ai, enemy, gameData);
		if (band == Attitude.Band.Furious) {
			s += 1;
		} else if (band == Attitude.Band.Polite || band == Attitude.Band.Gracious) {
			s -= 0.5;
		}

		// Value only the unrest that ending this particular front can relieve.
		int unrest = WarWeariness.UnhappyPercent(ai) - WarWeariness.UnhappyPercent(ai, excluding: ours);
		int otherFronts = gameData.GetKnownRivals(ai).Count(p => p != enemy && p.isIncludedInGame && PlayerRelationship.AtWar(ai, p));
		s -= Math.Min(1, unrest / 50.0) + 0.25 * Math.Min(2, otherFronts);

		int turnsAtWar = gameData.turn - ours.warStartTurn;
		int term = Trade.DealDuration(gameData);
		// Honor the promised term even in an old war. After two terms an
		// expired alliance alone should no longer prevent negotiations.
		int? bindingOnTurn = turnsAtWar < 2 * term ? null : gameData.turn;
		if (s > -1.5 && Treaties.HasAllianceAgainst(ai, enemy, bindingOnTurn)
			&& !(s < -0.5 && Unsupported(ai, enemy, gameData, ours, otherFronts))) {
			return null;
		}

		// An army on another continent cannot lift a siege this turn.
		// Reconsider this front only after checking alliance obligations.
		if (!ai.isHuman && CapitalInDanger(ai, enemy))
			s = Math.Min(-0.75, s - 1.5);

		if (gameData.scenarioTrace != null && ai.campaign is { Launched: true } active && active.Enemy == enemy.id)
			gameData.scenarioTrace(ai, $"peace-check/{active.Objective}/{s:F2}/{ours.citiesLostThisWar}/{turnsAtWar}/{active.LastRelicConvoyMove}");
		if (!ai.isHuman && ours.startedCurrentWar && ours.citiesLostThisWar == 0 && s > -0.5
				&& turnsAtWar < 2 * term && ActiveExpedition(ai, enemy, gameData.turn, ours.warStartTurn))
			return null;

		if (ours.startedCurrentWar && s >= 0 && turnsAtWar < MinimumWarTurns(ai)) {
			return null;
		}

		int k = 100 * (Math.Max(0, ai.EraIndex()) + 1);
		double price = 0;
		if (s > 0.5) {
			price = (s - 0.5) * k;
			// In a stalemate with no cities taken, gradually waive demands
			// between the second and fourth treaty terms.
			if (ours.citiesLostThisWar == 0 && PlayerRelationship.TryGetRelationship(enemy, ai, out var theirs)
				&& theirs.citiesLostThisWar == 0) {
				price *= Math.Clamp(2 - turnsAtWar / (2.0 * term), 0, 1);
			}
		} else if (s < -0.5) {
			price = (s + 0.5) * k;
		}
		return (int)Math.Round(price / 10) * 10;
	}

	// Do not buy peace in the middle of a live assault on a delivery site.
	// A remote plan, the relic carrier and survivors of a broken siege
	// cannot veto negotiations. Anchors cannot predate this war.
	private static bool ActiveExpedition(Player ai, Player enemy, int turn, int start) {
		if (ai.campaign is not { Launched: true } plan || plan.Enemy != enemy.id
				|| enemy.cities.Find(c => c.id == plan.Objective) is not City goal
				|| !C7Engine.AI.ScenarioAI.RelicObjective(ai, goal.location)) return false;
		if (plan.Overseas && plan.LastRelicConvoyMove is int move && move >= start && turn - move is 0 or 1)
			return true;
		int? arrival = plan.Overseas ? plan.FirstLandingTurn : plan.ObjectiveTurn ?? start;
		if (arrival is not int begun || begun < start || turn - begun < 0
				|| turn - begun >= (plan.Overseas ? 10 : 2 * C7Engine.AI.LandWarAI.OffensiveRadius)) return false;
		return ai.units.Count(u => u.IsLandUnit() && !u.IsLoaded() && u.CanAttack() && !u.unitType.immobile
			&& u.flagOrigin == null && u.location.continent == goal.location.continent
			&& u.location.DistanceTo(goal.location) <= 2) >= 2;
	}

	private static bool CapitalInDanger(Player ai, Player enemy) {
		var capital = ai.cities.Find(c => c.IsCapital());
		if (capital == null) return false;
		var home = capital.location;
		var attackers = home.neighbors.Values.Where(t => ai.tileKnowledge.isActiveTile(t) && !t.HasCity())
			.SelectMany(t => t.UnitsVisibleTo(ai)).Where(u => u.owner == enemy && u.IsLandUnit()
				&& !u.IsLoaded() && u.CanAttack() && !u.unitType.immobile && !home.IsImpassableTo(u.unitType)).ToList();
		if (attackers.Count == 0) return false;
		var guards = home.unitsOnTile.Where(u => u.owner == ai && !u.IsLoaded() && u.CanDefendOnLand()).ToList();
		return attackers.Count >= guards.Count && attackers.Sum(C7Engine.AI.LandWarAI.Attack)
			> 1.5 * guards.Sum(u => u.DefensiveValue(null));
	}

	// In a losing war, consider separate peace after giving every partner
	// half its own term to arrive. Even one active ally is reason to hold.
	private static bool Unsupported(Player ai, Player enemy, GameData game, PlayerRelationship war, int otherFronts) {
		foreach (var ally in game.GetKnownRivals(ai)) {
			var promises = ai.playerRelationships[ally.id].multiTurnDeals
				.Where(d => d.dealSubType == DealSubType.MilitaryAlliance && d.againstPlayer == enemy.id);
			foreach (var promise in promises) {
				if (2 * (game.turn - promise.turnStartDeal) < promise.dealDuration
					|| (war.citiesLostThisWar == 0 && otherFronts == 0 && Reputation.TrustedWithCredit(ally, ai))
					|| Losses(ally, enemy) + Losses(enemy, ally) > 0) {
					return false;
				}
				// Count visible reinforcements even before their first battle.
				if (ally.units.Any(u => u.location != Tile.NONE && ai.tileKnowledge.isActiveTile(u.location)
					&& u.IsVisibleTo(ai) && !u.IsLoaded() && u.CanAttack()
					&& (u.location.OwningPlayer() == enemy || u.location.OwningPlayer() == ai))) {
					return false;
				}
			}
		}
		return true;
	}

	// A separate peace that breaks a promise immediately ruins the payer's
	// credit, even when its record was clean at the bargaining table.
	internal static bool CanPromisePayments(Player payer, Player receiver, GameData game) =>
		Reputation.TrustedWithCredit(payer, receiver) && !Treaties.HasAllianceAgainst(payer, receiver, game.turn);

	// Prefer cash. Finance only an exact settlement and leave at least
	// half the current surplus available for rebuilding and new expenses.
	internal static TradeOffer Payment(Player payer, Player receiver, int due, GameData game) {
		TradeOffer terms = new() { partOfPeaceTreaty = true };
		if (due <= 0) return terms;
		int cash = Math.Max(0, payer.gold);
		if (due > cash) {
			int duration = Trade.DealDuration(game);
			int installment = (due - cash - 1) / duration + 1;
			if (installment > due / duration || !CanPromisePayments(payer, receiver, game)
				|| installment > Trade.MaxGoldPerTurn(payer) / 2) {
				return null;
			}
			terms.goldPerTurn = installment;
			due -= installment * duration;
		}
		if (due > 0) terms.gold = due;
		return terms;
	}

	// How well the war goes for the AI, from -3 (lost) to 3 (won).
	public static double Standing(Player ai, Player enemy) {
		double strength = Math.Log2(ai.CalculateMilitaryStrength() / enemy.CalculateMilitaryStrength());
		double losses = (Losses(enemy, ai) - Losses(ai, enemy)) / 5.0;
		return Math.Clamp(strength + losses, -3, 3);
	}

	// What loser has lost to winner in the current war.
	private static int Losses(Player loser, Player winner) {
		if (!PlayerRelationship.TryGetRelationship(loser, winner, out PlayerRelationship relationship)) {
			return 0;
		}
		return relationship.unitsLostThisWar + 4 * relationship.citiesLostThisWar;
	}

	public static int MinimumWarTurns(Player ai) {
		int level = Math.Clamp(ai.civilization?.aggression ?? 0, -2, 2) + 2;
		return 5 + 3 * level;
	}

	// Whether the AI would sign a peace where it gets the given gold value
	// and gives the other.
	public static bool Accepts(Player ai, Player enemy, GameData gameData, int valueReceived, int valueGiven) {
		int? price = Price(ai, enemy, gameData);
		return price.HasValue && valueReceived - valueGiven >= price.Value;
	}
}
