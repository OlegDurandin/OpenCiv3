using System;
using System.Collections.Generic;
using C7Engine;

namespace C7GameData {
	// Civ3 invisible units. The Civilopedia: "Submarines are invisible to the
	// enemy ... They can be seen by other submarines, destroyers and AEGIS
	// cruisers." The manual: "Submarines can travel underwater, which hides them
	// from most units' view, but some units (Aegis Cruisers, for example) can
	// spot submarines if they are up to two squares away."
	//
	// A unit with the Detect Invisible ability reveals invisible units next to
	// it; with radar (the AEGIS cruiser) it reveals them up to the radar range.
	public partial class MapUnit {
		public bool IsVisibleTo(Player viewer) {
			if (!unitType.invisible || viewer == null || viewer == owner) {
				return true;
			}

			int radarRange = Math.Max(1, EngineStorage.gameData?.rules.RadarTileVisibility ?? 2);
			HashSet<Tile> adjacent = new(location.GetTilesWithinTileSquare(1));
			foreach (Tile tile in location.GetTilesWithinTileSquare(radarRange)) {
				if (tile == Tile.NONE) {
					continue;
				}
				foreach (MapUnit detector in tile.unitsOnTile) {
					if (detector.owner != viewer || !detector.unitType.detectInvisible) {
						continue;
					}
					if (detector.unitType.hasRadar || adjacent.Contains(tile)) {
						return true;
					}
				}
			}
			return false;
		}
	}
}
