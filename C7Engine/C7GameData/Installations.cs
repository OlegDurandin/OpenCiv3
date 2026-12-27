using System.Collections.Generic;
using System.Linq;
using C7Engine;
using Serilog;

namespace C7GameData;

// Civ3's outposts and radar towers, built by workers like airfields.
//
// Outposts (Civilopedia GCON_Outposts, the manual "Build Outpost"): once
// Masonry is known, a worker builds one in our territory or in neutral
// territory, and is lost. It lifts the fog of war around it, two squares
// on flat land, three on hills and four on mountains, for its owner only.
//
// Radar towers (Civilopedia GCON_Radar_Towers, the manual "Build Radar
// Tower"): our units within two squares of one of our towers attack and
// defend 25% better; more towers don't add up. Its worker is lost too, and
// only its owner gains from it. The tech comes from the BIQ: Advanced
// Flight in Conquests, where the manual says Radio.
//
// Both: only on land the terrain allows (the editor's "Allows Outposts" and
// "Allows Radar Towers"), on a square that is empty or has a mine,
// irrigation or a road; destroyed when the square falls into another
// civilization's territory.
//
// Ours: radar towers may be built in neutral territory too, as outposts (the
// manual says "within your territory"); both go when their owner is
// destroyed; someone else's can only be pillaged by an enemy; an outpost
// looks like its owner's era.
public static class Installations {
	private static readonly ILogger log = Log.ForContext(typeof(Installations));

	public static readonly StrengthBonus RadarTowerBonus = new("Radar tower", 0.25);
	public const int RadarTowerRange = 2;

	public static bool BuildsOutpost(this Terraform terraform) => terraform.Improvement?.key == Tile.TileOverlays.OUTPOST;

	public static bool BuildsRadarTower(this Terraform terraform) => terraform.Improvement?.key == Tile.TileOverlays.RADAR_TOWER;

	public static bool BuildsFortification(this Terraform terraform) =>
		terraform.Improvement is { } built && (built.key == Tile.TileOverlays.FORTRESS || built.upgradesFrom?.key == Tile.TileOverlays.FORTRESS);

	public static bool BuildsInstallation(this Terraform terraform) => terraform.BuildsOutpost() || terraform.BuildsRadarTower();

	// Where a worker of the player may build one, besides the terraform's own
	// requirements (tech, holdings).
	public static bool CanBuildOn(Terraform terraform, Player player, Tile tile) {
		if (!tile.IsLand() || tile.HasCity()) {
			return false;
		}
		bool allowed = terraform.BuildsOutpost() ? tile.overlayTerrainType.allowOutposts : tile.overlayTerrainType.allowRadarTowers;
		if (!allowed) {
			return false;
		}
		Player territory = tile.OwningPlayer();
		if (territory != null && territory != player) {
			return false;
		}
		return tile.overlays.GetImprovements()
			.All(i => i.layer is TerrainImprovement.Layer.Roads or TerrainImprovement.Layer.ResourceDevelopment);
	}

	// The worker that finishes one is used up in it.
	public static void OnBuilt(Terraform terraform, Player player, Tile tile, IEnumerable<MapUnit> builders) {
		if (terraform.BuildsOutpost()) {
			tile.outpostOwner = player.id;
		} else {
			tile.radarTowerOwner = player.id;
		}
		foreach (MapUnit worker in builders.ToList()) {
			log.Information($"{worker} is used up in the {terraform.Improvement.key} at {tile}");
			worker.RemoveFromPlay();
		}
		if (terraform.BuildsOutpost()) {
			player.tileKnowledge.AddTileToKnown(tile, true);
		}
	}

	// How far an outpost sees: farther from higher ground.
	public static int OutpostSight(Tile tile) {
		int height = tile.overlayTerrainType.height;
		return height >= 4 ? 4 : height >= 2 ? 3 : 2;
	}

	// The squares the player sees from an outpost of theirs on the tile.
	public static IEnumerable<Tile> SeenFromOutpost(Player player, Tile tile) {
		if (!tile.IsOutpostOf(player)) {
			return [];
		}
		return tile.GetTilesWithinTileSquare(OutpostSight(tile)).Where(Tile.IsTileValid);
	}

	// Whether one of the player's radar towers covers the tile.
	public static bool UnderRadar(Player player, Tile tile) {
		if (player == null || !Tile.IsTileValid(tile)) {
			return false;
		}
		return tile.GetTilesWithinTileSquare(RadarTowerRange).Any(t => Tile.IsTileValid(t) && t.IsRadarTowerOf(player));
	}

	// They go in another civilization's territory, and with their owner.
	public static void DoTurn(GameData gameData) {
		foreach (Tile tile in gameData.map.tiles.Where(t => t.HasOutpost || t.HasRadarTower).ToList()) {
			ID ownerId = tile.HasOutpost ? tile.outpostOwner : tile.radarTowerOwner;
			Player owner = gameData.players.FirstOrDefault(p => p.id == ownerId);
			Player territory = tile.OwningPlayer();
			if (owner == null || owner.defeated || (territory != null && territory != owner)) {
				log.Information($"The installation at {tile} is destroyed");
				Remove(gameData, tile);
			}
		}
	}

	// A destroyed or reborn civilization loses them.
	public static void RemoveAllOf(GameData gameData, Player player) {
		foreach (Tile tile in gameData.map.tiles.Where(t => t.IsOutpostOf(player) || t.IsRadarTowerOf(player)).ToList()) {
			Remove(gameData, tile);
		}
	}

	public static void Remove(GameData gameData, Tile tile) {
		TerrainImprovement installation = tile.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Holdings);
		if (installation == null || (installation.key != Tile.TileOverlays.OUTPOST && installation.key != Tile.TileOverlays.RADAR_TOWER)) {
			return;
		}
		tile.overlays.Remove(installation);
		Removed(gameData, tile, installation);
	}

	// After an outpost or radar tower is gone from the square, by any means.
	public static void Removed(GameData gameData, Tile tile, TerrainImprovement installation) {
		Player outposter = installation.key == Tile.TileOverlays.OUTPOST
			? gameData.players.FirstOrDefault(p => p.id == tile.outpostOwner)
			: null;
		tile.outpostOwner = null;
		tile.radarTowerOwner = null;
		outposter?.tileKnowledge.RecomputeActiveTiles();
		foreach (Player player in gameData.players.Where(p => p.tileKnowledge.isActiveTile(tile))) {
			player.tileKnowledge.TileSeen(tile);
		}
	}
}
