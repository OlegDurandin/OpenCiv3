using System.Linq;
using C7Engine;

namespace C7GameData;

// Missiles: cruise missiles bombard like artillery and are spent doing it;
// nuclear weapons strike a square, see NuclearStrike.
public partial class MapUnit {
	public bool IsMissile() {
		return unitType.cruiseMissile || unitType.nuclearWeapon;
	}

	// How far the unit strikes: an ICBM anywhere in the world (Civilopedia),
	// a Tactical Nuke as far as its bombard range (6, as the Civilopedia says).
	public int StrikeRange() {
		return unitType.icbm ? int.MaxValue : unitType.bombardRange;
	}

	public bool CanNukeTile(Tile tile) {
		if (!unitType.nuclearWeapon || !Tile.IsTileValid(tile) || tile == location)
			return false;
		if (!CanAttackThisTurn() || !movementPoints.canMove)
			return false;
		if (location.DistanceTo(tile) > StrikeRange())
			return false;
		if (tile.cityAtTile?.owner == owner)
			return false;
		GameData gameData = EngineStorage.gameData;
		return !NuclearStrike.Victims(owner, tile).Any(v => gameData.AreInLockedPeace(owner, v));
	}
}
