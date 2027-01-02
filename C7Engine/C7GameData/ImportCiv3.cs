using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using Serilog;
using QueryCiv3;
using QueryCiv3.Biq;
using C7GameData.Save;
using System.Reflection;
using C7Engine;
using static C7GameData.Tile.TileOverlays;
using Util = QueryCiv3.Util;
using UnitOrder = QueryCiv3.Sav.UnitOrder;

/*
  This will read a Civ3 sav into C7 native format for immediate use or saving to native JSON save
*/

namespace C7GameData {
	public class Civ3ExtraInfo {
		public int BaseTerrainFileID;
		public int BaseTerrainImageID;
	}

	public enum TerraformKey {
		BuildRoad,
		BuildRailroad,
		BuildMine,
		BuildFortress,
		ClearDamage,
		BuildAirfield,
		BuildRadarTower,
		BuildOutpost,
		BuildBarricade,
		Irrigate,
		ClearWetlands,
		ClearForest,
		PlantForest
	}

	public class ImportCiv3 {
		private SaveGame save;
		private BiqData biq;
		private BiqData defaultBiq;
		private int roadRate;
		private SavData savData;
		// SAV references use LEAD slots. save.Players omits empty slots.
		private SavePlayer[] savPlayers;
		private PediaIcons pediaIcons;
		private readonly ID.Factory ids;
		private Dictionary<TerraformKey, ID> terraformIdByCiv3Key = [];

		private static ILogger log = Log.ForContext<ImportCiv3>();

		private ImportCiv3() {
			save = new SaveGame { RulesetRevision = SaveUpgrade.CurrentRevision };
			ids = new ID.Factory();
		}

		/// <summary>
		/// Items loaded from the BIQ and used the same way in both the SAV and BIQ should generally go here.
		/// This excludes items that can change mid-game, such as tiles (which may be chopped, roaded, etc.).
		/// </summary>
		/// <param name="theBiq">Source BIQ</param>
		/// <param name="c7Save">Destination C7 in-memory structure</param>
		private void ImportSharedBiqData() {
			roadRate = (biq.Rule ?? defaultBiq.Rule)[0].MovementAlongRoads;
			if (roadRate <= 0) roadRate = 3;
			save.TerrainImprovements = SaveTerrainImprovement.Civ3Improvements(roadRate).ToList();

			ImportTimeScale();
			ImportRaces();
			ImportCultureGroups();
			ImportTechs();
			ImportCiv3Resources();
			ImportTerraforms();
			ImportUnitPrototypes();
			ImportUnitUpgrades();
			ImportGovernments(); // Before buildings, which can require a government
			ImportBuildings();
			ImportCiv3TerrainTypes();
			ImportCiv3ExperienceLevels();
			ImportCiv3DefensiveBonuses();
			save.HealRates["friendly_field"] = 1;
			save.HealRates["neutral_field"] = 1;
			save.HealRates["hostile_field"] = 0;
			save.HealRates["city"] = 2;
			save.ScenarioSearchPath = biq?.Game[0].ScenarioSearchFolders;
			ImportBarbarianInfo();
			ImportCitizenTypes();
			ImportDifficulties();
			ImportRules();
		}

		// Conquests 0x440180. Fold the historical part of a directed
		// report into memory once. Damage, gifts and nuclear flags are
		// evaluated separately by Attitude.Points.
		private static int ImportedAttitude(QueryCiv3.Sav.LEAD_LEAD r) {
			long score = 4L * r.WarDeclarationCount + 4L * Math.Min(2, r.CancelledDeal)
				+ 8L * Math.Min(2, r.BrokenAlliance) + 2L * Math.Min(2, r.PassageAbuse)
				+ 4L * r.CaughtSpy + Math.Min(10, r.WasSneakAttacked)
				+ 2L * r.Tribute - r.Concessions + r.Refusals - Math.Min(1, r.AttitudeBonus28)
				- Math.Min(10, r.AttitudeBonus3C) + 16L * r.AttitudePenalty40
				+ r.AttitudePenalty44 + r.AttitudePenalty48;
			return (int)Math.Clamp(score, int.MinValue, int.MaxValue);
		}

		public static SaveGame ImportSav(string savePath, string defaultBicPath, Func<string, string> getPediaIconsPath, Func<string, string> getCivilopediaTextPath) {
			var data = new SavData(Util.ReadFile(savePath), Util.ReadFile(defaultBicPath));
			return ImportSav(data, getPediaIconsPath, getCivilopediaTextPath);
		}

		internal static SaveGame ImportSav(SavData data, Func<string, string> getPediaIconsPath, Func<string, string> getCivilopediaTextPath) {
			return new ImportCiv3 { savData = data }.importSav(getPediaIconsPath, getCivilopediaTextPath);
		}

		private SaveGame importSav(Func<string, string> getPediaIconsPath, Func<string, string> getCivilopediaTextPath) {
			biq = savData.Bic;
			pediaIcons = new(getPediaIconsPath(biq.Game[0].ScenarioSearchFolders));
			save.pediaIcons = pediaIcons;
			save.Codex = new Codex(getCivilopediaTextPath(biq.Game[0].ScenarioSearchFolders));
			UseEditionEncoding();
			save.TurnNumber = savData.Game.TurnNumber;
			save.Seed = savData.Wrld.WorldSeed;
			save.UseCiv3Random = true;
			if (savData.Game.PreserveRandomSeed)
				save.RandomState = unchecked((uint)savData.Game.RandomSeed);

			ImportSharedBiqData();
			ImportSavLeaders();
			ScenarioDiplomacy.Restore(save, biq, savData.Lead.Where(l => l.RaceID >= 0).Select(l => l.RaceID));
			ImportSavUnits();
			ImportSavCities();
			if (save.TurnNumber == 0) {
				foreach (var owner in save.Players.Where(p => p.initialTradeCenter != null))
					owner.openingTradeWaters = [];
			}
			save.GameDifficulty = save.Difficulties[savData.Game.DifficultyID];
			// The game setup option. The BIQ has a flag of the same name, a
			// scenario property that is off in conquests.biq even though
			// standard games have conversions on.
			save.Rules.AllowCulturalConversions = savData.Game.AllowCulturalConversions;
			ImportScienceOption(save.Rules, savData.Game);
			save.Rules.AcceleratedProduction = savData.Game.AcceleratedProduction;

			ImportSavHistory();
			ImportSavReplay();
			ImportSavVictory();

			SetMapDimensions(savData, save);
			SetWorldWrap(savData, save);

			SetBarbarianActivity(savData, save);
			SetWorldCharacteristics(savData, save);

			var holdings = SavHoldings(savData);
			var locations = (savData.Vloc ?? []).Select(v => (v.XCoordinate, v.YCoordinate)).ToHashSet();

			// Import tiles.  This is similar to, but different from the BIQ version as tile contents may have changed in-game.
			int i = 0;
			foreach (QueryCiv3.Sav.TILE civ3Tile in savData.Tile) {
				// TODO: Civ3ExtraInfo can be removed when migrating to rendering via tilemap
				Civ3ExtraInfo extra = new Civ3ExtraInfo
				{
					BaseTerrainFileID = civ3Tile.TextureFile,
					BaseTerrainImageID = civ3Tile.TextureLocation,
				};

				(int X, int Y) = GetMapCoordinates(i, savData.Wrld.Width);
				SaveTile tile = new SaveTile{
					id = ids.CreateID("tile"),
					extraInfo = extra,
					X = X,
					Y = Y,
					continent = civ3Tile.Continent,
					isFreshWater = save.TerrainTypes[civ3Tile.BaseTerrain].isWater()
						&& (uint)civ3Tile.Continent < (savData.Cont?.Length ?? 0)
						&& GameMap.IsFreshwaterSize(savData.Cont[civ3Tile.Continent].TileCount),
					baseTerrain = save.TerrainTypes[civ3Tile.BaseTerrain].Key,
					overlayTerrain = save.TerrainTypes[civ3Tile.OverlayTerrain].Key,
				};
				string holding = AddHolding(tile, holdings, civ3Tile.Fortress, civ3Tile.Barricade, savPlayers);
				bool victoryLocation = locations.Contains((X, Y));
				if (victoryLocation) tile.overlays.Add(VICTORY_LOCATION);
				if (civ3Tile.BarbarianCamp) {
					tile.overlays.Add(BARBARIAN_CAMP);
					tile.barbarianTribe = Tribe(civ3Tile.BarbarianTribe);
				}
				if (civ3Tile.GoodyHut) {
					tile.overlays.Add(GOODY_HUT);
				}
				if (civ3Tile.HasRuins) {
					tile.overlays.Add(RUINS);
				}
				if (civ3Tile.Pollution) {
					tile.overlays.Add(POLLUTION);
				}
				if (civ3Tile.Craters) {
					tile.overlays.Add(CRATERS);
				}
				if (civ3Tile.BonusShield) {
					tile.features.Add("bonusShield");
				}
				if (civ3Tile.SnowCapped) {
					tile.features.Add("snowCapped");
				}
				if (civ3Tile.PineForest) {
					tile.features.Add("pineForest");
				}
				if (civ3Tile.IsLandmark) {
					tile.features.Add("landmark");
				}
				if (civ3Tile.RiverNorth) {
					tile.features.Add("riverNorth");
				}
				if (civ3Tile.RiverNortheast) {
					tile.features.Add("riverNortheast");
				}
				if (civ3Tile.RiverEast) {
					tile.features.Add("riverEast");
				}
				if (civ3Tile.RiverSoutheast) {
					tile.features.Add("riverSoutheast");
				}
				if (civ3Tile.RiverSouth) {
					tile.features.Add("riverSouth");
				}
				if (civ3Tile.RiverSouthwest) {
					tile.features.Add("riverSouthwest");
				}
				if (civ3Tile.RiverWest) {
					tile.features.Add("riverWest");
				}
				if (civ3Tile.RiverNorthwest) {
					tile.features.Add("riverNorthwest");
				}
				if (civ3Tile.Road) {
					tile.overlays.Add(ROAD);
				}
				if (civ3Tile.Railroad) {
					tile.overlays.Add(RAILROAD);
				}
				if (civ3Tile.Mine) {
					tile.overlays.Add(MINE);
				}
				if (civ3Tile.Irrigation) {
					tile.overlays.Add(IRRIGATION);
				}
				if (civ3Tile.ResourceID != -1) {
					tile.resource = save.Resources[civ3Tile.ResourceID].Key;
				}
				save.Map.tiles.Add(tile);
				for (int playerIndex = 0; playerIndex < savPlayers.Length; playerIndex++) {
					if (savPlayers[playerIndex] is SavePlayer player && civ3Tile.ExploredBy[playerIndex]) {
						player.tileKnowledge.Add(new TileLocation(X, Y));
						if (player.openingTradeWaters != null && civ3Tile.VisibleTo[playerIndex]
								&& save.TerrainTypes[civ3Tile.BaseTerrain].isWater())
							player.openingTradeWaters.Add(new TileLocation(X, Y));

						var knownImprovements = new List<string>();
						if (civ3Tile.OverlayKnowledge[playerIndex, 0]) knownImprovements.Add(ROAD);
						if (civ3Tile.OverlayKnowledge[playerIndex, 1]) knownImprovements.Add(RAILROAD);
						if (civ3Tile.OverlayKnowledge[playerIndex, 2]) knownImprovements.Add(MINE);
						if (civ3Tile.OverlayKnowledge[playerIndex, 3]) knownImprovements.Add(IRRIGATION);
						if (civ3Tile.OverlayKnowledge[playerIndex, 4] && holding != BARRICADE) knownImprovements.Add(FORTRESS);
						// Only the basic fortress has its own remembered bit.
						if (holding != null && holding != FORTRESS) knownImprovements.Add(holding);
						if (victoryLocation) knownImprovements.Add(VICTORY_LOCATION);
						if (civ3Tile.OverlayKnowledge[playerIndex, 5]) knownImprovements.Add(GOODY_HUT);
						if (civ3Tile.OverlayKnowledge[playerIndex, 6]) knownImprovements.Add(POLLUTION);
						if (civ3Tile.OverlayKnowledge[playerIndex, 7]) knownImprovements.Add(BARBARIAN_CAMP);

						player.knownTerrainImprovements.Add(tile.id.ToString(), knownImprovements);
					}
				}
				i++;
			}

			// make barbarians unpickable
			save.Players.Where(p => p.isBarbarian).ToList().ForEach(p => p.canBePicked = false);

			return save;
		}

		private void ImportSavHistory() {
			// QueryCiv3 stores parallel arrays in record order. A turn number
			// need not be a zero-based index into those arrays.
			for (int i = 0; i < savData.HistTurn.Length; i++) {
				var civs = savData.TurnCiv[i];
				for (int idx = 0; idx < civs.Length; idx++) {
					string key = SavPlayer(civs[idx], "HIST").id.ToString();
					if (!save.History.TryGetValue(key, out var records))
						save.History[key] = records = [];
					records.Add(new HistTurnRecord {
						Date = savData.HistTurn[i].Date,
						Power = savData.TurnPower[i][idx],
						Score = savData.TurnScore[i][idx],
						Culture = savData.TurnCulture[i][idx],
						VP = savData.TurnVP[i]?[idx] ?? 0
					});
				}
			}
		}

		// Civ3 keeps the replay of a game in its save.
		private void ImportSavReplay() {
			if (savData.Rplt == null) return;
			for (int i = 0; i < savData.Rplt.Length; i++) {
				int turn = savData.Rplt[i].TurnNumber;
				Dictionary<ID, List<(int, int)>> borders = [];
				for (int j = 0; j < savData.RpltRple[i].Length; j++) {
					var entry = savData.RpltRple[i][j];
					ID player = entry.Player > 0 && entry.Player < savPlayers.Length ? savPlayers[entry.Player]?.id : null;
					ReplayKind? kind = entry.EventType switch {
						1 => ReplayKind.CityFounded, 4 => ReplayKind.CityTaken, 5 => ReplayKind.WonderBuilt,
						6 => ReplayKind.Borders, 14 => ReplayKind.GoldenAge, _ => null
					};
					if (kind == ReplayKind.Borders) {
						// Squares given up by everyone belong to no known player.
						ID key = player ?? Replay.Nobody;
						if (!borders.TryGetValue(key, out var squares)) borders[key] = squares = [];
						squares.Add((entry.XLocation, entry.YLocation));
					} else if (kind != null && player != null) {
						save.Replay.Add(new ReplayEvent {
							Turn = turn, Kind = kind.Value, Player = player, Name = Util.Civ3Encoding.GetString(savData.RpltRpleDescription[i][j]),
							X = entry.XLocation, Y = entry.YLocation,
						});
					}
				}
				foreach (var (player, squares) in borders) {
					save.Replay.Add(Replay.BorderEvent(turn, player, squares));
				}
			}
		}

		private SavePlayer SavPlayer(int slot, string section) {
			if ((uint)slot >= savPlayers.Length || savPlayers[slot] == null)
				throw new System.IO.InvalidDataException($"Section {section}: unknown LEAD slot {slot}.");
			return savPlayers[slot];
		}

		/**
		 * defaultBiqPath is used in case some sections (map, rules, player data) are not
		 * present.
		 */
		public static SaveGame ImportBiq(string biqPath, string defaultBiqPath, Func<string, string> getPediaIconsPath, Func<string, string> getCivilopediaTextPath, bool allowWorldGeneration = false) {
			ImportCiv3 importer = new ImportCiv3();
			return importer.importBiq(biqPath, defaultBiqPath, getPediaIconsPath, getCivilopediaTextPath, allowWorldGeneration);
		}

