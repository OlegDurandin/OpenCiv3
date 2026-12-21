using System;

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

		// An AI allied against the enemy doesn't make a separate peace unless
		// it is losing badly.
		if (Treaties.HasAllianceAgainst(ai, enemy) && s > -1.5) {
			return null;
		}

		int turnsAtWar = gameData.turn - ours.warStartTurn;
		if (ours.startedCurrentWar && s >= 0 && turnsAtWar < MinimumWarTurns(ai)) {
			return null;
		}

		int k = 100 * (Math.Max(0, ai.EraIndex()) + 1);
		double price = 0;
		if (s > 0.5) {
			price = (s - 0.5) * k;
		} else if (s < -0.5) {
			price = (s + 0.5) * k;
		}
		return (int)Math.Round(price / 10) * 10;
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
