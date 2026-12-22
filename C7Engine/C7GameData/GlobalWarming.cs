using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using static C7Engine.Translation;

namespace C7GameData;

// Global warming. What Civ3 does:
//
// - Pollution in cities and nuclear blasts warm the world (Civilopedia):
//   the triangles of all cities count, polluted squares on the ground do not
//   (warpstorm, CivFanatics 2003; alt.games.civ3 "Civ 3 Pollution
//   Reduction"). See CityPollution.
// - Warming strikes random squares across the map (Civinator, CivFanatics
//   2019). Each terrain turns into what the editor's "pollution effect" says:
//   forest and jungle die off first, then grassland becomes plains and plains
//   desert; tundra, hills and mountains are spared (Civilopedia, players). The
//   marsh's change to coast never happens in the game (Zefyrinus, 2019), so
//   no land turns into water here either.
// - It is never undone (tR1cKy, 2012).
//
// The rates are ours, as nobody measured Civ3's: each turn every blast's
// fallout warms a square one time in five, and wears off one time in fifty.
// That gives the five squares a turn, falling to three, that Redstar saw
// after some 26 cities were nuked (Apolyton 2005). Each city triangle warms a
// square one time in a hundred, as often as it pollutes one.
public static class GlobalWarming {
	public const int WarmingChancePercent = 20;
	public const int FalloutDecayPercent = 2;
	public const int CityPollutionWarmingPercent = 1;

	public static void DoTurn(GameData gameData, Random random) {
		int strikes = 0;
		int decayed = 0;
		for (int i = 0; i < gameData.nuclearFallout; i++) {
			if (random.Next(100) < WarmingChancePercent) {
				strikes++;
			}
			if (random.Next(100) < FalloutDecayPercent) {
				decayed++;
			}
		}
		gameData.nuclearFallout -= decayed;

		int cityPoints = CityPollution.WorldPoints(gameData);
		for (int i = 0; i < cityPoints; i++) {
			if (random.Next(100) < CityPollutionWarmingPercent) {
				strikes++;
			}
		}
		if (strikes == 0) {
			return;
		}

		List<Tile> candidates = gameData.map.tiles.Where(t => WarmedTerrain(gameData, t) != null).ToList();
		List<Tile> warmed = [];
		for (int i = 0; i < strikes && candidates.Count > 0; i++) {
			int pick = random.Next(candidates.Count);
			Tile tile = candidates[pick];
			candidates.RemoveAt(pick);
			Warm(gameData, tile, random);
			warmed.Add(tile);
		}
		if (warmed.Count == 0) {
			return;
		}

		new MsgTerrainChanged(warmed).send();
		foreach (Player player in gameData.players.Where(p => p.isHuman)) {
			Tile seen = warmed.FirstOrDefault(player.tileKnowledge.isTileKnown);
			if (seen != null) {
				new MsgShowTemporaryPopup(player.id, Tr("Global warming is changing the face of the land!"), seen).send();
			}
		}
	}

	// What warming would turn the square into, or null if it is spared.
	public static TerrainType WarmedTerrain(GameData gameData, Tile tile) {
		if (!tile.IsLand()) {
			return null;
		}
		string effect = tile.overlayTerrainType.pollutionEffect;
		if (effect == null) {
			return null;
		}
		if (effect == TerrainType.RevealBase) {
			return tile.baseTerrainType;
		}
		// Only bare land changes in itself; a hill or a marsh keeps its land.
		if (tile.overlayTerrainType != tile.baseTerrainType) {
			return null;
		}
		TerrainType result = gameData.terrainTypes.Find(t => t.Key == effect);
		return result == null || result.isWater() ? null : result;
	}

	public static void Warm(GameData gameData, Tile tile, Random random) {
		TerrainType warmed = WarmedTerrain(gameData, tile);
		if (warmed == null) {
			return;
		}
		if (tile.overlayTerrainType.pollutionEffect == TerrainType.RevealBase) {
			tile.ClearTerrainOverlay();
		} else {
			tile.baseTerrainType = warmed;
			tile.overlayTerrainType = warmed;
		}
		TerrainTextureFiles.RefreshTextureDetails(random, gameData.terrainTypes, tile);
	}
}