		private SaveGame importBiq(string biqPath, string defaultBiqPath, Func<string, string> getPediaIconsPath, Func<string, string> getCivilopediaTextPath, bool allowWorldGeneration) {
			if (System.IO.Path.GetExtension(biqPath).ToUpperInvariant() is ".BIC" or ".BIX")
				throw new UnsupportedEditionException();
			biq = BiqData.LoadFile(biqPath);
			bool generate = biq.Wmap is not { Length: > 0 };
			if (generate && !allowWorldGeneration)
				throw new System.IO.InvalidDataException("This BIQ contains rules without a playable map (missing WMAP).");
			defaultBiq = BiqData.LoadFile(defaultBiqPath);
			pediaIcons = new(getPediaIconsPath(biq.Game[0].ScenarioSearchFolders));
			save.pediaIcons = pediaIcons;
			save.Codex = new Codex(getCivilopediaTextPath(biq.Game[0].ScenarioSearchFolders));
			UseEditionEncoding();
			save.Seed = generate ? -1 : biq.Wmap[0].MapSeed;

			ImportSharedBiqData();
			if (generate) {
				save.WorldSizes = (biq.Wsiz ?? defaultBiq.Wsiz).Select(ToWorldSize).ToList();
				if (save.WorldSizes.Count == 0)
					throw new System.IO.InvalidDataException("No BIQ world sizes available.");
				save.WorldSizes[save.WorldSizes.Count / 2].isDefault = true;
				var options = biq.Game[0];
				// Rules-only files commonly leave all individual victory bits
				// clear and request the defaults instead.
				ImportBiqVictory();
				if (options.DefaultVictoryConditions == 1) {
					save.VictoryConditions.AllowConquestVictory = true;
					save.VictoryConditions.AllowDominationVictory = true;
					save.VictoryConditions.AllowDiplomaticVictory = true;
					save.VictoryConditions.AllowSpaceRaceVictory = true;
					save.VictoryConditions.AllowCulturalVictory = true;
					save.VictoryConditions.AllowWonderVictory = true;
				}
				save.Rules.AcceleratedProduction = options.AcceleratedProduction;
				if (options.DefaultGameRules == 1) {
					save.VictoryConditions.PreserveRandomSeed = true;
					save.Rules.AllowCulturalConversions = true;
				}
				return save;
			}
			ResolveScenarioOwners(biq, save.Civilizations.Count);
			save.Rules.AcceleratedProduction = biq.Game[0].AcceleratedProduction;
			ImportBicLeaders();
			ImportBicUnits();
			ImportBicCities();
			ImportEmbassies();
			ScenarioDiplomacy.Restore(save, biq, Enumerable.Range(0, save.Players.Count));
			ImportBiqVictory();

			SetMapDimensions(biq, save);
			SetWorldWrap(biq, save);
			SetWorldCharacteristics(biq, save);
			if (biq.Wchr is { Length: > 0 } && Enum.IsDefined((BarbarianActivity)biq.Wchr[0].ActualBarbarianActivity))
				save.BarbarianInfo.barbarianActivity = (BarbarianActivity)biq.Wchr[0].ActualBarbarianActivity;

			var holdings = BiqHoldings(biq);
			// Import tiles
			int i = 0;
			foreach (QueryCiv3.Biq.TILE civ3Tile in biq.Tile) {
				(int X, int Y) = GetMapCoordinates(i, biq.Wmap[0].Width);
				Civ3ExtraInfo extra = new Civ3ExtraInfo
				{
					BaseTerrainFileID = civ3Tile.TextureFile,
					BaseTerrainImageID = civ3Tile.TextureLocation,
				};
				SaveTile tile = new SaveTile{
					id = ids.CreateID("tile"),
					extraInfo = extra,
					X = X,
					Y = Y,
					continent = civ3Tile.Continent,
					isFreshWater = save.TerrainTypes[civ3Tile.BaseTerrain].isWater()
						&& (uint)civ3Tile.Continent < (biq.Cont?.Length ?? 0)
						&& GameMap.IsFreshwaterSize(biq.Cont[civ3Tile.Continent].NumberOfTiles),
					baseTerrain = save.TerrainTypes[civ3Tile.BaseTerrain].Key,
					overlayTerrain = save.TerrainTypes[civ3Tile.OverlayTerrain].Key,
				};
				AddHolding(tile, holdings, civ3Tile.Fortress, civ3Tile.Barricade, save.Players);
				if (civ3Tile.Road) {
					tile.overlays.Add(ROAD);
				}
				if (civ3Tile.Railroad) {
					tile.overlays.Add(RAILROAD);
				}
				if (civ3Tile.Mine) {
					tile.overlays.Add(MINE);
				}
				if (civ3Tile.Irrigation) {
					tile.overlays.Add(IRRIGATION);
				}
				if (civ3Tile.BarbarianCamp) {
					tile.overlays.Add(BARBARIAN_CAMP);
					tile.barbarianTribe = Tribe(civ3Tile.BarbarianTribe);
				}
				if (civ3Tile.GoodyHut) {
					tile.overlays.Add(GOODY_HUT);
				}
				if (civ3Tile.Ruin > 0) {
					tile.overlays.Add(RUINS);
				}
				if (civ3Tile.Pollution) {
					tile.overlays.Add(POLLUTION);
				}
				if (civ3Tile.Craters) {
					tile.overlays.Add(CRATERS);
				}
				if (civ3Tile.VictoryPointLocation == 0) {
					tile.overlays.Add(VICTORY_LOCATION);
				}
				if (civ3Tile.BonusGrassland) {
					tile.features.Add("bonusShield");
				}
				if (civ3Tile.SnowCappedMountain) {
					tile.features.Add("snowCapped");
				}
				if (civ3Tile.PineForest) {
					tile.features.Add("pineForest");
				}
				if (civ3Tile.IsLandmark) {
					tile.features.Add("landmark");
				}
				if (civ3Tile.RiverNorth) {
					tile.features.Add("riverNorth");
				}
				if (civ3Tile.RiverConnectionNortheast) {
					tile.features.Add("riverNortheast");
				}
				if (civ3Tile.RiverEast) {
					tile.features.Add("riverEast");
				}
				if (civ3Tile.RiverConnectionSoutheast) {
					tile.features.Add("riverSoutheast");
				}
				if (civ3Tile.RiverSouth) {
					tile.features.Add("riverSouth");
				}
				if (civ3Tile.RiverConnectionSouthwest) {
					tile.features.Add("riverSouthwest");
				}
				if (civ3Tile.RiverWest) {
					tile.features.Add("riverWest");
				}
				if (civ3Tile.RiverConnectionNorthwest) {
					tile.features.Add("riverNorthwest");
				}
				if (civ3Tile.Resource != -1) {
					tile.resource = save.Resources[civ3Tile.Resource].Key;
				}

				// Some tiles are known ahead of time, like all of europe in age of
				// discovery. Other scenarios set the entire map to be visible.
				//
				// Add those tiles ahead of time.
				if (civ3Tile.FogOfWar != 0 || biq.Game[0].MapVisible == 1) {
					var knownImprovements = new List<string>(tile.overlays);
					for (int playerIndex = 0; playerIndex < save.Players.Count; playerIndex++) {
						SavePlayer player = save.Players[playerIndex];
						player.tileKnowledge.Add(new TileLocation(X, Y));
						player.knownTerrainImprovements.Add(tile.id.ToString(), knownImprovements);
					}
				}

				save.Map.tiles.Add(tile);
				if (civ3Tile.BarbarianCamp) ManCamp(X, Y, tile.barbarianTribe);
				i++;
			}

			// The rest of the fog of war is done unit by unit; each unit can see their
			// own tile and the neighbor tiles.
			//
			// This will eventually need to handle hills and other tiles that can see
			// further.
			Dictionary<ID, SavePlayer> playerLookup = new();
			foreach (SavePlayer player in save.Players) {
				playerLookup[player.id] = player;
			}

			foreach (SaveUnit unit in save.Units) {
				SavePlayer player = playerLookup[unit.owner];
				player.tileKnowledge.Add(unit.currentLocation);
				foreach (TileDirection direction in TileDirectionExtensions.All) {
					player.tileKnowledge.Add(Tile.NeighborCoordinate(unit.currentLocation, direction));
				}
			}
			foreach (SaveCity city in save.Cities) {
				SavePlayer player = playerLookup[city.owner];
				player.tileKnowledge.Add(city.location);
				foreach (TileDirection direction in TileDirectionExtensions.All) {
					player.tileKnowledge.Add(Tile.NeighborCoordinate(city.location, direction));
				}
			}

			// Remove any unplayable Players, except Barbarians,
			// ex. Mongols in `4 Middle Ages.biq` scenario.
			// We only need to do this in the .biq files, not the .sav,
			// because .sav files already contain just the playable Players + Barbarians.
			// It's easier to do it like this, otherwise we need to manipulate the biq arrays,
			// to check for playable players, offset array indexes by the difference, etc,
			// as we are parsing the file, which is 10 times the hassle compared to this approach
			save.Players = save.Players.Where(p => p.isBarbarian || p.isIncludedInGame).ToList();

			// make barbarians unpickable
			save.Players.Where(p => p.isBarbarian).ToList().ForEach(p => p.canBePicked = false);

			return save;
		}

		// In SAVs each type of owned installation has its own section. The
		// owner need not be the owner of the surrounding territory.
		private static Dictionary<(int, int), (string key, int owner)> SavHoldings(SavData data) {
			var result = new Dictionary<(int, int), (string, int)>();
			foreach (var c in data.Clny ?? []) result[(c.XCoordinate, c.YCoordinate)] = (COLONY, c.PlayerID);
			foreach (var a in data.Aibs ?? []) result[(a.XCoordinate, a.YCoordinate)] = (AIRFIELD, a.PlayerID);
			foreach (var r in data.Radt ?? []) result[(r.XCoordinate, r.YCoordinate)] = (RADAR_TOWER, r.PlayerID);
			foreach (var o in data.Outp ?? []) result[(o.XCoordinate, o.YCoordinate)] = (OUTPOST, o.PlayerID);
			return result;
		}

		// OwnerType 3 refers to a zero-based LEAD slot, not a RACE index.
		// Normalize the private scenario copy before assigning starting units,
		// buildings or kings. Leave barbarian tribe numbers and direct IDs alone.
		internal static void ResolveScenarioOwners(BiqData scenario, int civCount) {
			void Resolve(ref int type, ref int owner) {
				if (type != 3) return;
				if (scenario.Lead == null || owner < 0 || owner >= scenario.Lead.Length)
					throw new System.IO.InvalidDataException($"Section LEAD: invalid player slot {owner}.");
				int civ = scenario.Lead[owner].Civ;
				if (civ <= 0 || civ >= civCount)
					throw new System.IO.InvalidDataException($"Section LEAD: player slot {owner} has no fixed civilization ({civ}).");
				owner = civ;
				type = 2;
			}

			foreach (ref var city in scenario.City.AsSpan())
				Resolve(ref city.OwnerType, ref city.Owner);
			foreach (ref var unit in scenario.Unit.AsSpan())
				Resolve(ref unit.OwnerType, ref unit.Owner);
			foreach (ref var start in scenario.Sloc.AsSpan())
				Resolve(ref start.OwnerType, ref start.Owner);
		}

		// BIQs store all four kinds in CLNY. Resolve player slots to civs
		// before excluded scenario players are removed.
		private static Dictionary<(int, int), (string key, int owner)> BiqHoldings(BiqData data) {
			var result = new Dictionary<(int, int), (string, int)>();
			foreach (var item in data.Clny ?? []) {
				int owner = item.OwnerType switch {
					1 => 0,
					2 => item.Owner,
					3 when data.Lead != null && item.Owner >= 0 && item.Owner < data.Lead.Length => data.Lead[item.Owner].Civ,
					_ => -1,
				};
				string key = item.ImprovementType switch {
					0 => COLONY, 1 => AIRFIELD, 2 => RADAR_TOWER, 3 => OUTPOST, _ => null
				};
				if (key != null) result[(item.X, item.Y)] = (key, owner);
			}
			return result;
		}

		internal static string AddHolding(SaveTile tile, Dictionary<(int, int), (string key, int owner)> holdings,
				bool fortress, bool barricade, IReadOnlyList<SavePlayer> players) {
			string key = barricade ? BARRICADE : fortress ? FORTRESS : null;
			if (holdings.TryGetValue((tile.X, tile.Y), out var item)) {
				key = item.key;
				ID owner = item.owner >= 0 && item.owner < players.Count && players[item.owner]?.isIncludedInGame == true
					? players[item.owner].id : null;
				switch (key) {
					case COLONY: tile.colonyOwner = owner; break;
					case AIRFIELD: tile.airfieldOwner = owner; break;
					case RADAR_TOWER: tile.radarTowerOwner = owner; break;
					case OUTPOST: tile.outpostOwner = owner; break;
				}
			}
			if (key != null) tile.overlays.Add(key);
			return key;
		}

		static (int, int) GetMapCoordinates(int tileIndex, int mapWidth) {
			int Y = tileIndex / (mapWidth / 2);
			int X = tileIndex % (mapWidth / 2) * 2 + (Y % 2);
			return (X, Y);
		}

		private void ImportTimeScale() {
			save.TimeOptions = new TimeOptions() {
				baseUnit = (TimeUnit)biq.Game[0].BaseTimeUnit,
				startYear = biq.Game[0].StartYear,
				startMonth = biq.Game[0].StartMonth,
				startWeek = biq.Game[0].StartWeek,
				turnLimit = biq.Game[0].TurnTimeLimit,
				negativeLabel = "BC",
				positiveLabel = "AD",
			};

			save.TimeOptions.timeScale = new int[2, 8];

			for (int i = 0; i < 7; ++i) {
				var turns = biq.Game[0].TimescaleNumberOfTurns[i];
				var units = biq.Game[0].TurnNumberOfTimeUnits[i];
				save.TimeOptions.timeScale[0, i] = turns;
				save.TimeOptions.timeScale[1, i] = units;
			}

			// Add some extra padding at the end to allow continuing playing 1 turn at a time.
			// CivIII allows dates from -10000 to 10000, so 50000 is enough to cover for that,
			// and for our custom scenarios from now on, this value is easily editable in the json
			save.TimeOptions.timeScale[0, 7] = 50000;
			save.TimeOptions.timeScale[1, 7] = 1;

		}

		// A scenario's victory conditions, from its scenario properties. They
		// are the scenario's own: Civ3 gives no choice of them when one starts.
		private void ImportBiqVictory() {
			QueryCiv3.Biq.GAME game = biq.Game[0];

			save.VictoryConditions = new VictoryConditions {
				AllowDominationVictory = game.DominationVictory,
				AllowSpaceRaceVictory = game.SpaceRaceVictory,
				AllowDiplomaticVictory = game.DiplomaticVictory,
				AllowConquestVictory = game.ConquestVictory,
				AllowCulturalVictory = game.CulturalVictory,
				AllowWonderVictory = game.WonderVictory,
				CityElimination = game.CityElimination,
				Regicide = game.Regicide,
				MassRegicide = game.MassRegicide,
				VictoryLocations = game.VictoryLocations,
				CaptureTheFlag = game.CaptureTheFlag,
				ReverseCaptureTheFlag = game.ReverseCaptureTheFlag,
				// "Coalition" rather than "Individual" on the Locked Alliances page.
				CoalitionVictory = game.AllianceVictoryType == 1,
				RespawnAI = game.RespawnAiPlayers,
				CulturallyLinkedStart = game.CulturallyLinkedStart,
				PreserveRandomSeed = game.PreserveRandomSeed,
			};
		}

		// The BIQ and SAV text is in the code page of the Civ3 edition, as is
		// its Civilopedia: Russian text read as Western would be gibberish.
		private void UseEditionEncoding() {
			Util.Civ3Encoding = save.Codex.Encoding ?? Util.Windows1252;
		}

		private void ImportSavVictory() {
			var game = savData.Game;

			save.VictoryConditions = new VictoryConditions {
				AllowDominationVictory = game.DominationVictory,
				AllowSpaceRaceVictory = game.SpaceRaceVictory,
				AllowDiplomaticVictory = game.DiplomaticVictory,
				AllowConquestVictory = game.ConquestVictory,
				AllowCulturalVictory = game.CulturalVictory,

				AllowWonderVictory = game.WonderVictory,

				CityElimination = game.CityElimination,
				Regicide = game.Regicide,
				MassRegicide = game.MassRegicide,
				VictoryLocations = game.VictoryLocations,
				CaptureTheFlag = game.CaptureTheFlag, // 'Capture the Unit', 'Capture the Princess'
				ReverseCaptureTheFlag = game.ReverseCaptureTheFlag,
				CoalitionVictory = biq.Game[0].AllianceVictoryType == 1,
				RespawnAI = game.RespawnAiPlayers,
				CulturallyLinkedStart = game.CulturallyLinkedStart,
				PreserveRandomSeed = game.PreserveRandomSeed,
			};

			ImportGameResult(save, game, savData.Lead);
		}

		internal static void ImportGameResult(SaveGame target, QueryCiv3.Sav.GAME game, QueryCiv3.Sav.LEAD[] leaders) {
			// Returning to play after retirement can leave a score leader in
			// Winner while the result is reset to -1.
			if (game.VictoryType < 0) return;
			target.GameOver = true;
			target.Civ3VictoryType = game.VictoryType;
			if (game.Winner < 0) return;
			// ImportSavLeaders skips empty slots. The winner is a LEAD id, not a race or a compact index.
			int index = 0;
			foreach (var leader in leaders) {
				if (leader.RaceID == -1) continue;
				if (leader.PlayerID == game.Winner && index < target.Players.Count) {
					target.Winner = target.Players[index];
					return;
				}
				index++;
			}
			Log.Warning("Unknown Civ3 winner LEAD id {Winner}", game.Winner);

		}

		private void ImportCiv3Resources() {
			GOOD[] Good = biq?.Good ?? defaultBiq.Good;
			foreach (GOOD good in Good) {
				Resource resource = new Resource {
					Key = good.Name,
					Name = good.Name,
					Icon = good.Icon,
					FoodBonus = good.FoodBonus,
					ShieldsBonus = good.ShieldsBonus,
					CommerceBonus = good.CommerceBonus,
					AppearanceRatio = good.AppearanceRatio,
					DisappearanceRatio = good.DisappearanceProbability,
					CivilopediaEntry = good.CivilopediaEntry,
					Category = good.Type switch {
						0 => ResourceCategory.BONUS,
						1 => ResourceCategory.LUXURY,
						2 => ResourceCategory.STRATEGIC,
						_ => ResourceCategory.NONE,
					}
				};
				if (resource.Category == ResourceCategory.NONE) {
					log.Warning("WARNING!  Unknown resource category for " + good);
				}
				if (good.Prerequisite > -1) {
					resource.Prerequisite = save.Techs[good.Prerequisite].id;
				}

				save.Resources.Add(resource);
			}
		}

		private void ImportCultureGroups() {
			BiqData theBiq = biq.Race is null ? defaultBiq : biq;
			HashSet<CultureGroup> cultureGroups = new HashSet<CultureGroup>();
			HashSet<int> cultureGroupsIndexes = new HashSet<int>();
			int i = 0;
			foreach (RACE race in theBiq.Race) {
				if (cultureGroupsIndexes.Add(race.CultureGroup)) {
					var cg = new CultureGroup() {
						index = race.CultureGroup,
						name = GetCultureGroupIdentifier(race.CultureGroup),
					};
					cultureGroups.Add(cg);
				}
			}
			save.CultureGroups = cultureGroups.OrderBy(c => c.index).ToHashSet();
		}

		private static HashSet<Civilization.BuildKind> BuildOften(RACE race) {
			HashSet<Civilization.BuildKind> result = [];
			if (race.OffensiveLandUnitsOften) result.Add(Civilization.BuildKind.OffensiveLandUnits);
			if (race.DefensiveLandUnitsOften) result.Add(Civilization.BuildKind.DefensiveLandUnits);
			if (race.ArtilleryLandUnitsOften) result.Add(Civilization.BuildKind.Artillery);
			if (race.SettlersOften) result.Add(Civilization.BuildKind.Settlers);
			if (race.WorkersOften) result.Add(Civilization.BuildKind.Workers);
			if (race.NavalUnitsOften) result.Add(Civilization.BuildKind.NavalUnits);
			if (race.AirUnitsOften) result.Add(Civilization.BuildKind.AirUnits);
			if (race.GrowthOften) result.Add(Civilization.BuildKind.Growth);
			if (race.ProductionOften) result.Add(Civilization.BuildKind.Production);
			if (race.HappinessOften) result.Add(Civilization.BuildKind.Happiness);
			if (race.ScienceOften) result.Add(Civilization.BuildKind.Science);
			if (race.WealthOften) result.Add(Civilization.BuildKind.Wealth);
			if (race.TradeOften) result.Add(Civilization.BuildKind.Trade);
			if (race.ExploreOften) result.Add(Civilization.BuildKind.Exploration);
			return result;
		}

		private static HashSet<Civilization.BuildKind> BuildNever(RACE race) {
			HashSet<Civilization.BuildKind> result = [];
			if (race.OffensiveLandUnitsNever) result.Add(Civilization.BuildKind.OffensiveLandUnits);
			if (race.DefensiveLandUnitsNever) result.Add(Civilization.BuildKind.DefensiveLandUnits);
			if (race.ArtilleryLandUnitsNever) result.Add(Civilization.BuildKind.Artillery);
			if (race.SettlersNever) result.Add(Civilization.BuildKind.Settlers);
			if (race.WorkersNever) result.Add(Civilization.BuildKind.Workers);
			if (race.NavalUnitsNever) result.Add(Civilization.BuildKind.NavalUnits);
			if (race.AirUnitsNever) result.Add(Civilization.BuildKind.AirUnits);
			if (race.GrowthNever) result.Add(Civilization.BuildKind.Growth);
			if (race.ProductionNever) result.Add(Civilization.BuildKind.Production);
			if (race.HappinessNever) result.Add(Civilization.BuildKind.Happiness);
			if (race.ScienceNever) result.Add(Civilization.BuildKind.Science);
			if (race.WealthNever) result.Add(Civilization.BuildKind.Wealth);
			if (race.TradeNever) result.Add(Civilization.BuildKind.Trade);
			if (race.ExploreNever) result.Add(Civilization.BuildKind.Exploration);
			return result;
		}

		private int[][] FlavorPreferences(int flavors) {
			var rows = biq.Flav ?? defaultBiq?.Flav;
			if (flavors == 0 || rows == null) return null;
			var columns = Enumerable.Range(0, Math.Min(7, rows.Length)).Where(i => (flavors & (1 << i)) != 0).ToArray();
			return rows.Select(row => columns.Select(i => row.FlavorRelationship[i]).ToArray()).ToArray();
		}

		private void ImportRaces() {
			BiqData theBiq = biq.Race is null ? defaultBiq : biq;
			int i = 0;
			foreach (RACE race in theBiq.Race) {
				Civilization civ = new Civilization{
					name = race.Name,
					flavorPreferences = FlavorPreferences(race.Flavors),
					civilopediaEntry = race.CivilopediaEntry,
					noun = race.Noun,
					adjective = race.Adjective,
					leader = race.LeaderName,
					leaderTitle = string.IsNullOrWhiteSpace(race.LeaderTitle) ? null : race.LeaderTitle.Trim(),
					leaderGender = race.LeaderGender == 0 ? Gender.Male : Gender.Female,
					primaryColorIndex = race.DefaultColor,
					secondaryColorIndex = race.UniqueColor,
					isBarbarian = i == 0 ? true : false,
					aggression = Math.Clamp(race.AggressionLevel, -2, 2),
					favoriteGovernment = GovernmentName(race.FavoriteGovernment),
					kingUnit = race.UnitTypeForKing >= 0 && race.UnitTypeForKing < theBiq.Prto.Length ? theBiq.Prto[race.UnitTypeForKing].Name : null,
					shunnedGovernment = GovernmentName(race.ShunnedGovernment),
					cultureOften = race.CultureOften,
					cultureNever = race.CultureNever,
					buildOften = BuildOften(race),
					buildNever = BuildNever(race),
					noWonders = race.NoWonders,
					noSmallWonders = race.NoSmallWonders,
				};
				foreach (RACE_City city in theBiq.RaceCityName[i]) {
					civ.cityNames.Add(city.Name);
				}
				foreach (RACE_LeaderName greatLeader in theBiq.RaceGreatLeaderName[i]) {
					if (!string.IsNullOrWhiteSpace(greatLeader.Name)) {
						civ.greatLeaderNames.Add(greatLeader.Name.Trim());
					}
				}
				foreach (RACE_LeaderName scientist in theBiq.RaceScientificLeaderName[i]) {
					if (!string.IsNullOrWhiteSpace(scientist.Name)) {
						civ.scientificLeaderNames.Add(scientist.Name.Trim());
					}
				}
				civ.traits = LoadCivTraits(race).ToHashSet();
				civ.cultureGroupKey = GetCultureGroupIdentifier(race.CultureGroup);

				// Look up the image for non-barbarian civs.
				string artName = pediaIcons.GetLeaderArtName(race.CivilopediaEntry);
				if (artName != null) {
					civ.leaderArtFile = artName;
				}
				if (!civ.isBarbarian && theBiq.RaceEra != null) {
					civ.leaderFlics = Enumerable.Range(0, theBiq.RaceEra.GetLength(1))
						.Select(era => theBiq.RaceEra[i, era].ForwardFilename).ToArray();
				}

				save.Civilizations.Add(civ);
				i++;
			}
		}

