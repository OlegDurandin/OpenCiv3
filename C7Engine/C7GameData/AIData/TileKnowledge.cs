using System.Collections.Generic;
using System.Linq;
using C7Engine;
using Serilog;

namespace C7GameData {
	public class TileKnowledge {
		private static ILogger log = Log.ForContext<TileKnowledge>();
		private readonly Player _player;

		public TileKnowledge(Player player) {
			_player = player;
		}

		public HashSet<Tile> knownTiles { get; private set; } = new();
		private Dictionary<ID, ICollection<string>> knownTerrainImprovements { get; set; } = new();
		public IReadOnlyDictionary<ID, ICollection<string>> KnownTerrainImprovements => knownTerrainImprovements;
		public HashSet<Tile> borderTiles { get; private set; } = new();
		private readonly HashSet<Tile> visible = new();
		private bool batchingMoves;
		private bool sightPending;
		public HashSet<Tile> activeTiles {
			get {
				if (sightPending) RecomputeActiveTiles();
				return visible;
			}
		}

		// During an AI movement phase, several steps may pass before
		// anyone asks what this player sees. Discoveries and map memory
		// still update at every step. Flush before any visibility query
		// and when returning control, including an early exit.
		internal System.IDisposable BatchAiMoves() => new SightBatch(this);

		private sealed class SightBatch : System.IDisposable {
			private readonly TileKnowledge knowledge;
			internal SightBatch(TileKnowledge knowledge) {
				this.knowledge = knowledge;
				knowledge.batchingMoves = true;
			}
			public void Dispose() {
				knowledge.batchingMoves = false;
				if (knowledge.sightPending) knowledge.RecomputeActiveTiles();
			}
		}

		// Has this player explored all known ocean tiles?
		// TODO: this should be split out for coast/ocean
		public bool fullyExploredOceans = false;

		// The set of tiles this player currently has explorers headed towards.
		public HashSet<Tile> aiExplorationTargets = new();

		// Satellites reveal terrain, not enemy sight or live reconnaissance.
		internal void RevealWorld(IEnumerable<Tile> tiles) {
			int count = knownTiles.Count;
			knownTiles.UnionWith(tiles);
			if (knownTiles.Count != count) EngineStorage.gameData?.InvalidateCachedTradeNetwork();
			borderTiles.Clear();
			aiExplorationTargets.Clear();
		}

		public void AddTilesToKnown(IEnumerable<Tile> tiles, bool recomputeActiveTiles) {
			foreach (Tile tile in tiles)
				AddTileToKnown(tile, false);

			if (recomputeActiveTiles) {
				RecomputeActiveTiles();
			}
		}

		internal void ObserveBorder(Tile location, HashSet<Tile> seen) {
			Remember(location);
			borderTiles.Remove(location);
			// Keep the normal line of sight for sentries, radar and outposts.
			if (_player.HasUnitsOnTile(location) || location.IsOutpostOf(_player)) {
				foreach (var tile in GetTilesVisibleFrom(location))
					if (seen.Add(tile)) Discover(tile);
			} else if (location.IsOwnedByPlayer(_player)) {
				foreach (var tile in location.neighbors.Values)
					if (seen.Add(tile)) Discover(tile);
			}
		}

		public void AddTileToKnown(Tile location, bool recomputeActiveTiles) {
			Remember(location);
			borderTiles.Remove(location);

			// Crude benchmarking tool for GetTilesVisibleToUnit, which can be
			// a hot function when profiling.
			// {
			// 	Stopwatch stopwatch = new Stopwatch();
			// 	stopwatch.Start();
			//
			// 	for (int i = 0; i < 10000; ++i) {
			// 		foreach (Tile t in GetTilesVisibleFrom(location)) {
			// 			knownTiles.Add(t);
			// 		}
			// 	}
			//
			// 	System.Console.WriteLine($"10k runs took: {stopwatch.ElapsedMilliseconds} milliseconds");
			// }

			foreach (Tile t in GetTilesVisibleFrom(location))
				Discover(t);

			if (recomputeActiveTiles) {
				if (batchingMoves) sightPending = true;
				else RecomputeActiveTiles();
			}
		}

		private bool Remember(Tile tile) {
			if (!knownTiles.Add(tile)) return false;
			if (EngineStorage.gameData is GameData game && game.map == tile.map && Tile.IsTileValid(tile) && tile.IsWater())
				game.InvalidateCachedTradeNetwork();
			return true;
		}

		private void Discover(Tile tile) {
			Remember(tile);
			borderTiles.Remove(tile);
			TileSeen(tile);
			foreach (Tile border in tile.neighbors.Values)
				if (border != Tile.NONE && !knownTiles.Contains(border))
					borderTiles.Add(border);
		}

