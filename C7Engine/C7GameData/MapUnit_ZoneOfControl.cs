using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using static C7Engine.Translation;

namespace C7GameData {
	// Civ3 zones of control. Civ3 dropped movement-blocking zones of control:
	// units move freely past each other, but "some military units ... can
	// launch an attack on any enemy unit foolish enough to pass through an
	// adjacent terrain square" (manual). The Civilopedia lists the units with
	// the zone of control ability and says units in a fortress get one too.
	//
	// The manual leaves the details out. They come from Conquests itself
	// (0x4a7740, called after each step by 0x5b9144):
	//  - it triggers when a unit moves from one square next to the shooter to
	//    another square that is also next to it, both land or both water, so a
	//    ship entering or leaving a port is safe;
	//  - only the strongest shooter of all the squares around fires, once;
	//  - it is a single roll, not a battle, with the chance A / (A + 16 * D),
	//    where A is the higher of the shooter's attack and bombard strength and
	//    D is the moving unit's defense; a unit with no defense is left alone;
	//  - a hit removes one hit point and can never kill the moving unit;
	//  - the shooter must be at war with the moving unit and see it.
	//
	// The batteries of an enemy city, a Coastal Fortress above all, fire at
	// ships under the same rules, with the Naval Power of all its buildings
	// added up (0x4c1310). They compete with the units for the single shot,
	// and resisters don't silence them.
	public partial class MapUnit {
		public const int ZONE_OF_CONTROL_DEFENSE_FACTOR = 16;

		// An army, which has the zone of control ability in Conquests but no
		// strength of its own, makes the attack with its strongest member.
		public double ZoneOfControlStrength() {
			if (IsArmy()) {
				return ArmyMembers().Select(m => m.ZoneOfControlStrength()).DefaultIfEmpty(0).Max();
			}
			return Math.Max(unitType.attack, unitType.cruiseMissile ? 0 : unitType.bombard);
		}

		// Conquests rolls a number out of 1024 against the chance to miss.
		public static double ZoneOfControlHitChance(double strength, double moverDefense) {
			if (strength <= 0) {
				return 0;
			}
			double defense = ZONE_OF_CONTROL_DEFENSE_FACTOR * moverDefense;
			return (1024 - Math.Clamp(Math.Floor(1024 * defense / (defense + strength)), 1, 1023)) / 1024;
		}

		// The defense a passing unit is shot at with: an army's is the average
		// of its units', rounded (0x5be530).
		private int DefenseInPassing() {
			if (!IsArmy()) {
				return unitType.defense;
			}
			List<MapUnit> members = ArmyMembers();
			return members.Count == 0 ? 0 : (members.Sum(m => m.unitType.defense) + members.Count / 2) / members.Count;
		}

		private bool IsEnemySeenBy(Player shooter) {
			return shooter != owner && !shooter.IsAtPeaceWith(owner) && (shooter.isBarbarians || IsVisibleTo(shooter));
		}

		// Whether this unit makes zone of control attacks on the moving unit.
		public bool ExertsZoneOfControlAgainst(MapUnit mover) {
			// An army fires for its units.
			if (IsInArmy() || ZoneOfControlStrength() <= 0) {
				return false;
			}
			// Land units intercept land units and ships intercept ships. Units
			// at sea aboard a ship don't intercept anyone.
			if (IsLandUnit() != mover.IsLandUnit() || IsWaterUnit() != mover.IsWaterUnit() || IsLandUnit() && location.IsWater()) {
				return false;
			}
			return (unitType.zoneOfControl || IsArmy() || location.HasFortress || IsLandUnit() && InWalledTown())
				&& mover.IsEnemySeenBy(owner);
		}

		// In a town, not a city, with walls or another building that withstands
		// bombardment (0x437ee0).
		private bool InWalledTown() {
			return location.cityAtTile is City city && city.SizeLevel() == 1 && city.ActiveBuildings().Any(b => b.bombardDefense > 0);
		}

		// Who fires at this unit as it passes from one square to the other: the
		// strongest enemy battery or unit next to both, a battery first.
		public (City city, MapUnit unit, double strength) PassingFire(Tile from, Tile to) {
			(City, MapUnit, double) best = (null, null, 0);
			if (from.IsWater() != to.IsWater()) {
				return best;
			}
			foreach (Tile tile in from.neighbors.Values.Intersect(to.neighbors.Values).Where(Tile.IsTileValid)) {
				if (IsWaterUnit() && tile.cityAtTile is City city && IsEnemySeenBy(city.owner)) {
					int power = city.ActiveBuildings().Sum(b => b.navalPower);
					if (power > best.Item3) {
						best = (city, null, power);
					}
				}
				foreach (MapUnit unit in tile.unitsOnTile.Where(u => u.ExertsZoneOfControlAgainst(this))) {
					if (unit.ZoneOfControlStrength() > best.Item3) {
						best = (null, unit, unit.ZoneOfControlStrength());
					}
				}
			}
			return best;
		}

		// Called after this unit moved from `from` to its current location.
		public void SufferZoneOfControlAttacks(Tile from) {
			int defense = DefenseInPassing();
			if (defense <= 0 || CombatHitPoints() <= 1) {
				return;
			}
			(City city, MapUnit interceptor, double strength) = PassingFire(from, location);
			if (strength <= 0 || GameData.rng.NextDouble() >= ZoneOfControlHitChance(strength, defense)) {
				return;
			}
			// The shot takes no lives, not even of a unit in an army.
			MapUnit victim = IsArmy() ? ArmyMembers().MaxBy(m => m.hitPointsRemaining) : this;
			if (victim.hitPointsRemaining <= 1) {
				return;
			}
			victim.hitPointsRemaining -= 1;
			log.Information($"{(object)interceptor ?? city} hits {this} in passing");
			if (city != null && owner.isHuman) {
				new MsgShowTemporaryPopup(owner.id, TrFormat("The coastal fortress of {0} has fired on our {1}.", city.name, Tr(unitType.name)), location).send();
			}
		}
	}
}
