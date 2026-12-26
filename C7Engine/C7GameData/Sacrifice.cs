using System.Linq;
using C7Engine;

namespace C7GameData;

public static class Sacrifice {
	// Conquests awards twice the unit's base shield cost. Several active
	// altars still apply the editor's "Double Sacrifice" effect only once.
	public static int Culture(MapUnit unit) {
		if (!unit.unitType.actions.Contains(UnitAction.Sacrifice) || unit.hitPointsRemaining <= 0
				|| !unit.movementPoints.canMove || unit.IsLoaded() || !unit.IsCaptive()
				|| unit.location?.cityAtTile is not City city || city.owner != unit.owner
				|| !unit.owner.KnowsAdvance(t => t.PermitsSacrifice)) return 0;
		return unit.unitType.shieldCost * (city.ActiveBuildings().Any(b => b.doublesSacrifice) ? 4 : 2);
	}

	// Recheck the exact terms shown by the confirmation dialog.
	public static bool Execute(MapUnit unit, City city, int expectedCulture) {
		var game = EngineStorage.gameData;
		if (expectedCulture <= 0 || game.GetUnit(unit.id) != unit || unit.location.cityAtTile != city
				|| Culture(unit) != expectedCulture) return false;
		int before = city.GetBorderExpansionLevel();
		city.perPlayerCulture[city.owner] += expectedCulture;
		unit.RemoveFromPlay();
		if (city.GetBorderExpansionLevel() != before) {
			game.UpdateTileOwners();
			game.InvalidateCachedTradeNetwork();
		}
		return true;
	}
}
