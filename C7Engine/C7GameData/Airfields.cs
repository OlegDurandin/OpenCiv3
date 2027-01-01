using System.Collections.Generic;
using System.Linq;
using Serilog;

namespace C7GameData;

// Civ3's airfields. The Civilopedia (GCON_Airfields, TFRM_Airfield) and the
// manual (p.117):
// - workers build them, once Flight is known, "inside your territory or in
//   neutral territory", only on squares that are empty or have a road or a
//   railroad, and the worker is lost;
// - for air units an airfield plays the part of a city with an airport: it
//   can be the target of a re-base and the base of any mission, with no
//   limit to the planes on it;
// - only the civ that built it can use it; it passes to the civ whose
//   territory it comes to lie in, unless that civ doesn't know Flight, in
//   which case it is destroyed.
//
// Ours: since an airfield is what an airport is to planes, our planes on it
// heal fully in a turn, as in a city with an airport.
public static class Airfields {
	private static readonly ILogger log = Log.ForContext(typeof(Airfields));

	public static bool BuildsAirfield(this Terraform terraform) => terraform.Improvement?.key == Tile.TileOverlays.AIRFIELD;

	// Where a worker of the player may build one, besides the terraform's
	// own requirements (tech, holdings).
	public static bool CanBuildOn(Player player, Tile tile) {
		if (!tile.IsLand() || tile.HasCity() || !tile.overlayTerrainType.allowAirfields) {
			return false;
		}
		Player territory = tile.OwningPlayer();
		if (territory != null && territory != player) {
			return false;
		}
		// Nothing but a road or railroad may be on it.
		return tile.overlays.GetImprovements().All(i => i.layer == TerrainImprovement.Layer.Roads);
	}

	// The worker that finishes an airfield is used up in it.
	public static void OnBuilt(Player player, Tile tile, IEnumerable<MapUnit> builders) {
		tile.airfieldOwner = player.id;
		foreach (MapUnit worker in builders.ToList()) {
			log.Information($"{worker} is used up in the airfield at {tile}");
			worker.RemoveFromPlay();
		}
	}

	// Airfields follow the borders.
	public static void DoTurn(GameData gameData) {
		foreach (Tile tile in gameData.map.tiles.Where(t => t.HasAirfield)) {
			Player territory = tile.OwningPlayer();
			if (territory == null || territory.id == tile.airfieldOwner) {
				continue;
			}
			Capture(gameData, tile, territory);
		}
	}

	// The airfield passes to the player, or is destroyed if they don't know
	// how to fly. Barbarians never keep one.
	internal static void Capture(GameData gameData, Tile tile, Player player) {
		Terraform build = gameData.Terraforms.FirstOrDefault(t => t.BuildsAirfield());
		if (!player.isBarbarians && (build == null || player.HasTech(build.RequiredTech))) {
			log.Information($"The airfield at {tile} passes to {player}");
			tile.airfieldOwner = player.id;
		} else {
			log.Information($"The airfield at {tile} is destroyed: {player} doesn't know how to fly");
			Remove(gameData, tile);
		}
	}

	public static void Remove(GameData gameData, Tile tile) {
		TerrainImprovement airfield = gameData.terrainImprovements.FirstOrDefault(i => i.key == Tile.TileOverlays.AIRFIELD);
		if (airfield != null) {
			tile.overlays.Remove(airfield);
		}
		tile.airfieldOwner = null;
		foreach (Player player in gameData.players.Where(p => p.tileKnowledge.activeTiles.Contains(tile))) {
			player.tileKnowledge.TileSeen(tile);
		}
	}
}
