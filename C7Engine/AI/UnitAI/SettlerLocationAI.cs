using System;
using C7GameData;
using System.Collections.Generic;
using System.Linq;

namespace C7Engine {
	public class SettlerLocationAI {
		private static readonly Serilog.ILogger Log = Serilog.Log.ForContext<SettlerLocationAI>();

		//Figures out where to plant Settlers.
		public static Tile FindSettlerLocation(Tile start, Player player, HashSet<Tile> excludedTiles = null) {
			Dictionary<Tile, float> scores = GetScoredSettlerCandidates(start, player, excludedTiles);
			if (scores.Count == 0 || scores.Values.Max() <= 0) {
				return Tile.NONE;   //nowhere to settle
			}

			Tile result = scores.MaxBy(t => t.Value).Key;
			return result;
		}

		public static Dictionary<Tile, float> GetScoredSettlerCandidates(Tile start, Player player, HashSet<Tile> excludedTiles = null) {
			var candidates = player.tileKnowledge.knownTiles.Where(t => t.continent == start.continent && !IsInvalidCityLocation(t));
			return AssignTileScores(start, player, candidates, player.units.FindAll(u => u.unitType.isSettler), excludedTiles);
		}

		internal static bool OpenCoast(Player player, Tile site) =>
			Tile.IsTileValid(site) && player.tileKnowledge.isTileKnown(site) && site.IsLand()
			&& site.NeighborsOcean() && site.IsAllowCities() && site.OwningPlayer() == null
			&& !IsInvalidCityLocation(site) && (!player.tileKnowledge.isActiveTile(site)
				|| !site.UnitsVisibleTo(player).Any(u => u.owner != player));

		internal static Dictionary<Tile, float> OverseasSites(Tile port, Player player) {
			var candidates = player.tileKnowledge.knownTiles.Where(t => t.continent != port.continent && OpenCoast(player, t));
			return AssignTileScores(port, player, candidates, player.units.FindAll(u => u.unitType.isSettler), null);
		}

		private static Dictionary<Tile, float> AssignTileScores(Tile startTile, Player player, IEnumerable<Tile> candidates, List<MapUnit> playerSettlers, HashSet<Tile> excludedTiles = null) {
			// Only tiles the settler failed to reach (issue #213) are excluded.
			if (OperatingSystem.IsIOS()) {
				var reserved = ReservedSites(playerSettlers);
				candidates = candidates.Where(t => t.IsAllowCities() && !reserved.Contains(t)
					&& (excludedTiles == null || !excludedTiles.Contains(t)));
				// Overlapping sites share the same Tile objects. Reuse those
				// as keys instead of formatting coordinates on every lookup.
				return ScoreSites(startTile, player, candidates, static t => t);
			}
			candidates = candidates.Where(t => !SettlerAlreadyMovingTowardsTile(t, playerSettlers) && t.IsAllowCities() && (excludedTiles == null || !excludedTiles.Contains(t)));
			return ScoreSites(startTile, player, candidates, static t => $"Tile_{t.XCoordinate}_{t.YCoordinate}");
		}

		// After loading a save, consecutive unescorted settlers often need
		// new plans. Only the terrain part of their scores can be shared.
		internal sealed class WaitingSettlers(Player player) {
			private readonly Dictionary<int, Dictionary<Tile, float>> continents = new();
			private int knownCount;

			internal IEnumerable<KeyValuePair<Tile, float>> Available(Tile start, HashSet<Tile> reachable = null) {
				var known = player.tileKnowledge.knownTiles;
				if (knownCount != known.Count) {
					continents.Clear();
					knownCount = known.Count;
				}
				if (!continents.TryGetValue(start.continent, out var scores)) {
					var sites = known.Where(t => t.continent == start.continent && t.IsAllowCities() && !IsInvalidCityLocation(t));
					scores = ScoreSites(start, player, sites, static t => t, beforeDistance: true);
					continents.Add(start.continent, scores);
				}

				// Recheck reservations in discovery order for every unit. A new
				// order can reserve a site or release a previous landing target.
				var reserved = ReservedSites(player.units.FindAll(u => u.unitType.isSettler));
				foreach (var (site, value) in scores) {
					if (reserved.Contains(site) || reachable != null && !reachable.Contains(site)
							|| site.OwningPlayer() is Player owner && owner != player) continue;
					float score = AdjustForDistance(start, site, player, value);
					if (score > 0) yield return new(site, score);
				}
			}

			internal Tile Find(Tile start, HashSet<Tile> reachable = null) {
				Tile best = Tile.NONE;
				float highest = 0;
				foreach (var (site, score) in Available(start, reachable)) {
					if (score > highest) {
						best = site;
						highest = score;
					}
				}
				return best;
			}
		}

