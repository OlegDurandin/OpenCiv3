using System;
using System.Collections.Generic;
using System.Linq;

namespace C7GameData {
	// Civ3 zones of control. Civ3 dropped movement-blocking zones of control:
	// units move freely past each other, but "some military units ... can
	// launch an attack on any enemy unit foolish enough to pass through an
	// adjacent terrain square" (manual). The Civilopedia lists the units with
	// the zone of control ability and says units in a fortress get one too.
	//
	// The details are not in the official documentation. We follow the
	// CivFanatics descriptions, the most detailed of which comes from reading
	// the game's code (forums.civfanatics.com/threads/zones-of-control.682034):
	//  - it triggers when an enemy moves from one square next to the unit to
	//    another square that is also next to it;
	//  - it is a single roll, not a battle: the strongest unit of the stack
	//    hits with chance A / (A + 16 * D), where A is the higher of its attack
	//    and bombard strength and D is the moving unit's defense;
	//  - a hit removes one hit point and can never kill the moving unit.
	public partial class MapUnit {
		public const int ZONE_OF_CONTROL_DEFENSE_FACTOR = 16;

		// An army, which has the zone of control ability in Conquests but no
		// strength of its own, makes the attack with its strongest member.
		public double ZoneOfControlStrength() {
			if (IsArmy()) {
				return ArmyMembers().Select(m => m.ZoneOfControlStrength()).DefaultIfEmpty(0).Max();
			}
			return Math.Max(unitType.attack, unitType.bombard);
		}

		public static double ZoneOfControlHitChance(double interceptorStrength, double moverDefense) {
			if (interceptorStrength <= 0) {
				return 0;
			}
			return interceptorStrength / (interceptorStrength + ZONE_OF_CONTROL_DEFENSE_FACTOR * moverDefense);
		}

		// Whether this unit makes zone of control attacks on the moving unit.
		public bool ExertsZoneOfControlAgainst(MapUnit mover) {
			if (owner == mover.owner || owner.IsAtPeaceWith(mover.owner)) {
				return false;
			}
			if (loadedOnUnitId != null || ZoneOfControlStrength() <= 0) {
				return false;
			}
			// Land units intercept land units and ships intercept ships.
			if (IsLandUnit() != mover.IsLandUnit() || IsWaterUnit() != mover.IsWaterUnit()) {
				return false;
			}
			return unitType.zoneOfControl || (IsLandUnit() && location.HasFortress);
		}

		// The strongest intercepting unit of each enemy stack whose zone of
		// control covers both the square we left and the square we entered.
		public List<MapUnit> ZoneOfControlInterceptors(Tile from, Tile to) {
			List<MapUnit> result = new();
			HashSet<Tile> nextToDestination = to.neighbors.Values.ToHashSet();
			foreach (Tile tile in from.neighbors.Values) {
				if (tile == to || !nextToDestination.Contains(tile)) {
					continue;
				}
				MapUnit best = tile.unitsOnTile
					.Where(u => u.ExertsZoneOfControlAgainst(this))
					.OrderByDescending(u => u.ZoneOfControlStrength())
					.FirstOrDefault();
				if (best != null) {
					result.Add(best);
				}
			}
			return result;
		}

		// Called after this unit moved from `from` to its current location.
		public void SufferZoneOfControlAttacks(Tile from) {
			// Non-combat units (workers, settlers) are captured, not shot at.
			if (!IsCombatUnit()) {
				return;
			}
			foreach (MapUnit interceptor in ZoneOfControlInterceptors(from, location)) {
				if (CombatHitPoints() <= 1) {
					return;
				}
				MapUnit victim = Combatant(interceptor, CombatRole.Defense);
				double chance = ZoneOfControlHitChance(interceptor.ZoneOfControlStrength(), victim.unitType.defense);
				if (GameData.rng.NextDouble() < chance) {
					victim.hitPointsRemaining -= 1;
					log.Information($"{interceptor} hits {this} with a zone of control attack");
				}
			}
		}
	}
}