		// Learns the given tiles from another civ's map, with the terrain
		// improvements that civ knows of there.
		public void LearnTilesFrom(TileKnowledge other, IEnumerable<Tile> tiles) {
			foreach (Tile tile in tiles) {
				if (!Remember(tile)) {
					continue;
				}
				borderTiles.Remove(tile);
				if (other.knownTerrainImprovements.TryGetValue(tile.Id, out ICollection<string> improvements)) {
					SetImprovementsForTile(tile.Id, improvements);
				}
				foreach (Tile border in tile.neighbors.Values) {
					if (border != Tile.NONE && !knownTiles.Contains(border)) {
						borderTiles.Add(border);
					}
				}
			}
			RecomputeActiveTiles();
		}

		public List<Tile> GetTilesVisibleFrom(Tile location) {
			List<Tile> tiles = GetTilesVisibleFromUnitsOrBorders(location);
			// An outpost of ours sees farther than anything (see Installations).
			if (location.IsOutpostOf(_player)) {
				tiles = tiles.Union(Installations.SeenFromOutpost(_player, location)).ToList();
			}
			return tiles;
		}

		private List<Tile> GetTilesVisibleFromUnitsOrBorders(Tile location) {
			if (_player.HasUnitsOnTile(location)) {
				return GetTilesVisibleToUnit(location);
			}

			List<Tile> tiles = new List<Tile>();
			if (!_player.HasUnitsOnTile(location) && location.IsOwnedByPlayer(_player)) {
				// A tile within a city's borders and all of its neighbors are active.
				// A unit's visibility might be going further than that of a city,
				// so we don't need to calculate this here.
				foreach (var neighbor in location.neighbors.Values) {
					tiles.Add(neighbor);
				}
			}

			return tiles;
		}

		public List<Tile> GetTilesVisibleToUnits(IEnumerable<Tile> unitTiles) {
			return unitTiles.SelectMany(GetTilesVisibleToUnit).Distinct().ToList();
		}

		public List<Tile> GetTilesVisibleToUnit(Tile unitLocation) {
			HashSet<Tile> result = [];
			AddUnitSight(unitLocation, result);
			return [.. result];
		}

		private static void AddUnitSight(Tile unitLocation, HashSet<Tile> result) {
			// TODO: Make visibility configurable in game rules
			// Space for current tile, 8 inner ring tiles, 16 outer ring tiles
			result.Add(unitLocation);
			int unitHeight = unitLocation.overlayTerrainType.height;

			var rules = EngineStorage.gameData.rules;

			// Units with radar can see X (2 in OG game, configurable here) tiles away, regardless of terrain.
			// They also don't need to be the "top" unit on the tile, if they exist on the tile, they boost visibility.
			// TODO: currently this checks for any unit on the tile with radar, not if it's the player's
			var anyRadarUnits = unitLocation.unitsOnTile.Any(u => u.unitType.hasRadar);
			if (anyRadarUnits) {
				result.UnionWith(unitLocation.GetTilesWithinTileSquare(rules.RadarTileVisibility).Where(Tile.IsTileValid));
				return;
			}

			foreach (var (innerTileDirection, innerRingNeighbor) in unitLocation.neighbors) {
				if (innerRingNeighbor == Tile.NONE) {
					continue;
				}
				result.Add(innerRingNeighbor);
				int innerHeight = innerRingNeighbor.overlayTerrainType.height;

				foreach (var (outerTileDirection, outerRingNeighbor) in innerRingNeighbor.neighbors) {
					// Say we have the following. We are standing on the XX tile
					// and need to figure out which tiles we can see. We can see
					// the hill directly to our SW, because we're next to it.
					// We can see the hill that is S+SW of us, because it's
					// diagonal to us and we can see tiles of height 2 from 2
					// tiles away. We can't see the hill that is SW+SW of us
					// because we are blocked. To implement this we need to
					// prevent 90 degree "turns", which we handle by ensuring
					// the innerTileDirection+outerTileDirection combo is never
					// a combination of two N/S/E/W dirs (except for when they are the same).
					//
					//                      <  ..  >
					//                  <  ..  ><  XX  >
					//              <  ..  >< Hill ><  gg  >
					//                  < Hill ><  gg  >
					//                      < Hill >

					// N->N, S->S, W->W, E->E, etc
					var hasDirectLineOfSight = ((int)innerTileDirection == (int)outerTileDirection);

					if (!hasDirectLineOfSight && (((int)innerTileDirection) % 2 == 0 && ((int)outerTileDirection) % 2 == 0)) {
						continue;
					}

					if (outerRingNeighbor == Tile.NONE) {
						continue;
					}
					int outerHeight = outerRingNeighbor.overlayTerrainType.height;

					// Water tiles provide us with a boost in visibility,
					// so we can see water & land tiles that are further away from a water tile,
					// but land tiles "block" any tiles that are in their line of sight

					if ((outerRingNeighbor.IsWater() && !innerRingNeighbor.IsLand())) {
						result.Add(outerRingNeighbor);
						continue;
					}

					if ((outerRingNeighbor.IsLand() && innerRingNeighbor.IsWater())) {
						result.Add(outerRingNeighbor);
						continue;
					}

					// Tiles with a height of at least 2 are visible from 2 tiles
					// away as long as the tile in between is 2 less than the
					// outer tile (so you can see mountains over hills, but
					// not hills over forest).
					if (outerHeight >= 2 && innerHeight + 2 <= outerHeight) {
						result.Add(outerRingNeighbor);
						continue;
					}

					// You can also see tiles whose height is 2 lower than where
					// you are standing, as long as the tile in the middle has
					// height at least 2 lower than you.
					if (outerHeight + 1 <= unitHeight && innerHeight + 2 <= unitHeight) {
						result.Add(outerRingNeighbor);
						continue;
					}
				}
			}
		}