		// The name of the government with the given index in the BIQ, or null
		// for -1 ("none") and other indexes out of range.
		private string GovernmentName(int index) {
			BiqData theBiq = biq.Govt is null ? defaultBiq : biq;
			if (theBiq.Govt is null || index < 0 || index >= theBiq.Govt.Length) {
				return null;
			}
			return theBiq.Govt[index].Name;
		}

		private static string GetCultureGroupIdentifier(int cultureGroupIndex) {
			if (cultureGroupIndex == -1) return "None"; // Barbarians
			if (cultureGroupIndex == 0) return "American";
			if (cultureGroupIndex == 1) return "European";
			if (cultureGroupIndex == 2) return "Mediterranean";
			if (cultureGroupIndex == 3) return "Mid East";
			if (cultureGroupIndex == 4) return "Asian";
			log.Error($"The culture group index {cultureGroupIndex} is invalid. Defaulting to `American`.");
			return "American";
		}

		private static IEnumerable<Civilization.Trait> LoadCivTraits(RACE race) {
			return new[] {
				(race.Militaristic, Civilization.Trait.Militaristic),
				(race.Commercial, Civilization.Trait.Commercial),
				(race.Expansionist, Civilization.Trait.Expansionist),
				(race.Scientific, Civilization.Trait.Scientific),
				(race.Religious, Civilization.Trait.Religious),
				(race.Industrious, Civilization.Trait.Industrious),
				(race.Agricultural, Civilization.Trait.Agricultural),
				(race.Seafaring, Civilization.Trait.Seafaring),
			}
			.Where(t => t.Item1)
			.Select(t => t.Item2);
		}

		private void ImportBicLeaders() {
			BiqData theBiq = biq.Race is null ? defaultBiq : biq;

			Government defaultGovernment = save.Governments.Find(g => g.defaultType) ?? save.Governments[0];

			// Make a player for each civ. The barbarians are always civ 0.
			for (int i = 0; i < save.Civilizations.Count; ++i) {
				Civilization civ = save.Civilizations[i];

				// GameCiv[0] does not contain the barbarians,
				// but we want to include them in the gameplay
				bool isIncluded = theBiq.GameCiv[0].Contains(i) || civ.isBarbarian;

				save.Players.Add(MakeSavePlayerFromCiv(civ,
									   isHuman: false,
									   era: "",
									   isIncluded));

				// Set a government for players not associated with LEAD.
				// Usually, this applies only to barbarians, but in some scenarios
				// it may also include civilizations that exist in the game files
				// but are not actually part of the gameplay.
				save.Players.Last().governmentId = defaultGovernment.id;
				if (!civ.isBarbarian)
					StartingTechs.Give(save.Players.Last(), civ.startingTechs, save.Techs, civ.traits.Contains(Civilization.Trait.Scientific));
			}

			// Now fill in the rest of the data using the leader struct.
			bool foundHuman = false;
			int leadIndex = 0;
			foreach (LEAD lead in theBiq.Lead) {
				SavePlayer player = save.Players[lead.Civ];

				player.canBePicked = lead.HumanPlayer == 1;

				// Give the correct amount of starting gold.
				player.gold = lead.StartCash;

				// The game starts out with 50% on the science slider and 0% on
				// the luxury slider.
				player.scienceRate = 5;
				player.taxRate = 5;
				player.luxuryRate = 0;

				player.governmentId = save.Governments[lead.Government].id;

				player.skipFirstTurn = lead.SkipFirstTurn == 1;

				Civilization leadCiv = save.Civilizations[lead.Civ];
				StartingTechs.Give(player, OwnStartingTechs(theBiq, lead.Civ), save.Techs,
					leadCiv.traits.Contains(Civilization.Trait.Scientific), lead.InitialEra);

				// Mark the first human playable civ as the human player.
				if (lead.HumanPlayer == 1 && !foundHuman) {
					player.human = true;
					foundHuman = true;
				}

				// Team color in scenarios
				player.primaryColorIndex = lead.Color;

				++leadIndex;
			}
		}

		// The scenario's list replaces the civilization's own technologies when the
		// leader uses custom data (Civ3Conquests.exe 0x568310).
		private IEnumerable<ID> OwnStartingTechs(BiqData theBiq, int civ) {
			int lead = theBiq.Lead == null ? -1 : Array.FindIndex(theBiq.Lead, l => l.Civ == civ);
			if (lead < 0 || theBiq.Lead[lead].CustomCivData == 0)
				return save.Civilizations[civ].startingTechs;
			// Past the end of the list is a future technology, -1 is an empty entry.
			return (theBiq.LeadTech?[lead] ?? []).Where(t => t >= 0 && t < save.Techs.Count).Select(t => save.Techs[t].id);
		}

		// The SAV header stores an absolute end turn. End zero denotes a
		// standing agreement, whereas a treaty signed on turn zero can expire.
		internal static (int start, int duration) SavDealTerm(int end, int standardDuration) {
			if (end <= 0) return (0, 0);
			int duration = Math.Min(end, Math.Max(0, standardDuration));
			return (end - duration, duration);
		}

		internal static void RestoreSpaceshipParts(SaveGame game, SavePlayer player, short[] counts) {
			if (counts == null)
				return;
			foreach (SaveBuilding building in game.Buildings) {
				if (building.spaceshipPart is not int index || index < 0 || index >= counts.Length)
					continue;
				int built = Math.Min((int)counts[index], SpaceRace.Required(game.Rules, index));
				if (built > 0)
					player.spaceshipParts.AddRange(Enumerable.Repeat(building.name, built));
			}
		}

		private void ImportSavLeaders() {
			BiqData theBiq = biq.Eras is null ? defaultBiq : biq;
			savPlayers = new SavePlayer[savData.Lead.Length];
			// The single-player client controls the first occupied human slot.
			// Some multiplayer saves mark more than one participant as human.
			var occupied = Enumerable.Range(1, savData.Lead.Length - 1).Where(i => savData.Lead[i].RaceID >= 0);
			int humanSlot = occupied.FirstOrDefault(i => savData.Game.HumanPlayers[i], occupied.FirstOrDefault());
			// Per-leader arrays use the original slot, even after an empty LEAD.
			for (int slot = 0; slot < savData.Lead.Length; slot++) {
				var leader = savData.Lead[slot];
				if (leader.RaceID == -1) {
					continue;
				}
				Civilization civ = save.Civilizations[leader.RaceID];
				SavePlayer player = MakeSavePlayerFromCiv(civ,
										  isHuman: slot == humanSlot,
										  era: theBiq.Eras[leader.Era].CivilopediaEntry,
                                          // by default if the player is in the .sav file, well, it's included in the game
                                          // in contrast to a .biq file where it can have a player/civ that is not included in the final gameplay
                                          true);

				// Record what the player is currently researching.
				player.futureTechs = Math.Max(0, leader.FutureTechsKnown);
				// Anything past the end of the list is a future technology.
				if (leader.Researching >= save.Techs.Count) {
					player.currentlyResearchedTech = Rules.FutureTechId;
				} else if (leader.Researching > -1) {
					player.currentlyResearchedTech = save.Techs[leader.Researching].id;
				}

				// Record any techs that this player knows.
				for (int k = 0; k < savData.KnownTechFlags.Length; ++k) {
					if (savData.KnownTechFlags[k][slot]) {
						player.knownTechs.Add(save.Techs[k].id);
					}
				}
				// Technologies of later eras come when the player enters them.
				player.laterStartingTechs = OwnStartingTechs(biq, leader.RaceID).Where(id => !player.knownTechs.Contains(id)
					&& EraUtils.GetEraIndex(save.Techs.Find(t => t.id == id).EraCivilopediaName) > leader.Era).ToList();

				// Populate player's research queue
				for (int t = 0; t < savData.LeadTechQueue[slot].Length; ++t) {
					int techItem = savData.LeadTechQueue[slot][t];
					player.researchQueue.Add(techItem < save.Techs.Count ? save.Techs[techItem].id : Rules.FutureTechId);
				}

				player.gold = leader.Gold;
				player.beakers = leader.Beakers;
				player.turnsResearched = leader.TurnsResearched;
				if (!player.human && (uint)leader.Difficulty < save.Difficulties.Count)
					player.corruptionDifficultyIndex = leader.Difficulty;
				player.scienceRate = leader.ScienceRate;
				player.luxuryRate = leader.LuxuryRate;
				player.taxRate = leader.TaxRate;
				player.governmentId = save.Governments[leader.Government].id;
				player.hasVictoriousArmy = leader.HasVictoriousArmy;
				player.victoryPoints = leader.VictoryPoints;
				player.hasRespawned = leader.HasRespawned;
				player.inAnarchyUntilTurn = save.TurnNumber + leader.AnarchyTurnsLeft;
				player.goldenAgeEnds = leader.GoldenAgeEndTurn;
				player.primaryColorIndex = leader.Color;

				// Regicide and elimination can end a player's game even with
				// surviving units. RemainingPlayers is indexed by the LEAD slot.
				player.defeated = !player.isBarbarian && !savData.Game.RemainingPlayers[slot];

				player.mobilized = leader.Mobilization == 1;
				RestoreSpaceshipParts(save, player, savData.LeadSpaceshipParts[slot]);
				savPlayers[slot] = player;
				save.Players.Add(player);
			}

			// Now that we know all the players, fill in details about their
			// relationship to each other.
			for (int i = 0; i < savPlayers.Length; i++) {
				if (savPlayers[i] == null) continue;
				var leader = savData.Lead[i];
				List<int> contacts = leader.GetContact();
				List<int> refuseContactForTurns = leader.GetRefuseContactForTurns();
				for (int j = 0; j < contacts.Count; ++j) {
					if (contacts[j] > 0 && savPlayers[j] != null) {
						QueryCiv3.Sav.LEAD_LEAD relationship = savData.ReputationRelationship[i][j];
						var relations = leader.RelationsWith(j);
						var tribute = leader.TributeWith(j);
						// LEAD[i][j] records what j did to i. Breaking an
						// alliance can also cancel the deal. Count the same
						// report only once, even if both fields are set.
						var offender = savPlayers[j];
						if (relationship.CancelledDeal > 0) {
							offender.dealsBroken++;
							offender.brokenDealPartners.Add(savPlayers[i].id);
							offender.lastWordBrokenTurn = save.TurnNumber;
						}
						if (relationship.PassageAbuse > 0)
							offender.abusedRightOfPassage = true;
						if (relationship.ICBM > 0 || relationship.ICBMOther > 0)
							offender.usedNuclearWeapons = true;
						savPlayers[i].playerRelationships.Add(savPlayers[j].id.ToString(), new PlayerRelationship() {
							hasEmbassy = relations.embassy,
							hasSpy = relations.spy,
							plantSpyFailed = leader.FailedToPlantSpyWith(j),
							spiesCaught = Math.Max(0, relationship.CaughtSpy),
							warWearinessPoints = relations.warWeariness,
							warDeclarationCount = relationship.WarDeclarationCount,
							attitudeMemory = ImportedAttitude(relationship),
							tributeCredit = Math.Max(0, tribute.credit),
							initiativeDelay = Math.Max(0, tribute.delay),
							warDamage = Math.Max(0, relationship.WarDamage),
							warGrievance = Math.Max(0, relationship.WarGrievance),
							wasSneakAttacked = relationship.WasSneakAttacked > 0,
							nukedUs = relationship.ICBM > 0,
							giftGold = Math.Max(0, relationship.Gift),
							passageAbuseCount = Math.Max(0, relationship.PassageAbuse),
							brokenAllianceCount = Math.Max(0, relationship.BrokenAlliance),
							refuseContactUntilTurn =
								refuseContactForTurns[j] > 0 ?
									(int)Math.Min(int.MaxValue, (long)save.TurnNumber + refuseContactForTurns[j]) : -1,
						});
					}
				}
			}

			// Multi-Turn deals

			#region Multi-turn-deal-binary-documentation
			// Each player's diplomatic relationship with another player is represented as two arrays in a row.
			// Well, most of the time, more details on this are further down.
			// If the diplomacy array is empty, that either means the players are at war, or one/both the players are not in the game.
			// The data we get from a .SAV file, have all the (potential) diplomatic relationships between all 32 players.
			// So Player 1 has an array of relationships for players 0-31,
			// but also Player 31 has an array 0-31, even if they are not in the game.

			// As stated before, each relationship is represented by 2 arrays in a row.
			// So for example if Player1 is at peace with Player2, there will be 2 arrays inside the diplomacy array of both players
			// and because peace is the basis for any diplomatic agreement, these arrays are always 0 and 1.

			// Here are some more visual representations of the arrays, so it's easier to understand what's happening
			// Example Peace between Player1 and Player2
			//
			// Player1 LEAD_LEAD_Diplomacy[2] <- size of the diplomacy array is 2,
			// so it's safe to say only 1 deal is currently active,
			// and from what we know, it should always be peace

			// This should be the same for Player2's diplomacy array
			//
			// [0] =
			//   Data1 = 1          <-- "Gives" peace to Player2
			//   Data2 = 0          <-- This deal will end at turn 0 (still active, never at war)
			//   EntryType = -1
			// [1] =
			//   Data1 = 0          <-- Peace (DealSubtype)
			//   Data2 = 0
			//   EntryType = 0      <-- Diplomatic Agreement (DealType)

			// Notice that there is no reference to the other player, we know it's Player1 & Player2
			// because we are specifically looking at Player1's relationship with Player2.
			// Stating the obvious here, just making sure it's clear what kind of data is (and is not) present in these arrays.

			// Array #0
			// Array #0 holds information like, who gives (1) and who receives (0) (Data1),
			// number of remaining turns (Data2); All players in a normal game start at peace, so that value is 0.
			// If at some point in the future they go at war, and then make peace, this value will hold the turn the peace deal ends.
			// A value of future turn means a deal is active and will end at that turn in the future.
			// A value of current/past turn means the deal is still active, even beyond the usual 20 turns.
			// This is true for all other deals, but usually a Gold per Turn deal doesn't go beyond the 20 turns, it automatically resets,
			// but a right of passage deal for example sometimes doesn't.

			// Array #1
			// Array #1 holds the type of deal (DealType enum), so EntryType 0 means a diplomatic agreement, 1 is a military alliance, etc...
			// Data1 holds what I named, subtype (DealSubType enum). So if it's a diplomatic agreement and Data1 is 0, it means Peace, 1 is a Mutual Protection Pact, and so on.
			// In a resource per turn deal Data1 will hold the index of the resource being traded (e.x. 0 is Horses, 12 is Spices, etc)
			// In a military alliance deal Data1 will hold the index of the 3rd player, the player the alliance is against (same for trade embargo)
			// Data2 is used when for example there is a resource per turn deal, it holds the index of the resource being traded (e.x. 0 is Horses, 12 is Spices, etc)
			// In the case of a gold per turn deal, Data2 holds the gpt amount.
			// But there is a caveat here. In some cases, and I am not entirely sure when, but it seems to happen when there are multiple deals that happened on the same turn,
			// the second array (of the nth deal, not the 1st) is not present. So the information for when the deal ends for example, is taken from the previous deal in the diplomacy array.
			// That is why in the implementation below the dealStart is outside the main diplomacy for-loop check, it keeps a state for that type of situation.
			// Another instance of a deal missing parts, is for example, when Player1 gives Player2 5 gpt.
			// In the Player1's diplomacy info (the one giving), there will be two arrays as described above.
			// But in the Player2's info (the one receiving), the second array that holds what type of deal and how much gold is being traded can be missing.

			// Example Right of passage (current turn 25)
			// This should be the same for Player2's diplomacy array
			// Player1 LEAD_LEAD_Diplomacy[4]
			// Peace as said is mandatory for any diplomatic agreement
			// ---------------------- First Deal -------------------------------
			// [0] =
			//   Data1 = 1       <- "Gives" peace to Player2
			//   Data2 = 0       <- This deal will end at turn 0 (still active, never at war)
			//   EntryType = -1
			// [1] =
			//   Data1 = 0       <- Peace (DealSubtype)
			//   Data2 = 0
			//   EntryType = 0   <- Diplomatic Agreement (DealType)
			// ---------------------- Second Deal -------------------------------
			// [2] =
			//   Data1 = 1       <- "Gives" ROP to Player2
			//   Data2 = 40       <- This deal will end at turn 40 (it's been active for 5 turns)
			//   EntryType = -1
			// [3] =
			//   Data1 = 2       <- Right-of-passage (DealSubtype)
			//   Data2 = 0
			//   EntryType = 0   <- Diplomatic Agreement (DealType)


			// Example Trade luxury (current turn 25)
			// Player1 LEAD_LEAD_Diplomacy[4]
			// Peace as said is mandatory for any diplomatic agreement
			// ---------------------- First Deal -------------------------------
			// Peace placeholder, so I am not cluttering the screen, it's the same as above
			// ---------------------- Second Deal -------------------------------
			// [2] =
			//   Data1 = 1       <- "Gives" Spices to Player2
			//   Data2 = 40       <- This deal will end at turn 40 (it's been active for 5 turns)
			//   EntryType = -1
			// [3] =
			//   Data1 = 12      <- Luxury per turn (Spices)
			//   Data2 = 0
			//   EntryType = 6   <- Luxury (DealType)


			// Example Gold per turn with missing array for receiving player (current turn 25)
			// Player1 LEAD_LEAD_Diplomacy[4]
			// ---------------------- First Deal -------------------------------
			// Peace
			// ---------------------- Second Deal -------------------------------
			// [2] =
			//   Data1 = 1       <- "Gives" 3 gpt to Player2
			//   Data2 = 40       <- This deal will end at turn 40 (it's been active for 5 turns)
			//   EntryType = -1
			// [3] =
			//   Data1 = 0
			//   Data2 = 3       <- Gold per turn amount
			//   EntryType = 7   <- Gold (DealType)

			// in contrast, Player2's diplomacy array might look like this

			// Player2 LEAD_LEAD_Diplomacy[3] <-- 3 instead of 4!
			// ---------------------- First Deal -------------------------------
			// Peace
			// ---------------------- Second Deal -------------------------------
			// [2] =
			//   Data1 = 0       <- "Receives" 3 gpt from Player1
			//   Data2 = 40       <- This deal will end at turn 40 (it's been active for 5 turns)
			//   EntryType = -1
			// ---------------------- End ------------------------------
			//
			// Notice how Player2 is basically unaware that they receive 3 gpt from Player1,
			// they only know that they are receiving something up to turn 40
			#endregion

			for (int i = 1; i < savPlayers.Length; i++) {
				if (savPlayers[i] == null) continue;
				var leader = savData.Lead[i];
				int defaultDealDuration = save.Rules.DefaultDealDuration;
				List<int> contacts = leader.GetContact();
				for (int j = 1; j < contacts.Count; ++j) {
					if (contacts[j] > 0 && savPlayers[j] != null) {
						QueryCiv3.Sav.LEAD_LEAD_Diplomacy[] diplomacy = savData.LeadLeadDiplomacy[i, j];
						// a civ doesn't have any diplomatic relationships with itself, or with another civ they are at war with
						if (i == j || diplomacy.Length == 0) continue;

						int header = -1;
						for (int d = 0; d < diplomacy.Length; ++d) {
							// A single header can cover several clauses, e.g. four resources.
							// An inbound header may have no clauses at all.
							if (diplomacy[d].EntryType == -1) header = d;
							if (header < 0) continue;
							DealType deadType = DealType.None;
							DealSubType dealSubType = DealSubType.None;
							DealDetails dealDetails = DealDetails.None;
							int goldPerTurn = 0;
							int resourceIndex = -1;
							string resourcePerTurn = null;
							ID againstPlayer = null;
							if (diplomacy[d].EntryType == -1) {
								// I am pretty sure that is what these values represent, take it with a grain of salt.
								// We assign these manually anyway in each deal
								// but still could come handy at some point to know what they are.
								if (diplomacy[d].Data1 == 0) {
									dealDetails = DealDetails.Inbound;
								} else if (diplomacy[d].Data1 == 1) {
									dealDetails = DealDetails.Outbound;
								}
							}

							if (d + 1 <= diplomacy.Length - 1) {
								deadType = (DealType)diplomacy[d + 1].EntryType;
								if (deadType == DealType.DiplomaticAgreement) {
									if (diplomacy[d + 1].Data1 == 0) {
										dealSubType = DealSubType.Peace;
									} else if (diplomacy[d + 1].Data1 == 1) {
										dealSubType = DealSubType.MutualProtectionPact;
									} else if (diplomacy[d + 1].Data1 == 2) {
										dealSubType = DealSubType.RightOfPassage;
									}

									dealDetails = DealDetails.Exchange;
								} else if (deadType == DealType.Alliance) {
									dealSubType = DealSubType.MilitaryAlliance;
									againstPlayer = SavPlayer(diplomacy[d + 1].Data1, "LEAD").id;
									dealDetails = DealDetails.Exchange;
								} else if (deadType == DealType.Embargo) {
									dealSubType = DealSubType.TradeEmbargo;
									againstPlayer = SavPlayer(diplomacy[d + 1].Data1, "LEAD").id;
									dealDetails = DealDetails.Exchange;
								}
								  // These types of deals are only present in full on the civ that gives the gold/resources/luxuries
								  else if (deadType == DealType.Gold) {
									dealSubType = DealSubType.GoldPerTurn;
									goldPerTurn = diplomacy[d + 1].Data2;
									dealDetails = DealDetails.Outbound;
								} else if (deadType == DealType.Luxury) {
									dealSubType = DealSubType.LuxuryPerTurn;
									resourceIndex = diplomacy[d + 1].Data1;
									resourcePerTurn = save.Resources[resourceIndex].Key;
									dealDetails = DealDetails.Outbound;
								} else if (deadType == DealType.Resource) {
									dealSubType = DealSubType.ResourcePerTurn;
									resourceIndex = diplomacy[d + 1].Data1;
									resourcePerTurn = save.Resources[resourceIndex].Key;
									dealDetails = DealDetails.Outbound;
								} else {
									continue;
								}

								var (dealStart, duration) = SavDealTerm(diplomacy[header].Data2, defaultDealDuration);

								if (dealSubType != DealSubType.None
									&& savPlayers[i].playerRelationships.TryGetValue(savPlayers[j].id.ToString(), out PlayerRelationship pr)) {
									MultiTurnDeal mtd = new MultiTurnDeal(deadType, dealSubType, dealDetails, goldPerTurn, resourcePerTurn, duration, dealStart, againstPlayer);
									pr.multiTurnDeals.Add(mtd);
								}

								// Add inbound info to other player because that info is not exactly present in the binary
								if (dealDetails == DealDetails.Outbound
									&& dealSubType != DealSubType.None
									&& savPlayers[j].playerRelationships.TryGetValue(savPlayers[i].id.ToString(), out PlayerRelationship prOther)) {
									MultiTurnDeal mtd = new MultiTurnDeal(deadType, dealSubType, DealDetails.Inbound, goldPerTurn, resourcePerTurn, duration, dealStart, againstPlayer);
									prOther.multiTurnDeals.Add(mtd);
								}
							}
						}
					}
				}
			}

			foreach (SavePlayer savePlayer in save.Players) {
				log.Information($"- - - - - - - - - - - - - - - - - - {savePlayer.civilization} - - - - - - - - - - - - - - - - - - ");
				foreach (KeyValuePair<string, PlayerRelationship> pr in savePlayer.playerRelationships) {
					if (pr.Value.multiTurnDeals.Count == 0) {
						log.Information($"{savePlayer} is at war with {save.Players.First(c => c.id.ToString() == pr.Key)}");
						continue;
					}
					foreach (MultiTurnDeal mtd in pr.Value.multiTurnDeals) {
						string against = mtd.dealSubType == DealSubType.MilitaryAlliance || mtd.dealSubType == DealSubType.TradeEmbargo ? $"(against: {save.Players.First(p => p.id == mtd.againstPlayer)})" : "";
						string gpt = mtd.dealSubType == DealSubType.GoldPerTurn? $"({mtd.goldPerTurn} gold per turn)" : "";
						string rpt = mtd.dealSubType == DealSubType.LuxuryPerTurn || mtd.dealSubType == DealSubType.ResourcePerTurn ? $"({mtd.resourcePerTurn} per turn)" : "";
						log.Information($"{savePlayer} " +
										$"has {mtd.dealSubType} " +
										$"with {save.Players.First(c => c.id.ToString() == pr.Key)} " +
										$"for another {mtd.TurnsRemaining(save.TurnNumber)} turns {mtd.turnStartDeal}-{mtd.turnEndDeal}" +
										$" {against} {gpt} {rpt} {mtd.dealDetails}");
					}
				}
			}
		}

