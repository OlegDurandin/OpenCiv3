using System.Linq;
using C7Engine;
using Serilog;

namespace C7GameData;

// Another civilization's colony, airfield, outpost or radar tower guards its
// square as a city does, even with no units there (Civ3Conquests.exe
// 0x5b59e0, 0x57f0c0). Only a unit that can attack enters, at war, and the
// holding falls to it at once (0x5bd5f5-0x5bda7a): an airfield passes to a
// civilization that could build one, anything else is destroyed.
public partial class MapUnit {
	// The other civilization holding the square, or null.
	public Player ForeignHolder(Tile tile) {
		// Paths ask this of every square, so look at the plain fields first.
		if (tile.colonyOwner == null && tile.airfieldOwner == null && tile.outpostOwner == null && tile.radarTowerOwner == null)
			return null;
		ID holder = tile.HoldingsOwner();
		return holder == null || holder == owner.id ? null : EngineStorage.gameData?.GetPlayer(holder);
	}

	// Whether entering the square would be a second attack in one turn.
	// Taking an undefended city, camp, holding or civilian counts as one.
	public bool HasSpentAttackOn(Tile tile) {
		if (CanAttackThisTurn()) return false;
		return HasForeignCity(tile, owner) || HasForeignUnits(tile, owner)
			|| (!unitType.hiddenNationality && ((tile.HasBarbarianCamp() && !owner.isBarbarians) || ForeignHolder(tile) != null));
	}

	private void SeizeHolding(Tile tile, GameData gameData) {
		if (ForeignHolder(tile) is not Player holder || (owner.IsAtPeaceWith(holder) && !unitType.hiddenNationality))
			return;
		Log.ForContext<MapUnit>().Information($"{this} takes the holding of {holder} at {tile}");
		Attitude.RecordWarDamage(holder, owner, 2);

		if (tile.HasColony) {
			if (holder.isHuman)
				new MsgShowTemporaryPopup(holder.id,
					Translation.TrFormat("{0} captured our colony.", Translation.Tr(owner.isBarbarians
						? BarbarianTribes.Name(gameData, barbarianTribe) : owner.civilization.name)), tile).send();
			Colonies.Remove(gameData, tile);
		} else if (tile.HasAirfield) {
			// Planes can't hold an airfield against troops.
			foreach (MapUnit plane in tile.unitsOnTile.Where(u => u.IsAirUnit() && u.owner == holder).ToList())
				plane.RemoveFromPlay();
			Airfields.Capture(gameData, tile, owner);
		} else {
			Installations.Remove(gameData, tile);
		}
	}
}
