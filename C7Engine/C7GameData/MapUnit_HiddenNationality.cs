using System.Linq;

namespace C7GameData;

// Civ3's "Hidden Nationality" ability, held by the Privateer. Such a unit
// attacks and defends without showing its flag, so fighting it neither needs
// nor causes a declaration of war. Cities are never attacked this way: taking
// a city is an act of war.
public partial class MapUnit {
	// Whether `viewer` can tell which civ this unit belongs to.
	public bool NationalityVisibleTo(Player viewer) {
		return !unitType.hiddenNationality || viewer == owner;
	}

	// Whether this unit and `other` may fight each other even though their
	// owners are at peace.
	public bool CanFightWithoutWar(MapUnit other) {
		if (other == null || other == NONE || other.owner == owner) {
			return false;
		}
		return unitType.hiddenNationality || other.unitType.hiddenNationality;
	}

	// Whether this unit may attack the foreign units on `tile` without a
	// declaration of war. A hidden-nationality unit may attack anyone there;
	// any other unit only if every foreign unit it is at peace with there has
	// hidden nationality.
	public bool CanAttackWithoutWar(Tile tile) {
		if (tile.HasCity() || unitType.attack <= 0) {
			return false;
		}
		var foreignUnits = tile.unitsOnTile.Where(u => u.owner != owner).ToList();
		if (foreignUnits.Count == 0) {
			return false;
		}
		if (unitType.hiddenNationality) {
			return true;
		}
		return foreignUnits.All(u => u.unitType.hiddenNationality || !owner.IsAtPeaceWith(u.owner));
	}
}