		private SavePlayer MakeSavePlayerFromCiv(Civilization civ, bool isHuman, string era, bool isIncludedInGame = true) {
			return new SavePlayer {
				id = ids.CreateID("player"),
				primaryColorIndex = civ.primaryColorIndex,
				secondaryColorIndex = civ.secondaryColorIndex,
				human = isHuman,
				civilization = civ.name,
				isIncludedInGame = isIncludedInGame,
				// Never let barbarians play before a real player.
				hasPlayedCurrentTurn = civ.isBarbarian,
				isBarbarian = civ.isBarbarian,
				eraCivilopediaName = era,
			};
		}

		private void ImportEmbassies() {
			BiqData theBiq = biq.Race is null ? defaultBiq : biq;

			List<SavePlayer> playerWithEmbassies = new List<SavePlayer>();

			for (int i = 0; i < theBiq.Lead.Length; ++i) {
				var lead = theBiq.Lead[i];
				if (lead.StartEmbassies == 1) {
					var player = save.Players[lead.Civ];
					if (!player.isBarbarian)
						playerWithEmbassies.Add(player);
				}
			}

			// In scenarios where there isn't any actual information about player relationships,
			// the entry point of these relationships seems to be the embassies.
			// Players that start with embassies, are aware of each other.
			// Information about players at war, is given in alliances data.
			foreach (var playerWithEmbassy in playerWithEmbassies) {
				foreach (var other in playerWithEmbassies.Except(new List<SavePlayer> { playerWithEmbassy })) {
					var pr = new PlayerRelationship() {
						hasEmbassy = true,
						warDeclarationCount = 0,
						warDeclarationWithRoPActiveCount = 0,
						wasSneakAttacked = false,
						refuseContactUntilTurn = -1,
					};
					playerWithEmbassy.playerRelationships.Add(other.id.ToString(), pr);

					// simple peace deal, that could be removed if in a locked war (see ScenarioDiplomacy.Restore)
					pr.multiTurnDeals.Add(MultiTurnDeal.DEFAULT_PEACE);
				}
			}
		}

		// GAME records the option chosen for this particular campaign, which
		// can differ from the default embedded in its scenario.
		internal static void ImportScienceOption(Rules rules, in QueryCiv3.Sav.GAME game) =>
			rules.AllowScientificLeaders = game.AllowScientificLeaders;

		internal static void ImportCombatHistory(SaveUnit target, in QueryCiv3.Sav.UNIT unit) {
			target.wonWithoutPromotion = unit.WonWithoutPromotion;
			target.hasAttackedThisTurn = unit.AttackedThisTurn;
			target.hasProducedLeader = unit.GeneratedLeader;
			target.hasUsedDefensiveBombard = unit.UsedDefensiveBombard;
		}

		internal static void ImportMovement(SaveUnit target, in PRTO prototype, int used, int roadRate) {
			// A final step into expensive terrain can cost more than the
			// remaining allowance. Keep the full cost for variable-speed units.
			float spent = Math.Max(0, used) / (float)roadRate;
			target.movePointsRemaining = Math.Max(0, prototype.Movement - spent);
			if (prototype.Type == PRTO.TYPE_SEA || prototype.Army)
				target.civ3MovementSpent = spent;
		}

		// Civ3 unit IDs start at zero. Resolve a transport only after all
		// imported units have IDs, since passengers may precede their carrier.
		internal static void RestoreCarrier(SaveUnit passenger, int carrierId, Dictionary<int, ID> ids) {
			if (carrierId >= 0 && ids.TryGetValue(carrierId, out var carrier) && carrier != passenger.id)
				passenger.loadedOnUnitId = carrier;
		}

		internal static void ImportUnitOrder(SaveUnit target, in QueryCiv3.Sav.UNIT unit) {
			target.action = unit.Sentry ? (unit.SentryEnemyOnly ? "sentryEnemyOnly" : "sentry")
				: unit.Fortified ? "fortified" : unit.Order == UnitOrder.Intercept ? "airSuperiority" : "";
			// Conquests exhausts a successful interceptor's movement.
			target.hasInterceptedThisTurn = target.action == "airSuperiority" && target.movePointsRemaining <= 0;
			if (target.action != "" || unit.LoadedOnUnitId >= 0) return;

			// A route can have an active construction job even at its endpoint.
			// Ordinary Go To ends on arrival, regardless of the unit's abilities.
			bool route = unit.Order is UnitOrder.RoadTo or UnitOrder.RailroadTo;
			if (route || unit.Order == UnitOrder.GoTo) {
				if (unit.GoToX < 0 || unit.GoToY < 0 || (!route && (unit.WorkerJob >= 0
						|| (unit.GoToX, unit.GoToY) == (unit.X, unit.Y)))) return;
				target.automationTarget = new TileLocation(unit.GoToX, unit.GoToY);
			}
			target.automation = unit.Order switch {
				UnitOrder.GoTo => MapUnit.AutomationMode.GoTo,
				UnitOrder.RoadTo => MapUnit.AutomationMode.RoadTo,
				UnitOrder.RailroadTo => MapUnit.AutomationMode.RailroadTo,
				UnitOrder.Explore => MapUnit.AutomationMode.Explore,
				UnitOrder.CleanPollution => MapUnit.AutomationMode.PollutionCleanup,
				_ when unit.IsAutomated => MapUnit.AutomationMode.Worker,
				_ => MapUnit.AutomationMode.None
			};
			target.isAutomated = target.automation != MapUnit.AutomationMode.None;
		}

		private void ImportSavUnits() {
			var shadowIdMap = new Dictionary<int, ID>();
			var passengers = new List<(SaveUnit unit, int carrierId)>();

			foreach (QueryCiv3.Sav.UNIT unit in savData.Unit) {
				SavePlayer player = SavPlayer(unit.OwnerID, "UNIT");
				if ((uint)unit.UnitType >= savData.Bic.Prto.Length || (uint)unit.ExperienceLevel >= save.ExperienceLevels.Count
						|| (uint)unit.Nationality >= save.Civilizations.Count)
					throw new System.IO.InvalidDataException($"UNIT {unit.ID}: invalid PRTO {unit.UnitType}, EXPR {unit.ExperienceLevel} or RACE {unit.Nationality}.");
				if (unit.WorkerJob != -1 && (uint)unit.WorkerJob >= save.TerraForms.Count)
					throw new System.IO.InvalidDataException($"UNIT {unit.ID}: invalid TFRM job {unit.WorkerJob}.");
				PRTO prototype = savData.Bic.Prto[unit.UnitType];
				ExperienceLevel experience = save.ExperienceLevels[unit.ExperienceLevel];
				SaveUnit saveUnit = new SaveUnit{
					id = ids.CreateID(prototype.Name),
					name = String.IsNullOrEmpty(unit.Name) ? prototype.Name : unit.Name,
					nationality = save.Civilizations[unit.Nationality].name,
					owner = player.id,
					prototype = prototype.Name,
					currentLocation = new TileLocation(unit.X, unit.Y),
					previousLocation = new TileLocation(unit.PreviousX, unit.PreviousY),
					experience = experience.key,
					hitPointsRemaining = experience.baseHitPoints,
					WorkerProgressTowardsJob = unit.WorkerProgressTowardsJob,
					WorkerJob = (unit.WorkerJob==-1) ? null: save.TerraForms[unit.WorkerJob].Id,
				};
				ImportCombatHistory(saveUnit, unit);
				if (unit.OwnerID == 0) saveUnit.barbarianTribe = Tribe(unit.BarbTribe);
				saveUnit.hitPointsRemaining += prototype.HPBonus - unit.Damage;
				ImportMovement(saveUnit, prototype, unit.MovementUsed, roadRate);
				ImportUnitOrder(saveUnit, unit);

				shadowIdMap[unit.ID] = saveUnit.id;
				if (unit.LoadedOnUnitId >= 0)
					passengers.Add((saveUnit, unit.LoadedOnUnitId));

				save.Units.Add(saveUnit);
			}

			foreach (var (unit, carrierId) in passengers)
				RestoreCarrier(unit, carrierId, shadowIdMap);
		}

		private static int Tribe(int tribe) => tribe is >= 0 and < BarbarianTribes.Nameless ? tribe : BarbarianTribes.Nameless;

		// When a scenario starts, each camp on its map gets two basic units
		// besides those the author placed (Civ3Conquests.exe 0x5d2110).
		private void ManCamp(int x, int y, int? tribe) {
			SavePlayer barbarians = save.Players[0];
			SaveUnitPrototype basic = save.UnitPrototypes.Find(p => p.name == save.BarbarianInfo.basicBarbarianUnit);
			ExperienceLevel level = save.ExperienceLevels.Find(e => e.baseHitPoints == save.BarbarianInfo.maxHitpoints);
			if (basic == null || level == null) return;
			for (int i = 0; i < 2; i++) {
				save.Units.Add(new SaveUnit {
					id = ids.CreateID(basic.name),
					name = basic.name,
					nationality = barbarians.civilization,
					owner = barbarians.id,
					prototype = basic.name,
					currentLocation = new TileLocation(x, y),
					previousLocation = new TileLocation(x, y),
					experience = level.key,
					hitPointsRemaining = level.baseHitPoints + basic.hpBonus,
					movePointsRemaining = basic.movement,
					barbarianTribe = tribe,
				});
			}
		}

		private void ImportBicUnits() {
			BiqData theBiq = biq.Unit is null ? defaultBiq : biq;

			var createUnitAtLocation = (SavePlayer player, string unitName, int unitType, string experienceLevel, int hitPoints, int x, int y) => {
				PRTO prototype = theBiq.Prto[unitType];
				SaveUnit saveUnit = new SaveUnit{
					id = ids.CreateID(prototype.Name),
					name = String.IsNullOrEmpty(unitName) ? prototype.Name : unitName,
                    /* TODO: scenarios seem to not support slave units by default,
                       meaning there is no Nationality field in the Biq UNIT data structure,
                       we might want to do something different in the future (somehow) */
                    nationality = player.civilization,
					owner = player.id,
					prototype = prototype.Name,
					currentLocation = new TileLocation(x, y),
					previousLocation = new TileLocation(x, y),
					experience = experienceLevel,
					hitPointsRemaining = hitPoints + prototype.HPBonus,
				};
				ImportMovement(saveUnit, prototype, 0, roadRate);
				return saveUnit;
			};

			foreach (UNIT unit in theBiq.Unit) {
				// Only barbarians can have an owner index larger than 31,
				// as it denotes the tribe index rather that the player index.
				// That is why we exclude barbarians (ownerType == 1) from this.
				if (unit.Owner >= save.Players.Count && unit.OwnerType != 1) {
					log.Warning($"Unit has owner with index {unit.Owner}, but there are only {save.Players.Count} players");
					continue;
				}

				// The owner index is into the list of civs, and we have a 1:1
				// mapping of players and civs.
				// The exception to this are barbarian units (unit.OwnerType == 1),
				// where the owner points to the tribe (city name in other civs), rather than the player/civ
				int owner = unit.OwnerType == 1 ? 0 : unit.Owner;
				SavePlayer player = save.Players[owner];
				ExperienceLevel experience = save.ExperienceLevels[unit.ExperienceLevel];
				SaveUnit placed = createUnitAtLocation(player, unit.Name, unit.UnitType, experience.key, experience.baseHitPoints, unit.X, unit.Y);
				if (unit.OwnerType == 1) placed.barbarianTribe = Tribe(unit.Owner);
				save.Units.Add(placed);
			}

			foreach (SLOC starting_location in theBiq.Sloc) {
				// Skip barbarians
				if (starting_location.OwnerType <= 1) {
					continue;
				}

				// The owner index is into the list of civs, and we have a 1:1
				// mapping of players and civs.
				SavePlayer player = save.Players[starting_location.Owner];
				// The start units are regulars: the default level, by its key,
				// since the name is in the language of the edition.
				ExperienceLevel regular = save.ExperienceLevels.Find(l => l.key == save.DefaultExperienceLevel);
				foreach (int type in StartUnitTypes(theBiq, starting_location.Owner)) {
					save.Units.Add(createUnitAtLocation(player, theBiq.Prto[type].Name, type, regular.key, regular.baseHitPoints, starting_location.X, starting_location.Y));
				}
			}

			PlaceKings(theBiq, createUnitAtLocation);
		}

		// "Auto Place King Units (Scenario Properties): When selected, this
		// option allows the placement of King Units on the scenario map." A
		// regicide scenario such as Sengoku places none of its own, so each
		// civilization gets its king, or kings under mass regicide, in its
		// capital, or else on its starting location. Without regicide we
		// place none (our choice: kings only matter in those modes), nor for
		// a civilization the scenario already gave one.
		private void PlaceKings(BiqData theBiq, Func<SavePlayer, string, int, string, int, int, int, SaveUnit> createUnitAtLocation) {
			if (biq.Game == null || biq.Game.Length == 0 || biq.Game[0].AutoPlaceKings != 1) {
				return;
			}
			GAME game = biq.Game[0];
			int kings = Regicide.StartingKings(new VictoryConditions { Regicide = game.Regicide, MassRegicide = game.MassRegicide }, save.Rules);
			RACE[] races = (biq.Race ?? defaultBiq.Race);
			ExperienceLevel regular = save.ExperienceLevels.Find(l => l.key == save.DefaultExperienceLevel);
			for (int civ = 1; kings > 0 && civ < save.Players.Count && civ < races.Length; civ++) {
				int kingType = races[civ].UnitTypeForKing;
				if (kingType < 0 || kingType >= theBiq.Prto.Length) {
					continue;
				}
				SavePlayer player = save.Players[civ];
				string king = theBiq.Prto[kingType].Name;
				if (save.Units.Any(u => u.owner == player.id && u.prototype == king)) {
					continue;
				}
				(int x, int y)? home = KingsHome(civ);
				if (home is not (int x, int y)) {
					continue;
				}
				for (int i = 0; i < kings; i++) {
					save.Units.Add(createUnitAtLocation(player, king, kingType, regular.key, regular.baseHitPoints, x, y));
				}
			}
		}

