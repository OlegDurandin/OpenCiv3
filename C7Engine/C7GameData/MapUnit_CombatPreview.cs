using System;
using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

public partial class MapUnit {
	// Conquests gives the low rolls to the defender. Unit strengths and
	// percent modifiers are integers, so recover hundredths before division.
	internal static double RoundWinChance(double attack, double defense, bool shipInPort = false) {
		long a = (long)Math.Round(attack * 100);
		long d = (long)Math.Round(defense * 100);
		if (a + d == 0) return double.NaN;
		long threshold = Math.Clamp(1024 * d / (a + d), 1, 1023);
		if (shipInPort) threshold = (threshold + 1) / 2;
		return (1024 - threshold) / 1024.0;
	}

	private static bool RollHit(double chance) => RollHit(chance, GameData.rng);

	internal static bool RollHit(double chance, Random random) =>
		random is GameRandom { IsConquests: true } rng
			? rng.Next(1024) >= 1024 * (1 - chance)
			: random.NextDouble() < chance;

	// Only show actionable, visible, adjacent targets. In particular a human
	// pathfinder can plan through fog, which is not evidence of an enemy.
	public Intent AttackIntentAt(Tile target) {
		if (!Tile.IsTileValid(target) || !location.neighbors.ContainsValue(target) || hitPointsRemaining <= 0
				|| !owner.HasExploredTile(target) || !owner.tileKnowledge.isActiveTile(target)
				|| !CanBeActive() || IsOnSentry || !CanAttack() || !CanAttackThisTurn()
				|| !CanEnterForcefully(target, out var intent)) return Intent.Disabled;
		return intent is Intent.Fight or Intent.WarDeclaration ? intent : Intent.Disabled;
	}

	private readonly record struct DefensiveShot(MapUnit Shooter, MapUnit Target, double HitChance);

	// The same supporting unit fires in combat and in the forecast. When
	// previewing a declaration, treat the intended defender as hostile.
	private DefensiveShot? DefensiveFire(MapUnit defender, MapUnit fighter,
			TileDirection direction, IEnumerable<MapUnit> stack, Player declaringAgainst = null) {
		if (CombatHitPoints() <= 1) return null;
		MapUnit best = NONE;
		double strength = 0;
		foreach (var candidate in stack) {
			if (candidate == defender || candidate.IsLoaded() || candidate.IsAirUnit()
					|| candidate.IsLandUnit() != defender.IsLandUnit() || candidate.defensiveBombardsRemaining <= 0
					|| (candidate.owner != declaringAgainst && candidate.owner.IsAtPeaceWith(owner))) continue;
			double value = candidate.StrengthVersus(fighter, CombatRole.DefensiveBombard, direction);
			if (value > strength) (best, strength) = (candidate, value);
		}
		if (best == NONE) return null;
		// Tied army members can have different attack and defense values.
		// Resolve the shot against the member who actually absorbs it.
		var target = Combatant(best, CombatRole.DefensiveBombardDefense);
		double resistance = target.StrengthVersus(best, CombatRole.DefensiveBombardDefense, direction);
		return new DefensiveShot(best, target, RoundWinChance(strength, resistance));
	}

	public record AttackPreview(MapUnit Defender, double? WinChance);

