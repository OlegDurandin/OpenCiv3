using System.Linq;
using C7Engine;
using Serilog;
using static C7GameData.TerrainImprovement;

namespace C7GameData;

// Civ3's Pillage ([Shift]-[P]): "This order tells a military unit to wreak
// havoc on the square it occupies, destroying terrain improvements. That can
// mean collapsing a mine, destroying irrigation, ripping up roads, or other
// destruction" (the manual).
//
// - Only units with the BIQ's Pillage order: the land combat units.
// - One order removes one improvement, the player doesn't choose which: the
//   most advanced goes first, railroads, then roads, then mines and
//   irrigation, fortresses last (players, Apolyton thread 66971). A railroad
//   becomes a road and a barricade a fortress ("При разграблении баррикада
//   превращается в крепость", the Civilopedia).
// - Ours: pillaging takes the unit's turn; it's allowed on our own squares,
//   unowned ones and those of civilizations we're at war with, never in a
//   city.
public partial class MapUnit {
	private static readonly Layer[] PillageOrder = [Layer.Roads, Layer.ResourceDevelopment, Layer.Holdings];

	// What pillaging the square would destroy, or null.
	public static TerrainImprovement PillageTarget(Tile tile) {
		return PillageOrder.Select(tile.overlays.ImprovementAtLayer).FirstOrDefault(i => i != null);
	}

	public bool CanPillage() {
		if (!unitType.actions.Contains(UnitAction.Pillage) || !movementPoints.canMove) {
			return false;
		}
		if (location == null || location == Tile.NONE || location.HasCity() || PillageTarget(location) == null) {
			return false;
		}
		// Someone else's colony only an enemy may ruin.
		if (location.HasColony && location.colonyOwner != owner.id) {
			Player colonist = EngineStorage.gameData.players.FirstOrDefault(p => p.id == location.colonyOwner);
			if (colonist != null && !PlayerRelationship.AtWar(owner, colonist)) {
				return false;
			}
		}
		Player tileOwner = location.OwningPlayer();
		return tileOwner == null || tileOwner == owner || PlayerRelationship.AtWar(owner, tileOwner);
	}

	public bool Pillage() {
		if (!CanPillage()) {
			return false;
		}
		Tile tile = location;
		TerrainImprovement destroyed = PillageTarget(tile);
		tile.overlays.Remove(destroyed);
		tile.overlays.Add(destroyed.upgradesFrom);
		if (destroyed.key == Tile.TileOverlays.COLONY) {
			tile.colonyOwner = null;
		}
		movementPoints.skipTurn();
		Log.ForContext<MapUnit>().Information($"{this} pillages the {destroyed.key} at {tile}");

		// Mines and irrigation change what the square yields, roads the trade
		// network; everyone watching sees the square as it now is.
		EngineStorage.gameData.InvalidateCachedTradeNetwork();
		foreach (Player player in EngineStorage.gameData.players.Where(p => p.tileKnowledge.isActiveTile(tile))) {
			player.tileKnowledge.TileSeen(tile);
		}
		return true;
	}
}
