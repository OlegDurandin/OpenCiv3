using System.Linq;
using C7Engine;

namespace C7GameData;

// Civ3's "Sink in Sea" and "Sink in Ocean" unit abilities.
//
// - The manual: Galleys "have a 50% chance of being lost if they end their
//   move in a Sea or Ocean square"; Caravels "are never lost in Sea squares,
//   but founder 50% percent of the time in Ocean squares". In Conquests the
//   Curragh and the Dromon sink like the Galley.
// - A ship in a city is safe, whatever the terrain around it.
// - A civilization with the Great Lighthouse ("Safe Sea Travel") doesn't lose
//   ships on sea squares, but still loses them on ocean squares.
// - Seafaring civilizations lose ships less often (see Rules.SinkingChance).
// - The roll happens when the owner ends its turn. The units a sinking ship
//   carries go down with it.
// - Pathfinding (goto, the AI) routes such ships only through squares where
//   they are safe. A destination where they risk sinking can still be chosen
//   by the player.
public partial class MapUnit {
	// Whether this unit could sink if it ended its turn on the tile.
	public bool RisksSinkingAt(Tile tile) {
		if (owner == null || !IsWaterUnit() || !Tile.IsTileValid(tile) || tile.cityAtTile != null) {
			return false;
		}
		if (tile.IsSea()) {
			return unitType.sinksInSea && !owner.HasSafeSeaTravel();
		}
		if (tile.IsOcean()) {
			return unitType.sinksInOcean;
		}
		return false;
	}

	// The chance that this unit sinks if it ends its turn on the tile.
	public double SinkingChanceAt(Tile tile) {
		if (!RisksSinkingAt(tile)) {
			return 0;
		}
		return owner.IsSeafaring() ? owner.rules.SinkingChanceForSeafaringCivs : owner.rules.SinkingChance;
	}

	// Rolls for each of the player's ships that ends its turn where it can
	// sink, and removes the ones that are lost.
	public static void SinkShipsAtSea(Player player, GameData gameData) {
		foreach (MapUnit unit in gameData.mapUnits.Where(u => u.owner == player && u.IsWaterUnit()).ToList()) {
			if (unit.hitPointsRemaining <= 0) {
				continue;
			}
			double chance = unit.SinkingChanceAt(unit.location);
			if (chance <= 0 || GameData.rng.NextDouble() >= chance) {
				continue;
			}

			Tile location = unit.location;
			string name = unit.unitType.name;
			gameData.RemoveUnit(unit);
			if (player.isHuman) {
				new MsgUnitLostAtSea(player.id, name, location).send();
			}
		}
	}
}