		public bool isTileKnown(Tile t) {
			return knownTiles.Contains(t);
		}

		public bool isActiveTile(Tile t) {
			if (t == Tile.NONE) {
				return false;
			}
			return activeTiles.Contains(t);
		}

		/**
		 * Returns a copy of the list of known tiles.
		 * This prevents external modifications.
		 **/
		public List<Tile> AllKnownTiles() {
			List<Tile> list = new List<Tile>();
			foreach (Tile t in knownTiles) {
				list.Add(t);
			}
			return list;
		}

		// Recon lasts through other missions and unit movement until the
		// observing player's turn ends. The charted terrain stays known.
		internal readonly HashSet<Tile> reconTiles = new();

		internal void RevealByAir(IEnumerable<Tile> area) {
			foreach (var tile in area) {
				reconTiles.Add(tile);
				AddTileToKnown(tile, false);
				TileSeen(tile);
			}
			RecomputeActiveTiles();
		}

		internal void EndRecon() {
			if (reconTiles.Count == 0) return;
			reconTiles.Clear();
			RecomputeActiveTiles();
		}

		// An AI turn may rebuild sight once per unit. Most known squares
		// contribute nothing. Preserve the discovery order used by AI tie
		// breaks and accumulate directly into the existing set.
		public void RecomputeActiveTiles() {
			sightPending = false;
			visible.Clear();
			visible.UnionWith(reconTiles);
			foreach (Tile tile in knownTiles) {
				bool occupied = false;
				foreach (var unit in tile.unitsOnTile) {
					if (unit.owner != _player) continue;
					occupied = true;
					break;
				}
				if (occupied) {
					AddUnitSight(tile, visible);
				} else if (tile.IsOwnedByPlayer(_player)) {
					foreach (Tile neighbor in tile.neighbors.Values)
						visible.Add(neighbor);
				}
				// Avoid looking up overlays on every tile of the explored map.
				if (tile.outpostOwner == _player.id && tile.IsOutpostOf(_player))
					visible.UnionWith(Installations.SeenFromOutpost(_player, tile));
			}
		}

		public void FromSerializedImprovementsData(Dictionary<string, List<string>> serialisedImprovements) {
			foreach ((string id, List<string> improvements) in serialisedImprovements) {
				var tileId = ID.FromString(id);
				SetImprovementsForTile(tileId, improvements);
			}
		}

		public void TileSeen(Tile tile) {
			SetImprovementsForTile(tile.Id, tile.overlays.GetImprovements().Select(ti => ti.key).ToList());
		}

		private void SetImprovementsForTile(ID tileId, IEnumerable<string> improvements) {
			knownTerrainImprovements[tileId] = improvements.ToList();
		}

		public void MaybeRemoveTerrainImprovement(ID id, string improvementKey) {
			if (knownTerrainImprovements.ContainsKey(id)) {
				knownTerrainImprovements[id].Remove(improvementKey);
				if (knownTerrainImprovements[id].Count == 0) {
					knownTerrainImprovements.Remove(id);
				}
			}
		}

		public bool KnowsAboutOverlay(Tile tile, string overlayKey) {
			return knownTerrainImprovements.TryGetValue(tile.Id, out ICollection<string> knownOverlays)
				   && knownOverlays.Contains(overlayKey);
		}

		public List<Tile> OwnedTiles() {
			return knownTiles.Where(t => t.OwningPlayer() == _player).ToList();
		}

		public List<Tile> DominationTiles() {
			return OwnedTiles().Where(t => t.IsCountedForDomination()).ToList();
		}

		public List<Tile> ScoreTiles() {
			return OwnedTiles().Where(t => t.IsCountedForScore()).ToList();
		}
	}
}