		// Where a civilization's kings go: its capital, any city of its, its
		// starting location or any unit of its, in that order.
		private (int, int)? KingsHome(int civ) {
			if (biq.City != null) {
				int capital = CapitalOf(biq.City, civ);
				if (capital >= 0) {
					return (biq.City[capital].X, biq.City[capital].Y);
				}
			}
			if (biq.Sloc != null) {
				foreach (SLOC sloc in biq.Sloc.Where(s => s.OwnerType > 1 && s.Owner == civ)) {
					return (sloc.X, sloc.Y);
				}
			}
			if (biq.Unit != null) {
				foreach (UNIT unit in biq.Unit.Where(u => u.OwnerType > 1 && u.Owner == civ)) {
					return (unit.X, unit.Y);
				}
			}
			return null;
		}

		// The units a civilization starts with on its starting location. The
		// editor help (Starting Units, Player Properties): with Custom Player
		// Data the player's own list "overrides the units specified in the
		// Default Start Unit 1 and Default Start Unit 2 settings", even when
		// it is empty (Napoleonic Europe, whose civs start with cities).
		private static List<int> StartUnitTypes(BiqData theBiq, int civ) {
			List<int> types = new();
			int leadIndex = theBiq.Lead == null ? -1 : Array.FindIndex(theBiq.Lead, l => l.Civ == civ);
			if (leadIndex >= 0 && theBiq.Lead[leadIndex].CustomCivData == 1 && theBiq.LeadPrto?[leadIndex] != null) {
				foreach (LEAD_Unit units in theBiq.LeadPrto[leadIndex]) {
					if (units.UnitType >= 0 && units.UnitType < theBiq.Prto.Length) {
						types.AddRange(Enumerable.Repeat(units.UnitType, units.NumberOfStartUnits));
					}
				}
				return types;
			}
			RULE rule = theBiq.Rule[0];
			if (rule.StartUnitType1 >= 0) {
				types.Add(rule.StartUnitType1);
			}
			if (rule.StartUnitType2 >= 0) {
				types.Add(rule.StartUnitType2);
			}
			return types;
		}

		private void ImportSavCities() {
			Dictionary<int, SaveCity> citiesBySlot = [];
			for (int i = 0; i < savData.City.Length; ++i) {
				QueryCiv3.Sav.CITY city = savData.City[i];
				SavePlayer owner = SavPlayer(city.Owner, "CITY");

				SaveCity saveCity = new SaveCity{
					id = ids.CreateID("city"),
					owner = owner.id,
					location = new TileLocation(city.X, city.Y),
					capital = city.ID == savData.Lead[city.Owner].CapitalCity,
					foundedTurn = FoundingTurn(city.Date, save.TimeOptions, save.TurnNumber),
					turnsInCivilDisorder = city.CivilDisorder ? 1 : 0,
					name = city.Name,
					size = city.Popd.CitizenCount,
					shieldsStored = city.ShieldsCollected,
					foodStored = city.TotalFood,
					buildings = ImportCityBuildingsFromSav(i),
					unitProductionTurns = ImportUnitProductionTurns(i),
					turnsOfUnhappinessDueToPopRushing = city.TurnsOfUnhappinessDueToPopRushing,
					turnsOfUnhappinessDueToDrafting = city.TurnsOfUnhappinessDueToDrafting,
					turnsSafeFromFlips = Math.Max(0, city.TurnsSafeFromFlips),
					unitsDraftedThisTurn = city.NumUnitsDraftedThisTurn,
					celebratingWeLoveTheKingDay = city.WeLoveTheKingDay,
				};

				if (save.TurnNumber == 0 && savData.Lead[city.Owner].CapitalCity >= 0)
					owner.initialTradeCenter ??= saveCity.id;
				ImportProduction(saveCity, city, biq.Prto, biq.Bldg);
				List<int> culturePerLeader = city.GetCulturePerLeader();
				for (int j = 0; j < 32; ++j) {
					if (culturePerLeader[j] > 0 || j == city.Owner) {
						saveCity.perPlayerCulture.Add(SavPlayer(j, "CITY").id.ToString(), culturePerLeader[j]);
					}
				}

				foreach (QueryCiv3.Sav.CTZN ctzn in savData.CityCtzn[i]) {
					var citizen = ctzn.Type == 4
						? save.CitizenTypes.Find(x => x.SpecialistIndex == ctzn.SpecialistType)
						: save.CitizenTypes.Find(x => x.IsDefaultCitizen);
					saveCity.residents.Add(new SaveCityResident {
						city = saveCity.id,
						nationality = save.Civilizations[ctzn.Nationality].name,
						citizenType = citizen.Id,
						resisting = ctzn.Type == 3,
						importedMood = ctzn.Type is 0 or 1 or 2 ? (CityResident.Mood)ctzn.Type : null,
						woman = ctzn.Sex == 1,
						// Unassigned laborers are assigned after borders are restored.
						tileWorked = ctzn.Type is 3 or 4 || ctzn.TileWorked == 0
							? new TileLocation() : GetTileFromSpiral(saveCity.location, ctzn.TileWorked),
					});
				}
				save.Cities.Add(saveCity);
				citiesBySlot[city.ID] = saveCity;
			}

			// CITY.ID can have gaps. Resolve objectives after every city
			// has an OpenCiv3 id and ignore stale targets of eliminated rivals.
			for (int i = 1; i < savPlayers.Length; i++) {
				if (savPlayers[i] is not { defeated: false } player
					|| savData.LeadContTargetCity[i] is not { } objectives) continue;
				foreach (int slot in objectives) {
					if (slot < 0 || !citiesBySlot.TryGetValue(slot, out var city)
						|| !player.playerRelationships.TryGetValue(city.owner.ToString(), out var war) || !war.AtWar()) continue;
					(war.importedWarTargets ??= []).Add(city.id);
				}
			}
		}

		List<SaveCityBuilding> ImportCityBuildingsFromSav(int cityIndex) {
			List<SaveCityBuilding> res = [];

			var city = savData.City[cityIndex];
			QueryCiv3.Sav.CITY_Building[] cityBuildings = savData.CityBuilding[cityIndex];

			BiqData theBiq = biq.Bldg is null ? defaultBiq : biq;

			for (int buildingIndex = 0; buildingIndex < cityBuildings.Length; ++buildingIndex) {
				var building = cityBuildings[buildingIndex];

				if (building.BuiltByPlayer != -1 && city.Bitm.IsBuildingUsable(buildingIndex)) {
					res.Add(new SaveCityBuilding {
						building = theBiq.Bldg[buildingIndex].Name,
						builtByPlayer = SavPlayer(building.BuiltByPlayer, "CITY").id,
						year = building.Year,
						totalCulture = building.Culture,
					});

					if (theBiq.Bldg[buildingIndex].Wonder) {
						save.GreatWondersBuilt.Add(theBiq.Bldg[buildingIndex].Name);
					}
				}
			}

			return res;
		}

		// Includes the counts of buildings the city has lost.
		private Dictionary<string, int> ImportUnitProductionTurns(int cityIndex) {
			BLDG[] buildings = (biq.Bldg is null ? defaultBiq : biq).Bldg;
			Dictionary<string, int> res = [];
			int[] turns = savData.CityUnitProductionTurns[cityIndex];
			for (int i = 0; i < turns.Length; ++i) {
				if (turns[i] != 0) res.Add(buildings[i].Name, turns[i]);
			}
			return res;
		}

		List<SaveCityBuilding> ImportCityBuildingsFromBiq(int cityIndex, ID player) {
			BiqData theBiq = biq.City is null ? defaultBiq : biq;
			List<SaveCityBuilding> res = [];
			int[] cityBuildings = theBiq.CityBuilding[cityIndex];

			for (int buildingIndex = 0; buildingIndex < cityBuildings.Length; ++buildingIndex) {
				BLDG building = theBiq.Bldg[cityBuildings[buildingIndex]];

				res.Add(new SaveCityBuilding {
					building = building.Name,
					builtByPlayer = player,
					year = save.TimeOptions.GetRawNumber(0),
					totalCulture = 0,
				});

				if (building.Wonder) {
					save.GreatWondersBuilt.Add(building.Name);
				}
			}

			return res;
		}

		internal static int? FoundingTurn(QueryCiv3.Sav.DATE date, TimeOptions calendar, int currentTurn) {
			// CITY.Date records the founding year. Do not treat a year as a
			// month or week in scenarios that use shorter turns.
			if (calendar.baseUnit != TimeUnit.Years || date.BaseUnit != (int)TimeUnit.Years) return null;
			int? turn = calendar.FindTurnFromRaw(date.Year);
			return turn <= currentTurn ? turn : null;
		}

		internal static void ImportProduction(SaveCity target, QueryCiv3.Sav.CITY city, PRTO[] units, BLDG[] buildings) {
			ProductionOrder Resolve(int index, int type) {
				if (type == 2 && (uint)index < units.Length)
					return new(ProducibleType.UNIT, units[index].Name);
				if (type is not (0 or 1) || (uint)index >= buildings.Length) return null;
				// Wealth is a building in a SAV, but its index varies by scenario.
				var building = buildings[index];
				bool wealth = type == 0 || building.CivilopediaEntry == "BLDG_Wealth";
				return new(wealth ? ProducibleType.INFLOW : ProducibleType.BUILDING, building.Name);
			}

			var active = Resolve(city.Constructing, city.ConstructingType)
				?? throw new System.IO.InvalidDataException($"Invalid production in city {city.ID}: {city.ConstructingType}/{city.Constructing}");
			target.producible = active.Name;
			target.producibleType = active.Type;
			foreach (var (index, type) in city.GetProductionQueue()) {
				var order = Resolve(index, type);
				if (order != null) target.productionQueue.Add(order);
			}
		}

		// What a scenario's city starts building: a worker, known by what it
		// can do since its name is in the language of the edition.
		private string DefaultProduction() {
			return save.UnitPrototypes.FirstOrDefault(p => p.terraformActions.Count > 0
				&& p.actions.Contains(UnitAction.Automate) && !p.actions.Contains(UnitAction.BuildCity))?.name ?? "Worker";
		}

		private void ImportBicCities() {
			BiqData theBiq = biq.City is null ? defaultBiq : biq;

			for (int cityIndex = 0; cityIndex < theBiq.City.Length; ++cityIndex) {
				CITY city = theBiq.City[cityIndex];

				// The owner index is into the list of civs, and we have a 1:1
				// mapping of players and civs.
				SavePlayer player = save.Players[city.Owner];

				SaveCity saveCity = new SaveCity{
					id = ids.CreateID("city"),
					owner = player.id,
					location = new TileLocation(city.X, city.Y),
					capital = city.HasPalace != 0,
					producible = DefaultProduction(),
					producibleType = ProducibleType.UNIT,
					name = city.Name,
					size = city.Size,
					buildings = ImportCityBuildingsFromBiq(cityIndex, player.id),
					shieldsStored = 0,
					foodStored = 0,
					// Civ3 founds the scenario's cities like any other.
					turnsSafeFromFlips = CultureFlip.SafeTurnsAfterTransfer,
				};
				saveCity.perPlayerCulture.Add(player.id.ToString(), city.Culture);

				save.Cities.Add(saveCity);
			}

			// Conquests gives a palace to the first city it creates for each
			// civilization (0x4ae5bb). It stays there when the scenario puts
			// none elsewhere: the Celts of Fall of Rome, the Spanish of Age of
			// Discovery.
			string palace = save.Buildings.Find(b => b.flags.Contains(SaveBuilding.Flag.IsCenterOfEmpire))?.name;
			int firstCity = save.Cities.Count - theBiq.City.Length;
			foreach (int civ in theBiq.City.Where(c => c.OwnerType > 1).Select(c => c.Owner).Distinct()) {
				SaveCity capital = save.Cities[firstCity + CapitalOf(theBiq.City, civ)];
				if (capital.capital) {
					continue;
				}
				capital.capital = true;
				if (palace != null && !capital.buildings.Any(b => b.building == palace)) {
					capital.buildings.Add(new SaveCityBuilding {
						building = palace,
						builtByPlayer = capital.owner,
						year = save.TimeOptions.GetRawNumber(0),
					});
				}
			}
		}

		// The index of the civilization's capital among a scenario's cities, or
		// -1 if it has none. Without a palace it is the first city created:
		// those with a name of their own come before the ones named
		// automatically (0x5d2520).
		internal static int CapitalOf(CITY[] cities, int civ) =>
			Enumerable.Range(0, cities.Length)
				.Where(i => cities[i].OwnerType > 1 && cities[i].Owner == civ)
				.OrderBy(i => cities[i].HasPalace == 0)
				.ThenBy(i => cities[i].UseAutoName != 0)
				.ThenBy(i => i)
				.FirstOrDefault(-1);

		private static IEnumerable<UnitAction> GetUnitActions(PRTO prto) {
			if (prto.BuildCity) yield return UnitAction.BuildCity;
			if (prto.Bombard) yield return UnitAction.Bombard;
			if (prto.SkipTurn) yield return UnitAction.Hold;
			if (prto.Wait) yield return UnitAction.Wait;
			if (prto.Fortify) yield return UnitAction.Fortify;
			if (prto.Sentry) yield return UnitAction.Sentry;
			if (prto.Disband) yield return UnitAction.Disband;
			if (prto.GoTo) yield return UnitAction.Goto;
			if (prto.Explore) yield return UnitAction.Explore;
			if (prto.Automate) yield return UnitAction.Automate;
			if (prto.Load) yield return UnitAction.Load;
			if (prto.Unload) yield return UnitAction.Unload;
			if (prto.BuildArmy) yield return UnitAction.BuildArmy;
			if (prto.FinishImprovements) yield return UnitAction.HurryBuilding;
			if (prto.Pillage) yield return UnitAction.Pillage;
			if (prto.UpgradeUnit) yield return UnitAction.Upgrade;
			if (prto.Airlift) yield return UnitAction.Airlift;
			if (prto.Airdrop) yield return UnitAction.Airdrop;
			if (prto.BuildColony) yield return UnitAction.BuildColony;
			if (prto.JoinCity) yield return UnitAction.JoinCity;
			if (prto.Sacrifice) yield return UnitAction.Sacrifice;
			if (prto.Type == PRTO.TYPE_AIR) {
				if (prto.Bombing) yield return UnitAction.Bombing;
				if (prto.Recon) yield return UnitAction.Recon;
				if (prto.Intercept) yield return UnitAction.AirSuperiority;
				if (prto.Rebase) yield return UnitAction.Rebase;
				if (prto.PrecisionBombing) yield return UnitAction.PrecisionBombing;
			}
		}

		private static IEnumerable<TerraformKey> GetUnitTerraforms(PRTO prto) {
			if (prto.BuildRoad) yield return TerraformKey.BuildRoad;
			if (prto.BuildRailroad) yield return TerraformKey.BuildRailroad;
			if (prto.BuildMine) yield return TerraformKey.BuildMine;
			if (prto.Irrigate) yield return TerraformKey.Irrigate;
			if (prto.ClearJungle) yield return TerraformKey.ClearWetlands;
			if (prto.ClearForest) yield return TerraformKey.ClearForest;
			if (prto.PlantForest) yield return TerraformKey.PlantForest;
			if (prto.ClearPollution) yield return TerraformKey.ClearDamage;
			if (prto.BuildBarricade) yield return TerraformKey.BuildBarricade;
			if (prto.BuildFortress) yield return TerraformKey.BuildFortress;
			if (prto.BuildAirfield) yield return TerraformKey.BuildAirfield;
			if (prto.BuildRadarTower) yield return TerraformKey.BuildRadarTower;
			if (prto.BuildOutpost) yield return TerraformKey.BuildOutpost;
		}

		private static bool IsUnproducible(PRTO prto) {
			int[] availableTo = prto.AvailableTo.GetAvailableCivIndexes().ToArray();

			// TODO: Implement proper logic for Army production
			return availableTo.Length == 0 || prto.ShieldCost < 1 || prto.Army;
		}

		private HashSet<string> ImportUnitAvailability(PRTO prto) {
			HashSet<string> availableToCivs = [];
			int[] availableTo = prto.AvailableTo.GetAvailableCivIndexes().ToArray();
			for (int i = 0; i < biq.Race.Length; ++i) {
				if (availableTo.Contains(i))
					availableToCivs.Add(biq.Race[i].Name);
			}

			return availableToCivs;
		}

