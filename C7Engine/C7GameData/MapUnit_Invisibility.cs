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
	//
	// The Civilopedia also says submarines are invisible "until they attack a
	// surface ship, after which they disappear again": the side attacked sees
	// the submarine while it fights, and loses sight of it after the fight.
	public partial class MapUnit {
		// The players an attack of this unit shows it to, until it is over.
		private readonly HashSet<Player> revealedTo = [];

		internal void RevealTo(Player player) => revealedTo.Add(player);

		internal void HideFrom(Player player) => revealedTo.Remove(player);

		public bool IsVisibleTo(Player viewer) {
			if (!unitType.invisible || viewer == null || viewer == owner || revealedTo.Contains(viewer)) {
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
