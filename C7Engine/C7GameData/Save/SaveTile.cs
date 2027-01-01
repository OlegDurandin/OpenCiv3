using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Linq;

namespace C7GameData.Save {

	public class SaveTile {
		public SaveTile() { }

		public SaveTile(Tile tile) {
			id = tile.Id;
			extraInfo = tile.ExtraInfo;
			X = tile.XCoordinate;
			Y = tile.YCoordinate;
			continent = tile.continent;
			isFreshWater = tile.isFreshWater;
			baseTerrain = tile.baseTerrainType.Key;
			overlayTerrain = tile.overlayTerrainType.Key;
			if (tile.Resource != Resource.NONE) {
				resource = tile.ResourceKey;
			}
			if (tile.isBonusShield) {
				features.Add("bonusShield");
			}
			if (tile.isSnowCapped) {
				features.Add("snowCapped");
			}
			if (tile.isPineForest) {
				features.Add("pineForest");
			}
			if (tile.overlayTerrainType.isLandmark) {
				features.Add("landmark");
			}
			AddRiverFeatures(tile);

			if (tile.hasHadForestCleared) {
				features.Add("hasHadForestCleared");
			}

			overlays.AddRange(tile.overlays.GetImprovements().Select(i => i.key));
			if (tile.HasAirfield) {
				airfieldOwner = tile.airfieldOwner;
			}
			if (tile.HasBarbarianCamp()) {
				barbarianTribe = tile.barbarianTribe;
			}
			if (tile.HasColony) {
				colonyOwner = tile.colonyOwner;
			}
			if (tile.HasOutpost) {
				outpostOwner = tile.outpostOwner;
			}
			if (tile.HasRadarTower) {
				radarTowerOwner = tile.radarTowerOwner;
			}
		}

		// Avoid reflection and boxing eight flags per tile during autosave.
		internal void AddRiverFeatures(Tile tile) {
			if (tile.riverNorth) features.Add(nameof(Tile.riverNorth));
			if (tile.riverNortheast) features.Add(nameof(Tile.riverNortheast));
			if (tile.riverEast) features.Add(nameof(Tile.riverEast));
			if (tile.riverSoutheast) features.Add(nameof(Tile.riverSoutheast));
			if (tile.riverSouth) features.Add(nameof(Tile.riverSouth));
			if (tile.riverSouthwest) features.Add(nameof(Tile.riverSouthwest));
			if (tile.riverWest) features.Add(nameof(Tile.riverWest));
			if (tile.riverNorthwest) features.Add(nameof(Tile.riverNorthwest));
		}

		// TODO: if this is slow, features can be read from JSON and then hashed so the Contains check is faster
		public Tile ToTile(List<TerrainType> terrainTypes, List<Resource> resources, List<TerrainImprovement> improvements) {
			Tile tile = new Tile(id){
				ExtraInfo = extraInfo,
				XCoordinate = X,
				YCoordinate = Y,
				continent = continent,
				isFreshWater = isFreshWater,
				baseTerrainType = terrainTypes.Find(tt => tt.Key == baseTerrain),
				overlayTerrainType = terrainTypes.Find(tt => tt.Key == overlayTerrain),
				hasHadForestCleared = features.Contains("hasHadForestCleared"),
				// TODO: load working tile
				ResourceKey = resource is null ? Resource.NONE.Key : resource,
				riverNorth = features.Contains("riverNorth"),
				riverNortheast = features.Contains("riverNortheast"),
				riverEast = features.Contains("riverEast"),
				riverSoutheast = features.Contains("riverSoutheast"),
				riverSouth = features.Contains("riverSouth"),
				riverSouthwest = features.Contains("riverSouthwest"),
				riverWest = features.Contains("riverWest"),
				riverNorthwest = features.Contains("riverNorthwest"),
				isBonusShield = features.Contains("bonusShield"),
				isSnowCapped = features.Contains("snowCapped"),
				isPineForest = features.Contains("pineForest"),
				airfieldOwner = airfieldOwner,
				colonyOwner = colonyOwner,
				barbarianTribe = barbarianTribe ?? BarbarianTribes.Nameless,
				outpostOwner = outpostOwner,
				radarTowerOwner = radarTowerOwner,
			};

			if (features.Contains("landmark") && tile.overlayTerrainType?.landmark is TerrainType landmark) {
				// Open ground is its own base, a forest stands on another terrain.
				if (tile.baseTerrainType == tile.overlayTerrainType) tile.baseTerrainType = landmark;
				tile.overlayTerrainType = landmark;
			}

			tile.Resource = tile.ResourceKey == Resource.NONE.Key ? Resource.NONE : resources.Find(r => r.Key == tile.ResourceKey);
			overlays.ForEach(key => tile.overlays.Add(improvements.Find(ti => ti.key == key)));

			return tile;
		}
		public Civ3ExtraInfo extraInfo;

		public ID id;
		public int X;
		public int Y;
		public int continent;
		public bool isFreshWater;
		[JsonRequired]
		public string baseTerrain;
		public string overlayTerrain;
		public string resource;
		public List<string> features = new List<string>();
		public List<string> overlays = new List<string>();
		public ID airfieldOwner;
		public ID colonyOwner;
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? barbarianTribe;
		public ID outpostOwner;
		public ID radarTowerOwner;
	}

}