		private void ImportUnitPrototypes() {
			var rules = biq.Prto == null ? defaultBiq : biq;
			PRTO[] Prto = rules.Prto;
			for (int index = 0; index < Prto.Length; index++) {
				PRTO prto = Prto[index];
				SaveUnitPrototype prototype = new();
				if (prto.StealthAttack) {
					var targets = rules.PrtoPrto?[index] ?? [];
					foreach (int target in targets)
						if (target >= 0 && target < Prto.Length)
							prototype.stealthTargets.Add(Prto[target].Name);
					// A corrupt non-empty list must not become an unrestricted attack.
					if (targets.Length == 0 || prototype.stealthTargets.Count > 0)
						prototype.flags.Add(SaveUnitPrototype.Flag.StealthAttack);
				}
				ImportEnslavement(prototype, prto, Prto);
				prototype.ignoredTerrain = ImportIgnoredTerrain(prto);
				if (prto.Type == PRTO.TYPE_SEA) {
					prototype.categories.Add("Sea");
				} else if (prto.Type == PRTO.TYPE_LAND) {
					prototype.categories.Add("Land");
				} else if (prto.Type == PRTO.TYPE_AIR) {
					prototype.categories.Add("Air");
				}

				prototype.name = prto.Name;
				prototype.civilopediaEntry = prto.CivilopediaEntry;

				Art unitArt = new Art();
				unitArt.mainArt = pediaIcons.GetUnitMainArt(prto.CivilopediaEntry);
				unitArt.thumbnailArt = pediaIcons.GetUnitThumbnailArt(prto.CivilopediaEntry, prto.IconIndex);
				unitArt.pediaArt = pediaIcons.GetUnitCivilopediaArt(prto.CivilopediaEntry);
				prototype.art = unitArt;

				prototype.attack = prto.Attack;
				prototype.defense = prto.Defense;
				prototype.movement = prto.Movement;
				prototype.workerStrength = float.IsFinite(prto.WorkerStrength) && prto.WorkerStrength >= 0
					? prto.WorkerStrength : 1f;
				prototype.capacity = prto.Capacity;
				prototype.hpBonus = prto.HPBonus;
				prototype.shieldCost = prto.ShieldCost;
				prototype.populationCost = prto.PopulationCost;
				prototype.bombard = prto.BombardStrength;
				prototype.bombardRange = prto.BombardRange;
				prototype.rateOfFire = prto.RateOfFire;
				prototype.operationalRange = prto.OperationalRange;
				prototype.airDefense = prto.AirDefense;

				if (prto.TurnToAttack) prototype.flags.Add(SaveUnitPrototype.Flag.RotateBeforeAttack);

				if (prto.CanCarryFootUnitsOnly) prototype.flags.Add(SaveUnitPrototype.Flag.CanCarryFootUnitsOnly);
				if (prto.CanCarryAircraft) prototype.flags.Add(SaveUnitPrototype.Flag.CanCarryAircraft);
				if (prto.CanCarryTacticalMissiles) prototype.flags.Add(SaveUnitPrototype.Flag.CanCarryTacticalMissiles);
				if (prto.CruiseMissile) prototype.flags.Add(SaveUnitPrototype.Flag.CruiseMissile);
				if (prto.NuclearWeapon) prototype.flags.Add(SaveUnitPrototype.Flag.NuclearWeapon);
				if (prto.TacticalMissile) prototype.flags.Add(SaveUnitPrototype.Flag.TacticalMissile);
				if (prto.Draft) prototype.flags.Add(SaveUnitPrototype.Flag.Draftable);
				if (prto.AIFlag) prototype.flags.Add(SaveUnitPrototype.Flag.FlagUnit);
				if (prto.RequireSupport == 0) prototype.flags.Add(SaveUnitPrototype.Flag.NoSupport);
				if (prto.AIOffense) prototype.flags.Add(SaveUnitPrototype.Flag.AIOffense);
				if (prto.AIDefense) prototype.flags.Add(SaveUnitPrototype.Flag.AIDefense);
				if (prto.AINavalTransport) prototype.flags.Add(SaveUnitPrototype.Flag.AINavalTransport);
				if (prto.King) prototype.flags.Add(SaveUnitPrototype.Flag.King);
				if (prto.ICBM) prototype.flags.Add(SaveUnitPrototype.Flag.ICBM);
				if (prto.Immobile) prototype.flags.Add(SaveUnitPrototype.Flag.Immobile);
				if (prto.LethalLandBombardment) prototype.flags.Add(SaveUnitPrototype.Flag.LethalLandBombardment);
				if (prto.CreateCraters != 0) prototype.flags.Add(SaveUnitPrototype.Flag.CreateCraters);
				if (prto.LethalSeaBombardment) prototype.flags.Add(SaveUnitPrototype.Flag.LethalSeaBombardment);
				if (prto.Radar) prototype.flags.Add(SaveUnitPrototype.Flag.Radar);
				if (prto.Wheeled) prototype.flags.Add(SaveUnitPrototype.Flag.Wheeled);
				if (prto.Blitz) prototype.flags.Add(SaveUnitPrototype.Flag.Blitz);
				if (prto.ZoneOfControl != 0) prototype.flags.Add(SaveUnitPrototype.Flag.ZoneOfControl);
				if (prto.FootSoldier) prototype.flags.Add(SaveUnitPrototype.Flag.FootSoldier);
				if (prto.AllTerrainAsRoads) prototype.flags.Add(SaveUnitPrototype.Flag.AllTerrainAsRoads);
				if (prto.Amphibious) prototype.flags.Add(SaveUnitPrototype.Flag.Amphibious);
				if (prto.Submarine) prototype.flags.Add(SaveUnitPrototype.Flag.Invisible);
				if (prto.CanSeeSubmarines) prototype.flags.Add(SaveUnitPrototype.Flag.DetectInvisible);
				if (prto.HiddenNationality) prototype.flags.Add(SaveUnitPrototype.Flag.HiddenNationality);
				if (prto.StartsGoldenAge) prototype.flags.Add(SaveUnitPrototype.Flag.StartsGoldenAge);
				if (prto.Leader) prototype.flags.Add(SaveUnitPrototype.Flag.Leader);
				if (prto.Army) prototype.flags.Add(SaveUnitPrototype.Flag.Army);
				if (prto.SinkInSea) prototype.flags.Add(SaveUnitPrototype.Flag.SinkInSea);
				if (prto.SinkInOcean) prototype.flags.Add(SaveUnitPrototype.Flag.SinkInOcean);
				if (prto.Stealth) prototype.flags.Add(SaveUnitPrototype.Flag.Stealth);

				prototype.actions.UnionWith(GetUnitActions(prto));
				prototype.terraformActions.UnionWith(GetUnitTerraforms(prto).Select(tfKey => terraformIdByCiv3Key[tfKey]));

				prototype.unproducible = IsUnproducible(prto);

				if (prto.Required != -1) {
					prototype.requiredTech = save.Techs[prto.Required].id;
				}

				if (prto.RequiredResource1 != -1) {
					prototype.requiredResources.Add(save.Resources[prto.RequiredResource1].Key);
				}

				if (prto.RequiredResource2 != -1) {
					prototype.requiredResources.Add(save.Resources[prto.RequiredResource2].Key);
				}
				if (prto.RequiredResource3 != -1) {
					prototype.requiredResources.Add(save.Resources[prto.RequiredResource3].Key);
				}

				prototype.producibleBy = ImportUnitAvailability(prto);

				//Temporary check until #330 is finished
				if (!save.UnitPrototypes.Any(p => p.name == prototype.name)) {
					save.UnitPrototypes.Add(prototype);
				}
			}
		}

		internal static void ImportEnslavement(SaveUnitPrototype target, in PRTO prto, PRTO[] units) {
			if (!prto.Enslave) return;
			target.flags.Add(SaveUnitPrototype.Flag.Enslave);
			int result = prto.EnslaveResults;
			if (result >= 0 && result < units.Length)
				target.enslaveResult = units[result].Name;
		}

		internal static HashSet<string> ImportIgnoredTerrain(in PRTO prto) {
			HashSet<string> result = [];
			PRTOTERR ignored = prto.IgnoreMovementCost;
			for (int i = 0; i < TerrainType.Civ3TerrainCount; i++) {
				if (ignored[i]) result.Add(TerrainType.Civ3Key(i));
			}
			return result;
		}

		private class UnitNode {
			private readonly int _civCount;
			private SaveUnitPrototype proto { get; }
			public string name => proto.name;
			public int shieldCost => proto.shieldCost;
			public bool producibleBy(string civ) => proto.producibleBy.Contains(civ);

			public HashSet<UnitNode> prev { get; set; } = [];
			public UnitNode next { get; set; } = null;

			public UnitNode(SaveUnitPrototype proto, int civCount) {
				_civCount = civCount;
				this.proto = proto;
			}

			private bool IsCommon() => proto.producibleBy.Count > (_civCount / 2);

			public override string ToString() {
				var tail = next == null ? " -| " : $" -> {next}";
				return IsCommon() ? $"{name}{tail}" : $"({name}){tail}";
			}
		}

		private void ImportUnitUpgrades() {
			List<Tuple<SaveUnitPrototype, SaveUnitPrototype>> upgradePairs = ResolveUpgradePairs();
			var civs = save.Civilizations.ToList();

			// Build upgrade chains as linked lists, indexed by name
			Dictionary<string, UnitNode> idx = BuildUnitUpgradeChains(upgradePairs, civs);

			// Resolve upgrade mappings for each unit, per civilization
			// By evaluating the unit upgrade chains in the context of every civilization,
			// we capture the full picture of how any particular unit can upgrade by any civ.
			// This full "closure" is the record we store in the save file and base ruleset.

			var upgradeBook = new Dictionary<string, HashSet<string>>();

			foreach (KeyValuePair<string, UnitNode> kv in idx) {
				var name = kv.Key;

				if (!upgradeBook.ContainsKey(name))
					upgradeBook[name] = new HashSet<string>();

				foreach (Civilization civ in civs) {
					var node = kv.Value;

					if (!node.producibleBy(civ.name))
						continue;

					var upgrade = node.next;
					while (upgrade != null && !upgrade.producibleBy(civ.name)) {
						upgrade = upgrade.next;
					}

					if (upgrade != null)
						upgradeBook[name].Add(upgrade.name);
				}
			}

			// Apply
			foreach (SaveUnitPrototype proto in save.UnitPrototypes) {
				if (upgradeBook.TryGetValue(proto.name, out HashSet<string> target)) {
					proto.upgradesTo = target.OrderBy(x => x).ToList();
				} else {
					throw new DataException($"Missing upgrade for {proto.name}");
				}
			}
		}

		/// This function takes pairs of units in the save game format (complex upgrade chain relations)
		/// and creates a name->Node mapping for further processing. The big idea here
		/// is to reuse the same object, effectively gathering all references relating to
		/// a particular unit in one object. And then building a nice index to these nodes.
		///
		/// See https://forums.civfanatics.com/threads/how-to-upgrade-regular-units-to-uus.108396/
		private static Dictionary<string, UnitNode> BuildUnitUpgradeChains(
			List<Tuple<SaveUnitPrototype, SaveUnitPrototype>> upgradePairs,
			List<Civilization> civilizations) {
			var idx = new Dictionary<string, UnitNode>();
			var civCount = civilizations.Count;

			foreach (Tuple<SaveUnitPrototype, SaveUnitPrototype> pair in upgradePairs) {
				var a = idx.TryGetValue(pair.Item1.name, out var nodeA) ? nodeA : new UnitNode(pair.Item1, civCount);
				var b = pair.Item2 == null ? null :
					idx.TryGetValue(pair.Item2.name, out var nodeB) ? nodeB : new UnitNode(pair.Item2, civCount);

				a.next = b;
				idx[a.name] = a;
				if (b != null) {
					b.prev.Add(a);
					idx[b.name] = b;
				}
			}

			return idx;
		}

		/// This method builds a Dictionary of unit upgrades based on Civ3 data.
		/// The dictionary represents the raw upgrade relationships as they are defined in a save game file.
		private List<Tuple<SaveUnitPrototype, SaveUnitPrototype>> ResolveUpgradePairs() {
			PRTO[] Prto = biq.Prto ?? defaultBiq.Prto;
			var unitPrototypeDict = save.UnitPrototypes.ToDictionary(b => b.name);

			List<Tuple<SaveUnitPrototype, SaveUnitPrototype>> upgradePairs = [];

			foreach (PRTO prto in Prto) {
				SaveUnitPrototype upgradeFrom = unitPrototypeDict[prto.Name];
				if (prto.UpgradeTo != -1) {
					SaveUnitPrototype upgradeTo = unitPrototypeDict[Prto[prto.UpgradeTo].Name];
					upgradePairs.Add(new Tuple<SaveUnitPrototype, SaveUnitPrototype>(upgradeFrom, upgradeTo));
				} else {
					upgradePairs.Add(new Tuple<SaveUnitPrototype, SaveUnitPrototype>(upgradeFrom, null));
				}
			}

			// Note: duplicate pairs are due to "OtherStrategy", alternate AI strategy for unit

			return upgradePairs;
		}

		private void ImportBuildings() {
			BLDG[] Bldg = biq.Bldg ?? defaultBiq.Bldg;
			PRTO[] Prto = biq.Prto ?? defaultBiq.Prto;

			foreach (BLDG bldg in Bldg) {
				// By its key: the name is in the language of the edition.
				if (bldg.CivilopediaEntry == "BLDG_Wealth") {
					SaveInflow inflow = new () {
						name = bldg.Name,
						iconRowIndex = pediaIcons.GetBuildingRowNumber(bldg.CivilopediaEntry),
						localYield = [
							new SaveLocalYield(InflowYield.commerce, "inflows.result.wealth.commerce"),
						],
					};
					save.Inflows.Add(inflow);
					continue; // We don't consider Wealth as a building
				}

				SaveBuilding building = new() {
					name=bldg.Name,
					Flavors = bldg.Flavors,
					civilopediaEntry=bldg.CivilopediaEntry,
					shieldCost=bldg.Cost * 10, // In Civ3 files, building costs are stored at 1/10th of their actual value
					populationCost=0, // In Civ3, a building cannot have a population cost
					isSmallWonder=bldg.SmallWonder,
					greatWonderProperties=bldg.Wonder ? new SaveBuilding.GreatWonderProperties() : null,
					culturePerTurn=bldg.Culture,
					contentFacesInCity=bldg.ContentFaces - bldg.UnhappyFaces,
					contentFacesInAllCities=bldg.ContentFacesAllCities - bldg.UnhappyFacesAllCities,
					iconRowIndex=pediaIcons.GetBuildingRowNumber(bldg.CivilopediaEntry),
					combatDefenseBonus=bldg.DefenseBonus / 100.0,
					navalDefenseBonus=bldg.NavalDefenseBonus / 100.0,
					bombardDefense=bldg.BombardDefense,
					navalBombardDefense=bldg.NavalBombardDefense,
					navalPower=bldg.NavalPower,
					airPower=bldg.AirPower,
					productionBonus=bldg.Production * 0.25, // In Civ3 files, the production bonus is stored as a multiple of 25%
					researchBonus=(bldg.Plus50PercentResearch ? 0.5 : 0) + (bldg.DoublesResearchOutput ? 1.0 : 0),
					luxuryBonus=bldg.Plus50PercentLuxury ? 0.5 : 0,
					commerceBonus=bldg.Plus50PercentCommerce ? 0.5 : 0,
					pollution=bldg.Pollution,
					numberOfArmiesRequired=bldg.NumberOfArmiesRequired,
					maintenanceCost=bldg.MaintenanceCost,
				};

				if (bldg.RequiredAdvance != -1) {
					building.requiredTech = save.Techs[bldg.RequiredAdvance].id;
				}

				if (bldg.RequiredBuilding != -1) {
					building.requiredBuilding = Bldg[bldg.RequiredBuilding].Name;
					if (bldg.NumberOfRequiredBuildings > 1) {
						building.numberOfRequiredBuildings = bldg.NumberOfRequiredBuildings;
					}
				}

				if (bldg.RequiredGovernment != -1) {
					building.requiredGovernment = save.Governments[bldg.RequiredGovernment].id;
				}

				if (bldg.SpaceshipPart != -1) {
					building.spaceshipPart = bldg.SpaceshipPart;
				}

				if (bldg.UnitProduced != -1) {
					building.unitProduced = Prto[bldg.UnitProduced].Name;
					building.unitFrequency = bldg.UnitFrequency;
				}

				if (bldg.RequiredResource1 != -1) {
					building.requiredResources.Add(save.Resources[bldg.RequiredResource1].Key);
				}

				if (bldg.RequiredResource2 != -1) {
					building.requiredResources.Add(save.Resources[bldg.RequiredResource2].Key);
				}

				if (bldg.RenderedObsoleteBy != -1) {
					building.renderedObsoleteBy = save.Techs[bldg.RenderedObsoleteBy].id;
				}

				if (bldg.GainInEveryCity >= 0) {
					building.greatWonderProperties.buildingGainedInEveryCity = Bldg[bldg.GainInEveryCity].Name;
				}
				if (bldg.GainInEveryCityOnContinent >= 0) {
					building.greatWonderProperties.buildingGainedInEveryCityOnContinent = Bldg[bldg.GainInEveryCityOnContinent].Name;
				}
				if (bldg.DoublesHappiness >= 0 && building.greatWonderProperties != null) {
					building.greatWonderProperties.buildingWithDoubledHappiness = Bldg[bldg.DoublesHappiness].Name;
				}

				building.flags = LoadBuildingFlags(bldg).ToHashSet();
				building.wonderFlags = LoadWonderFlags(bldg).ToHashSet();
				building.traits = LoadBuildingTraits(bldg).ToHashSet();

				// Buildings with bombard defense are treated as walls in civ3.
				if (bldg.BombardDefense > 0) {
					building.flags.Add(SaveBuilding.Flag.ProvidesWalls);
					building.flags.Add(SaveBuilding.Flag.CanOnlyBeBuiltInTowns);
				}

				MapFlagsToLuaFunctions(building);

				save.Buildings.Add(building);
			}
		}

		private static IEnumerable<SaveBuilding.Flag> LoadBuildingFlags(BLDG bldg) {
			return new[] {
				(bldg.CenterOfEmpire, SaveBuilding.Flag.IsCenterOfEmpire),
				(bldg.CoastalInstallation, SaveBuilding.Flag.MustBeCoastal),
				(bldg.MustBeNearRiver, SaveBuilding.Flag.MustBeNearRiver),
				(bldg.VeteranGroundUnits, SaveBuilding.Flag.VeteranGroundUnits),
				(bldg.VeteranSeaUnits, SaveBuilding.Flag.VeteranSeaUnits),
				(bldg.VeteranAirUnits, SaveBuilding.Flag.VeteranAirUnits),
				(bldg.IncreasesLuxuryTrade, SaveBuilding.Flag.IncreasesLuxuryTrade),
				(bldg.ReducesCorruption, SaveBuilding.Flag.ReducesCorruption),
				(bldg.IncreasesShieldsInWater, SaveBuilding.Flag.IncreasesShieldsInWater),
				(bldg.IncreasesFoodInWater, SaveBuilding.Flag.IncreasesFoodInWater),
				(bldg.IncreasesTradeInWater, SaveBuilding.Flag.IncreasesTradeInWater),
				(bldg.AllowsCitySize2, SaveBuilding.Flag.AllowsCitySize2),
				(bldg.AllowsCitySize3, SaveBuilding.Flag.AllowsCitySize3),
				(bldg.DoublesCityGrowthRate, SaveBuilding.Flag.DoublesCityGrowthRate),
				(bldg.GoodsMustBeInCityRadius, SaveBuilding.Flag.GoodsMustBeInCityRadius),
				(bldg.ReplacesOtherBuildings, SaveBuilding.Flag.ReplacesOtherBuildings),
				(bldg.MustBeNearWater, SaveBuilding.Flag.MustBeNearWater),
				(bldg.CanMeltdown, SaveBuilding.Flag.CanMeltdown),
				(bldg.RemovesPopulationPollution, SaveBuilding.Flag.RemovesPopulationPollution),
				(bldg.ReducesBuildingPollution, SaveBuilding.Flag.ReducesBuildingPollution),
				(bldg.ResistantToBribery, SaveBuilding.Flag.ResistantToPropaganda),
				(bldg.AllowsWaterTrade, SaveBuilding.Flag.AllowsWaterTrade),
				(bldg.AllowsAirTrade, SaveBuilding.Flag.AllowsAirTrade),
				(bldg.ReducesWarWeariness, SaveBuilding.Flag.ReducesWarWeariness),
				(bldg.DoublesSacrifice, SaveBuilding.Flag.DoublesSacrifice),
				(bldg.ContinentalMoodEffects, SaveBuilding.Flag.ContinentalMoodEffects),
				(bldg.StealthAttackBarrier, SaveBuilding.Flag.StealthAttackBarrier),
			}
			.Where(t => t.Item1)
			.Select(t => t.Item2);
		}

		private static IEnumerable<SaveBuilding.WonderFlag> LoadWonderFlags(BLDG bldg) {
			return new[] {
				(bldg.IncreasesLeaderChance, SaveBuilding.WonderFlag.IncreasesLeaderChance),
				(bldg.AllowsBuildArmy, SaveBuilding.WonderFlag.AllowsBuildArmy),
				(bldg.AllowsLargerArmies, SaveBuilding.WonderFlag.AllowsLargerArmies),
				(bldg.TreasuryEarnsInterest, SaveBuilding.WonderFlag.TreasuryEarnsInterest),
				(bldg.BuildSpaceshipParts, SaveBuilding.WonderFlag.BuildSpaceshipParts),
				(bldg.ForbiddenPalace, SaveBuilding.WonderFlag.ReducesCorruption),
				(bldg.DecreasesMissileSuccess, SaveBuilding.WonderFlag.DecreasesMissileSuccess),
				(bldg.AllowsSpyMissions, SaveBuilding.WonderFlag.AllowsSpyMissions),
				(bldg.AllowsEnemyTerritoryHealing, SaveBuilding.WonderFlag.AllowsEnemyTerritoryHealing),
				(bldg.RequiresVictoriousArmy, SaveBuilding.WonderFlag.RequiresVictoriousArmy),
				(bldg.RequiresEliteShip, SaveBuilding.WonderFlag.RequiresEliteShip),
				(bldg.SafeSeaTravel, SaveBuilding.WonderFlag.SafeSeaTravel),
				(bldg.GainAnyTechKnownByTwoCivs, SaveBuilding.WonderFlag.GainAnyTechKnownByTwoCivs),
				(bldg.DoubleCombatVsBarbarians, SaveBuilding.WonderFlag.DoubleCombatVsBarbarians),
				(bldg.IncreasedShipMovement, SaveBuilding.WonderFlag.IncreasedShipMovement),
				(bldg.DoublesResearchOutput, SaveBuilding.WonderFlag.DoublesResearchOutput),
				(bldg.IncreasedTrade, SaveBuilding.WonderFlag.IncreasedTradeInTilesProducingCommerce),
				(bldg.CheaperUpgrades, SaveBuilding.WonderFlag.CheaperUpgrades),
				(bldg.PaysTradeMaintenance, SaveBuilding.WonderFlag.PaysTradeMaintenance),
				(bldg.AllowsNuclearWeapons, SaveBuilding.WonderFlag.AllowsNuclearWeapons),
				(bldg.DoubleCityGrowth, SaveBuilding.WonderFlag.CityGrowthPlusTwoCitizens),
				(bldg.TwoFreeAdvances, SaveBuilding.WonderFlag.TwoFreeAdvances),
				(bldg.ReducedWarWeariness, SaveBuilding.WonderFlag.ReducesWarWearinessAllCities),
				(bldg.DoubleCityDefenses, SaveBuilding.WonderFlag.DoubleCityDefenses),
				(bldg.AllowDiplomaticVictory, SaveBuilding.WonderFlag.AllowDiplomaticVictory),
				(bldg.PlusTwoShipMovement, SaveBuilding.WonderFlag.PlusTwoShipMovement),
				(bldg.IncreasedArmyValue, SaveBuilding.WonderFlag.IncreasedArmyValue),
				(bldg.TouristAttraction, SaveBuilding.WonderFlag.TouristAttraction),
			}
			.Where(t => t.Item1)
			.Select(t => t.Item2);
		}

