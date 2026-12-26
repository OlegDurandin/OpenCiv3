using System;
using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

public partial class MapUnit {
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
		return new DefensiveShot(best, target, strength / (strength + resistance));
	}

	public record AttackPreview(MapUnit Defender, double? WinChance);

	// Chance to defeat or drive off the first defender, not to take the
	// square. Retreat replaces a fatal hit, so it never changes the winner.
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
		double chance = BattleChance(attack, defense);
		if (DefensiveFire(defender, attackerFighter, direction.Reversed(), visible,
				intent == Intent.WarDeclaration ? defender.owner : null) is DefensiveShot shot) {
			var wounded = HitStrengths(defenderFighter, CombatRole.Attack, direction, shot.Target);
			chance = (1 - shot.HitChance) * chance + shot.HitChance * BattleChance(wounded, defense);
		}
		return double.IsFinite(chance) ? new AttackPreview(defender, chance) : null;
	}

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
	private static double BattleChance(double[] attack, double[] defense) {
		var wins = new double[defense.Length + 1];
		wins[defense.Length] = 1;
		for (int a = attack.Length - 1; a >= 0; a--) {
			for (int d = defense.Length - 1; d >= 0; d--) {
				double p = attack[a] / (attack[a] + defense[d]);
				wins[d] = p * wins[d + 1] + (1 - p) * wins[d];
			}
		}
		return wins[0];
	}
}