		private static Dictionary<Tile, float> ScoreSites<TKey>(Tile startTile, Player player, IEnumerable<Tile> candidates,
				Func<Tile, TKey> keyOf, bool beforeDistance = false) {
			Dictionary<Tile, float> scores = new();
			var memo = new Dictionary<TKey, float>();
			foreach (Tile t in candidates) {
				float score = GetTileYieldScore(t, player, memo, keyOf(t));

				// Consider all tiles within the BFC for total score.
				// Score contribution decreases linearly with distance, by 1/R with each step:
				// e.g., with four ranks of workable tiles, R=4:
				//	  city | 100% | 75% | 50% | 25% | 0% | 0% | ..
				var maxRank = player.rules.MaxRankOfWorkableTiles;
				foreach (Tile workable in t.GetTilesWithinRankDistance(maxRank)) {
					// Charting a coastline does not reveal the yields of the island's interior.
					if (workable == Tile.NONE || (t.continent != startTile.continent && !player.HasExploredTile(workable)))
						continue;
					var rank = t.RankDistanceTo(workable);
					if (rank <= 0)
						continue;
					var adjustment = Math.Max(0, (maxRank - rank + 1f) / maxRank);
					score += GetTileYieldScore(workable, player, memo, keyOf(workable)) * adjustment;
				}

				//Prefer hills for defense, and coast for boats and such.
				if (t.baseTerrainType.Key == "hills") {
					score += player.civilization.Adjustments.HillsBonus;
				}
				if (t.NeighborsWater()) {
					score += player.civilization.Adjustments.WaterBonus;
				}

				// Let defensibility play a role
				score += (float)t.baseTerrainType.defenseBonus.amount * 20.0f;

				if (!beforeDistance)
					score = AdjustForDistance(startTile, t, player, score);
				if (beforeDistance || score > 0)
					scores[t] = score;
			}
			return scores;
		}

		private static float AdjustForDistance(Tile start, Tile site, Player player, float score) {
			int distance = start.DistanceTo(site);
			if (distance <= player.civilization.Adjustments.DistancePenaltyRadius) return score;
			float adjusted = score + player.civilization.Adjustments.DistancePenalty * distance;
			// Distance alone cannot eliminate an otherwise viable site.
			return score > 0 && adjusted <= 0 ? 1 : adjusted;
		}

		private static float GetTileYieldScore<TKey>(Tile t, Player owner, Dictionary<TKey, float> memo, TKey key) {
			if (memo.TryGetValue(key, out var value))
				return value;

			float score = owner.civilization.Adjustments.FoodYieldBonus * t.FoodYield(owner).yield;
			score += owner.civilization.Adjustments.ProductionYieldBonus * t.ProductionYield(owner).yield;
			score += owner.civilization.Adjustments.CommerceYieldBonus * t.CommerceYield(owner).yield;
			if (owner.KnowsAboutResource(t.Resource)) {
				if (t.Resource.Category == ResourceCategory.STRATEGIC) {
					score += owner.civilization.Adjustments.StrategicResourceBonus;
				} else if (t.Resource.Category == ResourceCategory.LUXURY) {
					score += owner.civilization.Adjustments.LuxuryResourceBonus;
				}
			}

			memo[key] = score;
			return score;
		}

		// Build the exclusion set once per search on iPad. A reserved landing
		// uses straight-line distance. An inland order follows land neighbors.
		internal static HashSet<Tile> ReservedSites(List<MapUnit> settlers) {
			HashSet<Tile> result = [];
			foreach (var settler in settlers) {
				if (settler.settlementTarget is Tile site && Tile.IsTileValid(site))
					result.UnionWith(site.GetTilesWithinTileSquare(2));
				if (settler.currentAI is not SettlerAI plan || !Tile.IsTileValid(plan.data?.destination)) continue;
				Tile destination = plan.data.destination;
				result.Add(destination);
				foreach (var neighbor in destination.GetLandNeighbors()) {
					result.Add(neighbor);
					result.UnionWith(neighbor.GetLandNeighbors());
				}
			}
			return result;
		}

		internal static bool IsInvalidCityLocation(Tile tile) {
			if (tile == Tile.NONE || tile.HasCity())
				return true;
			foreach (Tile neighbor in tile.neighbors.Values) {
				if (neighbor.HasCity()) {
					return true;
				}
				foreach (Tile neighborOfNeighbor in neighbor.neighbors.Values) {
					if (neighborOfNeighbor.HasCity()) {
						return true;
					}
				}
			}

			return false;
		}

		/// <summary>
		/// Returns true if one of the settlers in the list (which should be the list of the current AI's settlers) is
		/// already heading to a tile near the requested tile.
		/// Does not return true if only another AI's settlers are headed there, as the AI shouldn't know the other
		/// AI's plans.
		/// </summary>
		/// <param name="tile">The tile under consideration for a future city.</param>
		/// <param name="playerSettlers">The settlers owned by the AI considering building a city.</param>
		/// <returns></returns>
		private static bool SettlerAlreadyMovingTowardsTile(Tile tile, List<MapUnit> playerSettlers) {
			foreach (MapUnit otherSettler in playerSettlers) {
				if (otherSettler.settlementTarget is Tile reserved && reserved.DistanceTo(tile) <= 2)
					return true;
				if (otherSettler.currentAI is SettlerAI otherSettlerAI) {
					Tile otherDestination = ((SettlerAI)(otherSettler.currentAI)).data.destination;
					if (otherDestination == tile) {
						return true;
					}
					if (otherDestination.GetLandNeighbors().Exists(innerRingTile => innerRingTile == tile)) {
						return true;
					}
					foreach (Tile innerRingTile in otherDestination.GetLandNeighbors()) {
						if (innerRingTile.GetLandNeighbors().Exists(outerRingTile => outerRingTile == tile)) {
							return true;
						}
					}
				}
			}
			return false;
		}
	}
}