	// The chance to defeat or drive off the first defender. Either side
	// can withdraw as soon as a regular combat hit leaves it at one HP.
	public AttackPreview PreviewAttack(Tile target, ID defenderId = null) {
		var intent = AttackIntentAt(target);
		if (intent == Intent.Disabled) return null;
		var visible = target.UnitsVisibleTo(owner);
		var defender = defenderId == null ? target.FindTopDefender(this, visible)
			: StealthTargets(target).FirstOrDefault(u => u.id == defenderId);
		if (defender == null) return null;
		if (defender == NONE || !defender.IsCombatUnit())
			return new AttackPreview(defender, null);

		var direction = location.DirectionTo(target);
		var attackerFighter = Combatant(defender, CombatRole.Attack);
		var defenderFighter = defender.Combatant(attackerFighter, CombatRole.Defense);
		attackerFighter = Combatant(defenderFighter, CombatRole.Attack);
		var attack = HitStrengths(defenderFighter, CombatRole.Attack, direction);
		var defense = defender.HitStrengths(attackerFighter, CombatRole.Defense, direction);
		double attackerRetreat = RetreatChance(defender, true);
		double defenderRetreat = defender.DefenderRetreatChance(this, visible);
		if (defenderRetreat > 0 && !defender.HasPossibleRetreat(direction, owner))
			defenderRetreat = 0;
		double chance = BattleChance(attack, defense, attackerRetreat, defenderRetreat);
		if (DefensiveFire(defender, attackerFighter, direction.Reversed(), visible,
				intent == Intent.WarDeclaration ? defender.owner : null) is DefensiveShot shot) {
			var wounded = HitStrengths(defenderFighter, CombatRole.Attack, direction, shot.Target);
			chance = (1 - shot.HitChance) * chance
				+ shot.HitChance * BattleChance(wounded, defense, attackerRetreat, defenderRetreat);
		}
		return double.IsFinite(chance) ? new AttackPreview(defender, chance) : null;
	}

	// Don't reveal unseen units or unexplored terrain through the odds.
	// In fog, assume the defender can leave unless we know otherwise.
	private bool HasPossibleRetreat(TileDirection direction, Player viewer) =>
		RetreatDirections(direction).Any(d => {
			Tile tile = location.neighbors[d];
			if (!Tile.IsTileValid(tile)) return false;
			if (!viewer.HasExploredTile(tile)) return true;
			if (tile.IsWater()) return false;
			if (!viewer.tileKnowledge.isActiveTile(tile)) return true;
			// Roads and camps can change outside the viewer's sight.
			if (TerrainBlocksEntry(tile)) return false;
			return (!tile.HasCity() || tile.cityAtTile.owner == owner)
				&& tile.unitsOnTile.All(u => u.owner == owner || !u.IsVisibleTo(viewer));
		});

	// Imagine successive hits without touching the actual units. Like
	// Combatant(), pick the healthiest army member, then the strongest.
	private double[] HitStrengths(MapUnit opponent, CombatRole role, TileDirection direction, MapUnit wounded = null) {
		if (!IsArmy())
			return Enumerable.Repeat(StrengthVersus(opponent, role, direction),
				hitPointsRemaining - (wounded == this ? 1 : 0)).ToArray();

		return ArmyMembers().SelectMany(member => {
			int health = member.hitPointsRemaining - (wounded == member ? 1 : 0);
			double rank = member.StrengthVersus(opponent, role, null);
			double strength = member.StrengthVersus(opponent, role, direction);
			return Enumerable.Range(1, health).Select(hp => (hp, rank, strength));
		}).OrderByDescending(hit => hit.hp).ThenByDescending(hit => hit.rank)
			.Select(hit => hit.strength).ToArray();
	}

	// With a hits already taken by the attacker and d by the defender,
	// each round moves to (a+1,d) or (a,d+1). Work backwards using one row.
	private static double BattleChance(double[] attack, double[] defense, double attackerRetreat, double defenderRetreat) {
		var wins = new double[defense.Length + 1];
		wins[defense.Length] = 1;
		for (int a = attack.Length - 1; a >= 0; a--) {
			for (int d = defense.Length - 1; d >= 0; d--) {
				double p = RoundWinChance(attack[a], defense[d]);
				double hit = wins[d + 1], miss = wins[d];
				// Only the transition from two HP to one permits a retreat,
				// and only while the opponent still has more than one HP.
				if (defense.Length - d == 2 && attack.Length - a > 1)
					hit += defenderRetreat * (1 - hit);
				if (attack.Length - a == 2 && defense.Length - d > 1)
					miss *= 1 - attackerRetreat;
				wins[d] = p * hit + (1 - p) * miss;
			}
		}
		return wins[0];
	}
}
