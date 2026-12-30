using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using static C7GameData.Save.SaveUnitPrototype;

namespace C7Engine.AI.StrategicAI;

// Starting an ordinary campaign and choosing its opponent are separate
// decisions. Scoring a target must never consume gameplay randomness.
internal static class WarPlanning {
	// Conquests 0x447360. Rank 1 is strongest. An empire short of
	// attackers or defenders has to pass each applicable readiness check.
	internal static bool ConsidersWar(Player us, GameData game, int rank, Random random) {
		if (random.Next(rank) != 0) return false;
		if (game.DifficultyIndex == 0 && random.Next(32) != 0) return false;
		if (random.Next(12 - 2 * Attitude.AggressionModifier(us, game)) != 0) return false;
		if (us.government.warWeariness > 0 && random.Next(2) != 0) return false;

		var (attack, defense) = Roles(us);
		int cities = us.cities.Count;
		if ((attack < cities / 2 || defense < cities) && random.Next(2) != 0) return false;
		if ((attack < cities / 2 || defense < 2 * cities) && random.Next(2) != 0) return false;
		if ((attack < cities || defense < 2 * cities) && random.Next(2) != 0) return false;
		return true;
	}

	// LEAD stores a single role per unit. OpenCiv3 has prototype flags,
	// so classify dual-purpose troops once by their stronger attribute.
	private static (int attack, int defense) Roles(Player player) {
		int attack = 0, defense = 0;
		foreach (var unit in player.units) {
			var type = unit.unitType;
			bool offensive = type.flags.Contains(Flag.AIOffense);
			bool defensive = type.flags.Contains(Flag.AIDefense);
			if (offensive && (!defensive || type.attack > type.defense)) attack++;
			else if (defensive) defense++;
		}
		return (attack, defense);
	}

	// Conquests 0x439590. Limit proximity to known cities. Continue
	// using OpenCiv3's own route and garrison checks for the actual city.
	internal static int TargetScore(GameData game, Player us, Player enemy, IReadOnlyDictionary<Player, int> ranks) {
		if (!ranks.TryGetValue(enemy, out int rank) || enemy.cities.Count == 0
				|| !PlayerRelationship.TryGetRelationship(us, enemy, out var ours)
				|| !PlayerRelationship.TryGetRelationship(enemy, us, out var theirs)) return 0;
		int score = 2 * (ranks.Count - rank);
		var capital = us.cities.Find(c => c.IsCapital());
		if (capital != null) {
			int distance = enemy.cities
				.Where(c => c.location.continent == capital.location.continent && us.tileKnowledge.isTileKnown(c.location))
				.Select(c => capital.location.RankDistanceTo(c.location)).DefaultIfEmpty(int.MaxValue).Min();
			score += 64 / Math.Max(1, distance);
		}
		score += Attitude.Of(us, enemy, game) switch {
			Attitude.Band.Polite => 1,
			Attitude.Band.Cautious => 2,
			Attitude.Band.Annoyed => 4,
			Attitude.Band.Furious => 8,
			_ => 0
		};
		var (attack, defense) = Roles(enemy);
		score += ((attack + defense) / enemy.cities.Count) switch { 0 => 4, 1 => 2, 2 => 1, _ => 0 };
		if (enemy.government?.transitionType == true) score++;

		if (ours.multiTurnDeals.Any(d => d.dealSubType is DealSubType.ResourcePerTurn or DealSubType.LuxuryPerTurn))
			score = score * 3 / 4;
		if (!us.cities.Any(a => enemy.cities.Any(b => a.location.continent == b.location.continent))) score /= 2;
		if (ranks.Keys.Any(ally => ally != enemy && Treaties.WouldDefend(ally, enemy, us, game))) score /= 2;
		int excess = Math.Max(0, ours.warDamage - theirs.warDamage);
		return (int)(score / (1L + excess / Math.Max(1, us.cities.Count)));
	}
}