		private static IEnumerable<Civilization.Trait> LoadBuildingTraits(BLDG bldg) {
			return new[] {
				(bldg.Militaristic, Civilization.Trait.Militaristic),
				(bldg.Commercial, Civilization.Trait.Commercial),
				(bldg.Expansionist, Civilization.Trait.Expansionist),
				(bldg.Scientific, Civilization.Trait.Scientific),
				(bldg.Religious, Civilization.Trait.Religious),
				(bldg.Industrious, Civilization.Trait.Industrious),
				(bldg.Agricultural, Civilization.Trait.Agricultural),
				(bldg.Seafaring, Civilization.Trait.Seafaring),
			}
			.Where(t => t.Item1)
			.Select(t => t.Item2);
		}

		private static void MapFlagsToLuaFunctions(SaveBuilding building) {
			var flagToProductionRule = new Dictionary<SaveBuilding.Flag, string>
			{
				{ SaveBuilding.Flag.MustBeCoastal, "must_be_coastal" },
				{ SaveBuilding.Flag.MustBeNearRiver, "must_be_near_river" },
				{ SaveBuilding.Flag.MustBeNearWater, "must_be_near_water" },
				{ SaveBuilding.Flag.AllowsCitySize2, "allows_city_size_2" },
				{ SaveBuilding.Flag.AllowsCitySize3, "allows_city_size_3" },
				{ SaveBuilding.Flag.CanOnlyBeBuiltInTowns, "can_only_be_built_in_towns"}
			};

			var flagToUnitProductionEffect = new Dictionary<SaveBuilding.Flag, string>
			{
				{ SaveBuilding.Flag.VeteranGroundUnits, "veteran_ground_units" },
				{ SaveBuilding.Flag.VeteranSeaUnits, "veteran_sea_units" },
				{ SaveBuilding.Flag.VeteranAirUnits, "veteran_air_units" },
			};

			var flagToTileModifier = new Dictionary<SaveBuilding.Flag, string>
			{
				{ SaveBuilding.Flag.IncreasesFoodInWater, "increases_food_in_water" },
				{ SaveBuilding.Flag.IncreasesShieldsInWater, "increases_shields_in_water" },
				{ SaveBuilding.Flag.IncreasesTradeInWater, "increases_trade_in_water" },
			};

			foreach (var flag in building.flags) {
				if (flagToProductionRule.TryGetValue(flag, out var productionRule)) {
					building.productionPrerequisites.Add($"buildings.production_rules.{productionRule}");
				}

				if (flagToUnitProductionEffect.TryGetValue(flag, out var unitEffect)) {
					building.onFinishedUnitProduction.Add($"buildings.unit_production_effects.{unitEffect}");
				}

				if (flagToTileModifier.TryGetValue(flag, out var tileModifier)) {
					building.tileModifiers.Add($"buildings.tile_modifiers.{tileModifier}");
				}
			}

			// Buildings that act as an extra palace for corruption all share one
			// wonder flag, but each can have its own production rule. Any other
			// building with the flag uses the Forbidden Palace rule.
			if (building.wonderFlags.Contains(SaveBuilding.WonderFlag.ReducesCorruption)) {
				var civilopediaEntryToProductionRule = new Dictionary<string, string>
				{
					{ "BLDG_Forbidden_Palace", "forbidden_palace" },
					{ "BLDG_Secret_Police_HQ", "secret_police_hq" },
				};
				string productionRule = civilopediaEntryToProductionRule.GetValueOrDefault(building.civilopediaEntry ?? "", "forbidden_palace");
				building.productionPrerequisites.Add($"buildings.production_rules.{productionRule}");
			}
		}

		private void ImportCiv3TerrainTypes() {
			TERR[] Terr = biq.Terr ?? defaultBiq.Terr;
			bool[,] TerrGood = biq.TerrGood ?? defaultBiq.TerrGood;
			int civ3Index = 0;
			foreach (TERR terrain in Terr) {
				TerrainType c7TerrainType = TerrainType.ImportFromCiv3(civ3Index, terrain);
				for (int i = 0; i < TerrGood.GetLength(1); ++i) {
					if (TerrGood[civ3Index, i]) {
						c7TerrainType.allowedResources.Add(save.Resources[i].Key);
					}
				}
				AddYieldBonuses(c7TerrainType.Key, terrain.MiningBonus, terrain.IrrigationBonus, terrain.RoadBonus);
				if (c7TerrainType.landmark != null) {
					AddYieldBonuses(c7TerrainType.Key + TerrainType.LandmarkSuffix,
						terrain.LandmarkMiningBonus, terrain.LandmarkIrrigationBonus, terrain.LandmarkRoadBonus);
				}
				save.TerrainTypes.Add(c7TerrainType);
				civ3Index++;
			}
		}

		private void ImportCiv3ExperienceLevels() {
			EXPR[] Expr = biq.Expr ?? defaultBiq.Expr;
			if (Expr.Length != 4) {
				throw new System.IO.InvalidDataException($"Section EXPR: four experience levels expected, {Expr.Length} found.");
			}

			Dictionary<string, ExperienceLevel> levelsByKey = new Dictionary<string, ExperienceLevel>();

			foreach (EXPR expr in Expr) {
				// Generate a unique key for this level based on its name. If multiple levels have the same name, append apostrophes
				// to the end until the key is unique.
				string key = expr.Name;
				while (levelsByKey.ContainsKey(key)) {
					key += "'";
				}

				ExperienceLevel level = ExperienceLevel.ImportFromCiv3(key, expr, levelsByKey.Count);
				save.ExperienceLevels.Add(level);
				levelsByKey.Add(key, level);

				if (levelsByKey.Count == 2) {
					save.DefaultExperienceLevel = key;
				}
			}
		}

		private void ImportCiv3DefensiveBonuses() {
			RULE Rule = biq?.Rule?[0] ?? defaultBiq.Rule[0];
			save.StrengthBonuses.Add(new StrengthBonus {
				description = "Fortified",
				amount = Rule.FortificationsDefensiveBonus / 100.0
			});

			save.StrengthBonuses.Add(new StrengthBonus {
				description = "Behind river",
				amount = Rule.RiverDefensiveBonus / 100.0
			});

			save.StrengthBonuses.Add(new StrengthBonus {
				description = "Town",
				amount = Rule.TownDefenseBonus / 100.0
			});

			save.StrengthBonuses.Add(new StrengthBonus {
				description = "City",
				amount = Rule.CityDefenseBonus / 100.0
			});

			save.StrengthBonuses.Add(new StrengthBonus {
				description = "Metropolis",
				amount = Rule.MetropolisDefenseBonus / 100.0
			});
		}

		private SaveUnitPrototype MatchCiv3IndexToImportedUnit(int civ3Index) {
			PRTO[] Prto = biq.Prto ?? defaultBiq.Prto;
			if (civ3Index == -1) return null;
			return save.UnitPrototypes.Where(up => up.name == Prto[civ3Index].Name).First();
		}

		private void ImportBarbarianInfo() {
			RULE Rule = biq?.Rule?[0] ?? defaultBiq.Rule[0];
			PRTO[] Prto = biq?.Prto ?? defaultBiq.Prto;
			BarbarianInfo barbInfo = save.BarbarianInfo;

			barbInfo.basicBarbarianUnit = MatchCiv3IndexToImportedUnit(Rule.BasicBarbarianUnitType)?.name;
			barbInfo.advancedBarbarianUnit = MatchCiv3IndexToImportedUnit(Rule.AdvancedBarbarianUnitType)?.name;
			barbInfo.barbarianSeaUnit = MatchCiv3IndexToImportedUnit(Rule.BarbarianSeaUnitType)?.name;
		}

		private void ImportTechs() {
			BiqData theBiq = biq.Tech is null ? defaultBiq : biq;

			// Pass one: create the techs without prereqs.
			for (int i = 0; i < theBiq.Tech.Length; ++i) {
				TECH t = theBiq.Tech[i];

				SaveTech st = new() {
					id = ids.CreateID("tech"),
					Name = t.Name,
					CivilopediaEntry = t.CivilopediaEntry,
					Cost = t.Cost,
					Flavors = t.Flavors,
					RequiredForEraAdvancement = !t.NotRequiredForEraAdvancement,
					EraCivilopediaName = t.Era == -1 ? "Hidden" : theBiq.Eras[t.Era].CivilopediaEntry,
					SmallIconPath = t.Era == -1 ? "" : pediaIcons.GetTechIconPath(t.CivilopediaEntry) ?? "",
					X = t.X,
					Y = t.Y,
					flags = LoadTechFlags(t).ToHashSet(),
				};
				save.Techs.Add(st);
			}

			// Pass two: set up the prereqs now that we can index into the list
			// of techs.
			for (int i = 0; i < theBiq.Tech.Length; ++i) {
				TECH t = theBiq.Tech[i];
				SaveTech st = save.Techs[i];

				ImportPrerequisites(t, st, save.Techs);
			}

			// Now that we have ids for all the techs, distribute the free techs
			for (int i = 0; i < save.Civilizations.Count; ++i) {
				Civilization sc = save.Civilizations[i];
				RACE race = theBiq.Race[i];

				if (race.FreeTech1 > -1) {
					sc.startingTechs.Add(save.Techs[race.FreeTech1].id);
				}
				if (race.FreeTech2 > -1) {
					sc.startingTechs.Add(save.Techs[race.FreeTech2].id);
				}
				if (race.FreeTech3 > -1) {
					sc.startingTechs.Add(save.Techs[race.FreeTech3].id);
				}
				if (race.FreeTech4 > -1) {
					sc.startingTechs.Add(save.Techs[race.FreeTech4].id);
				}
			}
		}

		internal static void ImportPrerequisites(TECH tech, SaveTech target, List<SaveTech> advances) {
			foreach (int index in new[] { tech.Prerequisite1, tech.Prerequisite2, tech.Prerequisite3, tech.Prerequisite4 }) {
				if (index >= 0) target.Prerequisites.Add(advances[index].id);
			}
		}

		private static IEnumerable<SaveTech.Flag> LoadTechFlags(TECH t) {
			return new[] {
				(t.BonusTechToFirstCivThatResearches, SaveTech.Flag.BonusTechToFirstCivThatResearches),
				(t.EnablesBridges, SaveTech.Flag.EnablesBridges),
				(t.DoublesWealthProduction, SaveTech.Flag.DoublesWealthProduction),
				(t.EnablesDiplomats, SaveTech.Flag.EnablesDiplomats),
				(t.EnablesMapTrading, SaveTech.Flag.EnablesMapTrading),
				(t.EnablesCommunicationTrading, SaveTech.Flag.EnablesCommunicationTrading),
				(t.EnablesRightOfPassage, SaveTech.Flag.EnablesRightOfPassage),
				(t.EnablesMutualProtection, SaveTech.Flag.EnablesMutualProtection),
				(t.EnablesMilitaryAlliances, SaveTech.Flag.EnablesMilitaryAlliances),
				(t.EnablesTradeEmbargoes, SaveTech.Flag.EnablesTradeEmbargoes),
				(t.EnablesTradeOverSea, SaveTech.Flag.EnablesTradeOverSea),
				(t.EnablesTradeOverOcean, SaveTech.Flag.EnablesTradeOverOcean),
				(t.EnablesConscription, SaveTech.Flag.EnablesConscription),
				(t.EnablesIrrigationEverywhere, SaveTech.Flag.EnablesIrrigationEverywhere),
				(t.DoublesWorkerRate, SaveTech.Flag.DoublesWorkerRate),
				(t.RevealsWorldMap, SaveTech.Flag.RevealsWorldMap),
				(t.EnablesPrecisionBombing, SaveTech.Flag.EnablesPrecisionBombing),
				(t.CannotBeTraded, SaveTech.Flag.CannotBeTraded),
				(t.PermitsSacrifice, SaveTech.Flag.PermitsSacrifice),
				(t.EnablesMobilization, SaveTech.Flag.EnablesMobilization),
				(t.DisablesDiseases, SaveTech.Flag.DisablesDiseases),
				(t.EnablesRecycling, SaveTech.Flag.EnablesRecycling),
			}
			.Where(t => t.Item1)
			.Select(t => t.Item2);
		}

		private void ImportCitizenTypes() {
			BiqData theBiq = biq.Ctzn is null ? defaultBiq : biq;

			for (int i = 0; i < theBiq.Ctzn.Length; ++i) {
				CTZN c = theBiq.Ctzn[i];

				CitizenType ct = new() {
					Id = ids.CreateID("CitizenType"),
					IsDefaultCitizen = c.DefaultCitizen == 1,
					SingularName = c.SingularName,
					CivilopediaEntry = c.CivilopediaEntry,
					PluralName = c.PluralName,
					Luxuries = c.Luxuries,
					Research = c.Research,
					Taxes = c.Taxes,
					Corruption = c.Corruption,
					Construction = c.Construction
				};
				if (!ct.IsDefaultCitizen) {
					ct.SpecialistIndex = i;
				}
				if (c.Prerequisite > -1) {
					ct.PrerequisiteTech = save.Techs[c.Prerequisite].id;
				}

				save.CitizenTypes.Add(ct);
			}
		}

		private void ImportTerraforms() {
			BiqData theBiq = biq.Tfrm is null ? defaultBiq : biq;

			for (int i = 0; i < theBiq.Tfrm.Length; ++i) {
				TFRM t = theBiq.Tfrm[i];

				TerraformKey tfKey = ConvertCiv3Order(t.Order, i);

				SaveTerraform tf = new() {
					Id = ids.CreateID("Terraform"),
					Name = t.Name,
					CivilopediaEntry = t.CivilopediaEntry,
					TurnsToComplete = t.TurnsToComplete,
				};

				tf.SetUpByTerraformKey(tfKey);

				if (t.Required > -1) {
					tf.RequiredTech = save.Techs[t.Required].id;
				}
				if (t.RequiredResource1 > -1) {
					tf.RequiredResources.Add(save.Resources[t.RequiredResource1].Key);
				}
				if (t.RequiredResource2 > -1) {
					tf.RequiredResources.Add(save.Resources[t.RequiredResource2].Key);
				}

				save.TerraForms.Add(tf);
				terraformIdByCiv3Key[tfKey] = tf.Id;
			}
		}

		private void SetBonus(string terrainKey, string improvementKey, Tile.YieldType type, int bonus) {
			SaveTerrainImprovement improvement = save.TerrainImprovements.Find(ti => ti.key == improvementKey);

			if (!improvement.bonusYields.TryGetValue(terrainKey, out var yieldDict)) {
				yieldDict = new Dictionary<Tile.YieldType, int>();
				improvement.bonusYields[terrainKey] = yieldDict;
			}

			yieldDict[type] = bonus;
		}

		private void AddYieldBonuses(string terrainKey, int mining, int irrigation, int road) {
			if (mining > 0) {
				SetBonus(terrainKey, MINE, Tile.YieldType.Production, mining);
			}
			if (irrigation > 0) {
				SetBonus(terrainKey, IRRIGATION, Tile.YieldType.Food, irrigation);
			}
			if (road > 0) {
				SetBonus(terrainKey, ROAD, Tile.YieldType.Commerce, road);
				SetBonus(terrainKey, RAILROAD, Tile.YieldType.Commerce, road);
			}
		}

		// Civ3's worker jobs, in the order every BIQ lists them: the editor
		// can change a job but not add or remove one.
		private static readonly TerraformKey[] Civ3Orders = [
			TerraformKey.BuildMine, TerraformKey.Irrigate, TerraformKey.BuildFortress, TerraformKey.BuildRoad,
			TerraformKey.BuildRailroad, TerraformKey.PlantForest, TerraformKey.ClearForest, TerraformKey.ClearWetlands,
			TerraformKey.ClearDamage, TerraformKey.BuildAirfield, TerraformKey.BuildRadarTower, TerraformKey.BuildOutpost,
			TerraformKey.BuildBarricade,
		];

		// The job is named in the language of the Civ3 edition, so a name we
		// don't know (a translated one) is taken by its place in the list.
		private static TerraformKey ConvertCiv3Order(string order, int index) {
			return order switch {
				"Build Mine" => TerraformKey.BuildMine,
				"Irrigate" => TerraformKey.Irrigate,
				"Build Fortress" => TerraformKey.BuildFortress,
				"Build Road" => TerraformKey.BuildRoad,
				"Build Railroad" => TerraformKey.BuildRailroad,
				"Plant Forest" => TerraformKey.PlantForest,
				"Clear Forest" => TerraformKey.ClearForest,
				"Clear Wetlands" => TerraformKey.ClearWetlands,
				"Clear Damage" => TerraformKey.ClearDamage,
				"Build Airfield" => TerraformKey.BuildAirfield,
				"Build Radar Tower" => TerraformKey.BuildRadarTower,
				"Build Outpost" => TerraformKey.BuildOutpost,
				"Build Barricade" or "Build Barricades" => TerraformKey.BuildBarricade,
				_ when index < Civ3Orders.Length => Civ3Orders[index],
				_ => throw new System.IO.InvalidDataException($"Section TFRM: unknown worker job \"{order}\" (number {index})."),
			};
		}

		private static List<RulerTitlePair> RulerTitles(QueryCiv3.Biq.GOVT govt) => new (string male, string female)[] {
				(govt.MaleRulerTitle1, govt.FemaleRulerTitle1), (govt.MaleRulerTitle2, govt.FemaleRulerTitle2),
				(govt.MaleRulerTitle3, govt.FemaleRulerTitle3), (govt.MaleRulerTitle4, govt.FemaleRulerTitle4),
			}.Take(Math.Clamp(govt.RulerTitlePairsUsed, 0, 4))
			.Select(t => new RulerTitlePair { male = t.male?.Trim(), female = t.female?.Trim() })
			.Where(t => !string.IsNullOrEmpty(t.male) || !string.IsNullOrEmpty(t.female)).ToList();

