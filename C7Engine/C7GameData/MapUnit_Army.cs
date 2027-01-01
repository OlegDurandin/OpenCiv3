using System;
using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

// Civ3's armies. An army is a container unit: units are loaded into it in a
// city, after which they move and fight as one.
//
// - Units can only be loaded while the army is in one of its owner's cities,
//   and only land combat units: no settlers, workers, leaders, other armies or
//   units that can only bombard.
// - An army holds three units, four once its owner has a building that allows
//   larger armies (the Pentagon).
// - Units can't leave an army unless its unit type has the Unload action, which
//   the stock Civ3 army doesn't have.
// - An army moves one move faster than its slowest member.
// - In combat the army's hit points are the sum of its members'. Each round the
//   member with the most hit points left fights, so the members take turns as
//   the battle wears them down. The army dies, with everything in it, once all
//   of its members are out of hit points.
public partial class MapUnit {
	// Conquests adds the formation bonus before terrain and other modifiers.
	internal double BaseCombatStrength(CombatRole role) {
		double strength = unitType.BaseStrength(role);
		if (role is not (CombatRole.Attack or CombatRole.Defense) || Carrier() is not { } army || !army.IsArmy())
			return strength;

		int total = army.ArmyMembers().Sum(m => role == CombatRole.Attack ? m.unitType.attack : m.unitType.defense);
		int divisor = owner.OwnsBuilding(b => b.HasWonderFlag(Save.SaveBuilding.WonderFlag.IncreasedArmyValue)) ? 4 : 6;
		return strength + total / divisor; // Integer division intentionally rounds down.
	}

	public bool IsArmy() {
		return unitType.isArmy;
	}

	// The units loaded into this army; empty for anything else.
	public List<MapUnit> ArmyMembers() {
		if (!IsArmy() || !Tile.IsTileValid(location)) {
			return [];
		}
		return location.unitsOnTile.Where(u => u.IsLoadedIn(this)).ToList();
	}

	// The unit this unit is loaded into, or null.
	public MapUnit Carrier() {
		if (loadedOnUnitId == null || !Tile.IsTileValid(location)) {
			return null;
		}
		return location.unitsOnTile.FirstOrDefault(u => u.id == loadedOnUnitId);
	}

	public bool IsInArmy() {
		return Carrier()?.IsArmy() ?? false;
	}

	// How many units this unit can carry. Armies hold one more unit once their
	// owner has a building that allows larger armies.
	public int Capacity() {
		int capacity = unitType.capacity;
		if (IsArmy() && owner != null && owner.OwnsBuilding(b => b.HasWonderFlag(Save.SaveBuilding.WonderFlag.AllowsLargerArmies))) {
			capacity += 1;
		}
		return capacity;
	}

	// Whether this unit can go into an army.
	public bool CanJoinArmy() {
		UnitPrototype type = unitType;
		if (!IsLandUnit() || type.isArmy || type.isLeader || type.isSettler || type.isWorker) {
			return false;
		}
		// Units that can only bombard (catapults, artillery) stay out.
		return type.attack > 0 || (type.defense > 0 && type.bombard == 0);
	}

	// The hit points this unit fights with: for an army, its members' total.
	public int CombatHitPoints() {
		if (!IsArmy()) {
			return hitPointsRemaining;
		}
		return ArmyMembers().Sum(m => m.hitPointsRemaining);
	}

	public int CombatMaxHitPoints() {
		if (!IsArmy()) {
			return maxHitPoints;
		}
		return ArmyMembers().Sum(m => m.maxHitPoints);
	}

	// The unit that fights the next combat round for this unit: for an army,
	// the member with the most hit points left, the strongest one on a tie.
	// An empty army fights itself, with no strength.
	public MapUnit Combatant(MapUnit opponent, CombatRole role) {
		if (!IsArmy()) {
			return this;
		}
		MapUnit best = ArmyMembers()
			.Where(m => m.hitPointsRemaining > 0)
			.OrderByDescending(m => m.hitPointsRemaining)
			.ThenByDescending(m => m.StrengthVersus(opponent, role, null))
			.FirstOrDefault();
		return best ?? this;
	}

	// Takes one hit point of damage. An army takes it from the member that is
	// fighting for it.
	internal void TakeHit(MapUnit opponent, CombatRole role) {
		Combatant(opponent, role).hitPointsRemaining -= 1;
	}

	// An army's attack or defense as a whole is the average of its members',
	// rounded (0x5be3f0, 0x5be530).
	private int AverageOfMembers(Func<UnitPrototype, int> value) {
		List<MapUnit> members = ArmyMembers();
		return members.Count == 0 ? 0 : (members.Sum(m => value(m.unitType)) + members.Count / 2) / members.Count;
	}

	// Whether this unit can attack. A few weak attackers don't make up for an
	// army of units that can't.
	public bool CanAttack() {
		return (IsArmy() ? AverageOfMembers(t => t.attack) : unitType.attack) > 0;
	}

	// How good this unit is at defending against the opponent, to pick a
	// tile's defender: strength times hit points. An army counts its best
	// member's strength and all of its hit points.
	public double DefensiveValue(MapUnit opponent, TileDirection? attackDirection = null) {
		if (!IsArmy()) {
			return StrengthVersus(opponent, CombatRole.Defense, attackDirection) * hitPointsRemaining;
		}
		List<MapUnit> members = ArmyMembers();
		if (members.Count == 0) {
			return 0;
		}
		return members.Max(m => m.StrengthVersus(opponent, CombatRole.Defense, attackDirection)) * CombatHitPoints();
	}

	public static int FormationMovementPoints(IEnumerable<MapUnit> members) =>
		members.Min(m => m.MaxMovementPoints()) + 1;

	private int ArmyMovementPoints() {
		List<MapUnit> members = ArmyMembers();
		if (members.Count == 0) {
			return unitType.movement;
		}
		return FormationMovementPoints(members);
	}

	// Members of an army spend their moves with it, so that they only heal on
	// turns the army rests.
	private void SpendArmyMembersMoves() {
		foreach (MapUnit member in ArmyMembers()) {
			member.movementPoints.onConsumeAll();
		}
	}

	// Whether the player can support another army.
	public static bool CanSupportAnotherArmy(Player player) {
		int citiesPerArmy = player.rules.CitiesNeededToSupportAnArmy;
		int armies = player.units.Count(u => u.IsArmy());
		return (armies + 1) * citiesPerArmy <= player.cities.Count;
	}
}