		private void ImportGovernments() {
			BiqData theBiq = biq.Govt is null ? defaultBiq : biq;

			foreach (QueryCiv3.Biq.GOVT govt in theBiq.Govt) {
				Government g = new();
				g.id = ids.CreateID("Government");
				g.name = govt.Name;
				g.civilopediaEntry = govt.CivilopediaEntry;
				if (govt.PrerequisiteTechnology != -1) {
					g.prerequisiteTech = save.Techs[govt.PrerequisiteTechnology].id;
				}
				g.defaultType = govt.DefaultType == 1;
				g.transitionType = govt.TransitionType == 1;
				g.hasTilePenalty = govt.TilePenalty == 1;
				g.hasTradeBonus = govt.TradeBonus == 1;
				g.xenophobic = govt.Xenophobic == 1;
				g.forcedResettlement = govt.ForceResettle == 1;
				g.corruptionType = (Government.CorruptionType)govt.Corruption;
				g.hurryingType = (Government.HurryProductionType)govt.Hurrying;
				g.draftLimit = govt.DraftLimit;
				g.militaryPoliceLimit = govt.MilitaryPoliceLimit;
				g.assimilationChance = govt.AssimilationChance;
				g.workerRate = govt.WorkerRate;
				g.warWeariness = govt.WarWeariness;
				g.immuneToMission = govt.ImmuneTo;
				g.diplomatLevel = Math.Clamp(govt.DiplomatsAre, 0, 3);
				g.spyLevel = Math.Clamp(govt.SpiesAre, 0, 3);
				g.requiresMaintenance = govt.RequiresMaintenance != 0;
				g.scienceRateCap = Math.Clamp(govt.ScienceRateCap, 0, 10);
				g.freeUnits = Math.Max(0, govt.FreeUnits);
				g.allUnitsFree = govt.FreeUnits == -1;
				g.freeUnitsPerTown = govt.FreeUnitsPerTown;
				g.freeUnitsPerCity = govt.FreeUnitsPerCity;
				g.freeUnitsPerMetropolis = govt.FreeUnitsPerMetropolis;
				g.unitCost = govt.UnitCost;
				g.rulerTitles = RulerTitles(govt);

				save.Governments.Add(g);
			}

			// Row: the government ruling the city; column: the government of
			// the resisters' civilization. Checked against the Firaxis account
			// of resistance (CivFanatics, "The Inner Workings of Resistance
			// Revealed"): Democracy over Communism +5, over Anarchy -5.
			if (theBiq.GovtGovt != null) {
				for (int i = 0; i < save.Governments.Count; ++i) {
					for (int j = 0; j < save.Governments.Count; ++j) {
						int modifier = theBiq.GovtGovt[i, j].ResistanceModifier;
						if (modifier != 0) {
							save.Governments[i].resistanceModifiers[save.Governments[j].name] = modifier;
						}
						// Row: the government spreading the propaganda;
						// column: the target's. Despotism has -30 against
						// Democracy and Democracy +30 against Despotism.
						int bribery = theBiq.GovtGovt[i, j].BriberyModifier;
						if (bribery != 0) {
							save.Governments[i].briberyModifiers[save.Governments[j].name] = bribery;
						}
					}
				}
			}
		}

		private void ImportDifficulties() {
			BiqData theBiq = biq.Diff is null ? defaultBiq : biq;

			foreach (QueryCiv3.Biq.DIFF diff in theBiq.Diff) {
				Difficulty d = new();
				d.id = ids.CreateID("Difficulty");
				d.Name = diff.Name;
				d.NumberOfCitizensBornContent = diff.NumberOfCitizensBornContent;
				d.MaxAiGovernmentTransitionTime = diff.MaxGovernmentTransitionTime;
				d.NumberOfAIDefensiveStartingUnits = diff.NumberOfAIDefensiveStartingUnits;
				d.NumberOfAIOffensiveStartingUnits = diff.NumberOfAIOffensiveStartingUnits;
				d.ExtraStartUnit1 = diff.ExtraStartUnit1;
				d.ExtraStartUnit2 = diff.ExtraStartUnit2;
				d.AdditionalFreeUnitSupport = diff.AdditionalFreeSupport;
				d.UnitSupportBonusForEachSettlement = diff.UnitSupportBonusForEachSettlement;
				d.AttackBonusAgainstBarbarians = diff.AttackBonusAgainstBarbarians;
				d.AiCostFactor = diff.CostFactor;
				d.PercentageOfOptimalCities = diff.PercentageOfOptimalCities;
				d.AIToAITradeRate = diff.AIToAITradeRate;
				d.CorruptionPercentage = diff.CorruptionPercentage;
				d.MilitaryLaw = diff.MilitaryLaw;

				save.Difficulties.Add(d);
			}
		}

		private void ImportRules() {
			BiqData theBiq = biq.Rule is null ? defaultBiq : biq;
			RULE rule = theBiq.Rule[0];

			save.Rules.SpaceshipPartRequirements = theBiq.RuleSpaceship?.FirstOrDefault()?.ToArray();
			save.Rules.GoldenAgeDuration = rule.GoldenAgeDuration;
			save.Rules.RiotChancePercent = rule.ChanceOfRioting;
			save.Rules.BuildingDefensiveBonus = rule.BuildingDefensiveBonus;
			save.Rules.CitizenDefensiveBonus = rule.CitizenDefensiveBonus;
			save.Rules.InterceptChance = rule.ChanceToInterceptEnemyAirMissions;
			save.Rules.StealthInterceptChance = rule.ChanceToInterceptEnemyStealthMissions;
			save.Rules.GoldenAgeBonuses = new GoldenAgeBonus { Shields = 1, Commerce = 1 }; // not in the BIQ
			save.Rules.MaximumResearchTime = rule.MaximumResearchTime;
			save.Rules.FutureTechCost = rule.FutureTechCost;
			save.Rules.MinimumResearchTime = rule.MinimumResearchTime;
			save.Rules.MaximumLevel1CitySize = rule.MaximumLevel1CitySize;
			save.Rules.MaximumLevel2CitySize = rule.MaximumLevel2CitySize;
			save.Rules.ShieldValueInGold = rule.ShieldValueInGold;
			save.Rules.ForestValueInShields = rule.ForestValueInShields;
			if (rule.FoodConsumptionPerCitizen > 0)
				save.Rules.FoodPerCitizen = rule.FoodConsumptionPerCitizen;
			save.Rules.CitizenValueInShields = rule.CitizenValueInShields;
			save.Rules.TurnPenaltyForEachHurrySacrifice = rule.TurnPenaltyForEachHurrySacrifice;
			save.Rules.TurnPenaltyForEachDraftedCitizen = rule.TurnPenaltyForEachDraftedCitizen;
			save.Rules.UpgradeCost = rule.UpgradeCost;
			if ((biq.Game ?? defaultBiq.Game) is { Length: > 0 } games && games[0].EruptionPeriod > 0) {
				save.Rules.EruptionPeriod = games[0].EruptionPeriod;
			}
			if ((biq.Game ?? defaultBiq.Game) is { Length: > 0 } cultureGames && cultureGames[0].AllCitiesCultureWin > 0) {
				save.Rules.OneCityCultureWin = cultureGames[0].OneCityCultureWin;
				save.Rules.AllCitiesCultureWin = cultureGames[0].AllCitiesCultureWin;
			}
			if ((biq.Game ?? defaultBiq.Game) is { Length: > 0 } dominationGames
				&& dominationGames[0].DominationTerrain > 0 && dominationGames[0].DominationPopulation > 0) {
				save.Rules.DominationTerrainPercent = dominationGames[0].DominationTerrain;
				save.Rules.DominationPopulationPercent = dominationGames[0].DominationPopulation;
			}
			if ((biq.Game ?? defaultBiq.Game) is { Length: > 0 } eliminationGames && eliminationGames[0].CityEliminationCount > 0) {
				save.Rules.CityEliminationCount = eliminationGames[0].CityEliminationCount;
			}
			if ((biq.Game ?? defaultBiq.Game) is { Length: > 0 } pointGames && pointGames[0].VictoryPointLimit > 0) {
				QueryCiv3.Biq.GAME points = pointGames[0];
				save.Rules.VictoryPointLimit = points.VictoryPointLimit;
				save.Rules.WonderVictoryPoints = points.WonderCost;
				save.Rules.UnitKillVictoryPoints = points.DefeatingOpposingUnitCost;
				save.Rules.AdvanceVictoryPoints = points.AdvancementCost;
				save.Rules.CityConquestVictoryPoints = points.CityConquestPopulation;
				save.Rules.VictoryLocationPoints = points.VictoryPointScoring;
			}
			if (biq.Game is { Length: > 0 } objectives) {
				var scenario = objectives[0];
				save.Rules.RetainCultureOnCapture = scenario.RetainCulture != 0;
				save.Rules.FlagGold = Math.Max(0, scenario.GoldForCapture);
				save.Rules.FlagPoints = Math.Max(0, scenario.CapturingSpecialUnit);
				save.Rules.CaptureAnyFlag = scenario.CaptureAnyFlag != 0;
				save.Rules.RespawnFlags = scenario.RespawnFlagUnits != 0;
				if (rule.FlagUnitType >= 0 && rule.FlagUnitType < theBiq.Prto.Length && theBiq.Prto[rule.FlagUnitType].AIFlag)
					save.Rules.FlagUnit = theBiq.Prto[rule.FlagUnitType].Name;
			}
			if (biq.Game is { Length: > 0 } plagueGames && plagueGames[0].PermitPlagues != 0) {
				var disaster = plagueGames[0];
				save.Plague = new ScenarioPlague {
					Name = disaster.PlagueName, EarliestStart = disaster.PlagueEarliestStart,
					Variance = disaster.PlagueVartiation, Duration = disaster.PlagueDuration,
					Strength = disaster.PlagueStrength, GracePeriod = disaster.PlagueGracePeriod,
					MaxOccurrences = disaster.PlagueMaxOccurance
				};
			}
			save.GameDifficulty = save.Difficulties[rule.DefaultDifficultyLevel];
			save.Rules.AiCorruptionDifficulty = rule.DefaultDifficultyLevel;
			if (rule.StartUnitType1 >= 0) {
				save.Rules.StartUnitType1 = theBiq.Prto[rule.StartUnitType1].Name;
			}
			if (rule.StartUnitType2 >= 0) {
				save.Rules.StartUnitType2 = theBiq.Prto[rule.StartUnitType2].Name;
			}
			if (rule.Scout >= 0) {
				save.Rules.ScoutUnitType = theBiq.Prto[rule.Scout].Name;
			}
			save.Rules.MaxRankOfWorkableTiles = 2;
			save.Rules.DefaultDealDuration = 20;
			save.Rules.ShieldCostPerGold = rule.ShieldsCostPerGold;
			save.Rules.MinimumPopulationForWeLoveTheKing = rule.MinimumPopulationForWeLoveTheKing;
			save.Rules.ShieldRateForDisbanding = 0.25f;
			save.Rules.AllowLesserUnitProduction = false;
			save.Rules.RadarTileVisibility = 2;
			save.Rules.CitiesNeededToSupportAnArmy = rule.CitiesNeededToSupportAnArmy;
			save.Rules.StartingTreasury = rule.StartingTreasury;
			if (rule.BattleCreatedUnit >= 0) {
				save.Rules.BattleCreatedUnit = theBiq.Prto[rule.BattleCreatedUnit].Name;
			}
			if (rule.BuildArmyUnit >= 0) {
				save.Rules.BuildArmyUnit = theBiq.Prto[rule.BuildArmyUnit].Name;
			}
			if (rule.Slave >= 0 && rule.Slave < theBiq.Prto.Length) {
				save.Rules.SlaveUnit = theBiq.Prto[rule.Slave].Name;
			}
			if (theBiq.Game is { Length: > 0 }) {
				save.Rules.AllowScientificLeaders = theBiq.Game[0].AllowScientificLeaders;
			}

			BiqData espnBiq = biq.Espn is null ? defaultBiq : biq;
			if (espnBiq.Espn is { Length: > 0 }) {
				save.Rules.EspionageMissions = espnBiq.Espn
					.Select(e => new EspionageMissionRule { baseCost = e.BaseCost, byDiplomat = e.Diplomat, bySpy = e.Spy })
					.ToList();
			}

			BiqData cultBiq = biq.Cult is null ? defaultBiq : biq;
			if (cultBiq.Cult is { Length: > 0 }) {
				save.Rules.CulturalOpinions = cultBiq.Cult
					.Select(c => new CulturalOpinion {
						name = c.Name,
						ratioNumerator = c.CultureRatioNumerator,
						ratioDenominator = c.CultureRatioDenominator,
						initialResistanceChance = c.InitialResistanceChance,
						continuedResistanceChance = c.ContinuedResistanceChance,
						propagandaChance = c.ChanceOfSuccessfulPropaganda,
					})
					.OrderByDescending(o => (double)o.ratioNumerator / o.ratioDenominator)
					.ToList();
			}
		}

		private static void SetWorldWrap(SavData civ3Save, SaveGame save) {
			if (civ3Save is not null && civ3Save.Wrld.Height > 0 && civ3Save.Wrld.Width > 0) {
				save.Map.wrapHorizontally = civ3Save.Wrld.XWrapping;
				save.Map.wrapVertically = civ3Save.Wrld.YWrapping;
			}
		}

		private static void SetBarbarianActivity(SavData civ3Save, SaveGame save) {
			if (civ3Save?.Wrld is not null) {
				save.BarbarianInfo.barbarianActivity = (BarbarianActivity)civ3Save.Wrld.ActualBarbarians;
			}
		}

		private static void SetWorldCharacteristics(SavData civ3Save, SaveGame save) {
			if (civ3Save?.Wrld is not null) {
				QueryCiv3.Sav.WRLD wrld = civ3Save.Wrld;
				SetWorldCharacteristics(save, civ3Save.Bic.Wsiz[wrld.WsizID],
					wrld.ActualLandform, wrld.ActualOceanCoverage, wrld.ActualClimate,
					wrld.ActualTemperature, wrld.ActualAge);
			}
		}

		private static void SetWorldCharacteristics(BiqData biq, SaveGame save) {
			if (biq?.Wchr is not null && biq.Wchr.Length > 0) {
				QueryCiv3.Biq.WCHR wchr = biq.Wchr[0];
				SetWorldCharacteristics(save, biq.Wsiz[wchr.WorldSize],
					wchr.ActualLandform, wchr.ActualOceanCoverage, wchr.ActualClimate,
					wchr.ActualTemperature, wchr.ActualAge);
			}
		}

		private static void SetWorldCharacteristics(SaveGame save, QueryCiv3.Biq.WSIZ size,
				int landform, int oceanCoverage, int climate, int temperature, int age) {
			save.WorldCharacteristics = new WorldCharacteristics {
				worldSize = ToWorldSize(size),
				landform = (WorldCharacteristics.Landform)landform,
				oceanCoverage = ToOceanCoverage(oceanCoverage),
				climate = (WorldCharacteristics.Climate)climate,
				temperature = (WorldCharacteristics.Temperature)temperature,
				age = (WorldCharacteristics.Age)age,
			};
		}

		private static WorldSize ToWorldSize(QueryCiv3.Biq.WSIZ size) {
			return new WorldSize {
				name = size.Name,
				width = size.Width,
				height = size.Height,
				optimalNumberOfCities = size.OptimalNumberOfCities,
				techRate = size.TechRate,
				distanceBetweenCivs = size.DistanceBetweenCivs,
				numberOfCivs = size.NumberOfCivs,
			};
		}

		private static WorldCharacteristics.OceanCoverage ToOceanCoverage(int value) {
			return value switch {
				0 => WorldCharacteristics.OceanCoverage.Percent_80,
				1 => WorldCharacteristics.OceanCoverage.Percent_70,
				2 => WorldCharacteristics.OceanCoverage.Percent_60,
				_ => WorldCharacteristics.OceanCoverage.Percent_70,
			};
		}

		private static void SetWorldWrap(BiqData biq, SaveGame save) {
			if (biq is not null && biq.Wmap is not null && biq.Wmap.Length > 0) {
				save.Map.wrapHorizontally = biq.Wmap[0].XWrapping;
				save.Map.wrapVertically = biq.Wmap[0].YWrapping;
			}
		}

		private static void SetMapDimensions(SavData civ3Save, SaveGame save) {
			if (civ3Save is not null && civ3Save.Wrld.Height > 0 && civ3Save.Wrld.Width > 0) {
				save.Map.tilesTall = civ3Save.Wrld.Height;
				save.Map.tilesWide = civ3Save.Wrld.Width;
				save.Map.techRate = civ3Save.Bic.Wsiz[civ3Save.Wrld.WsizID].TechRate;
				save.Map.optimalNumberOfCities = civ3Save.Bic.Wsiz[civ3Save.Wrld.WsizID].OptimalNumberOfCities;
			}
		}

		private static void SetMapDimensions(BiqData biq, SaveGame save) {
			if (biq is not null && biq.Wmap is not null && biq.Wmap.Length > 0) {
				save.Map.tilesTall = biq.Wmap[0].Height;
				save.Map.tilesWide = biq.Wmap[0].Width;
				save.Map.techRate = biq.Wsiz[biq.Wchr[0].WorldSize].TechRate;
				save.Map.optimalNumberOfCities = biq.Wsiz[biq.Wchr[0].WorldSize].OptimalNumberOfCities;
			}
		}

		// The position of citizens is encoded in a single byte as positions in
		// a spiral around the city, starting with the NE tile and going
		// clockwise. After the inner spiral, it continues with the top of the
		// NE outer spiral. Here's a crude ASCII diagram of this.
		//
		//                      <   8  >
		//                  <   7  ><   1  >
		//              <   6  >< City ><   2  >
		//                  <   5  ><   3  >
		//                      <   4  >
		//
		//                  <  20  ><  9  >
		//              <  19  >        <  10  >
		//          <  18  >                <  11 >
		//                      < City >
		//          <  17  >                <  12  >
		//              <  16  >        <  13  >
		//                  <  15  ><  14  >
		private static TileLocation GetTileFromSpiral(TileLocation start, int spiral) {
			return spiral switch {
				// Inner circle.
				1 => Tile.NeighborCoordinate(start, TileDirection.NORTHEAST),
				2 => Tile.NeighborCoordinate(start, TileDirection.EAST),
				3 => Tile.NeighborCoordinate(start, TileDirection.SOUTHEAST),
				4 => Tile.NeighborCoordinate(start, TileDirection.SOUTH),
				5 => Tile.NeighborCoordinate(start, TileDirection.SOUTHWEST),
				6 => Tile.NeighborCoordinate(start, TileDirection.WEST),
				7 => Tile.NeighborCoordinate(start, TileDirection.NORTHWEST),
				8 => Tile.NeighborCoordinate(start, TileDirection.NORTH),

				// Outer circle, to the NE
				9 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.NORTHEAST), TileDirection.NORTH),
				10 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.NORTHEAST), TileDirection.NORTHEAST),
				11 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.NORTHEAST), TileDirection.EAST),

				// Outer circle, to the SE
				12 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.SOUTHEAST), TileDirection.EAST),
				13 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.SOUTHEAST), TileDirection.SOUTHEAST),
				14 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.SOUTHEAST), TileDirection.SOUTH),

				// Outer circle, to the SW
				15 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.SOUTHWEST), TileDirection.SOUTH),
				16 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.SOUTHWEST), TileDirection.SOUTHWEST),
				17 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.SOUTHWEST), TileDirection.WEST),

				// Outer circle, to the NW
				18 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.NORTHWEST), TileDirection.WEST),
				19 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.NORTHWEST), TileDirection.NORTHWEST),
				20 => Tile.NeighborCoordinate(Tile.NeighborCoordinate(start, TileDirection.NORTHWEST), TileDirection.NORTH),

				_ => throw new ArgumentOutOfRangeException("Invalid spiral value" + spiral),
			};
		}

		// A handy utility for trying to reverse engineer various structs when
		// comparing SAV files.
		private void DumpObject(string label, object o) {
			Console.WriteLine(label);
			foreach (System.Reflection.PropertyInfo propertyInfo in o.GetType().GetProperties(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)) {
				Console.WriteLine($"\t{propertyInfo.Name}={propertyInfo.GetValue(o)}");
			}
			foreach (System.Reflection.MethodInfo method in o.GetType().GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)) {
				// Print the common case of methods returning lists with no argments
				if (typeof(List<int>).IsAssignableFrom(method.ReturnType) && method.ReturnType != typeof(string)) {
					List<int> result = (List<int>)method.Invoke(o, null);
					Console.WriteLine($"\t{method.Name}=" + string.Join(", ", result));
				}
			}
			foreach (System.Reflection.FieldInfo fieldInfo in o.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)) {
				Console.WriteLine($"\t{fieldInfo.Name}={fieldInfo.GetValue(o)}");
			}
		}
	}
}
