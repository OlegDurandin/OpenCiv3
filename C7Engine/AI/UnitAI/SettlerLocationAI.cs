using C7Engine.AI;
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
			var reserved = ReservedSites(playerSettlers);
			candidates = candidates.Where(t => t.IsAllowCities() && !reserved.Contains(t)
				&& (excludedTiles == null || !excludedTiles.Contains(t)));
			// Overlapping sites share the same Tile objects. Reuse those
			// as keys instead of formatting coordinates on every lookup.
			return ScoreSites(startTile, player, candidates);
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
					scores = ScoreSites(start, player, sites, beforeDistance: true);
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

		private static Dictionary<Tile, float> ScoreSites(Tile startTile, Player player, IEnumerable<Tile> candidates,
				bool beforeDistance = false) {
			Dictionary<Tile, float> scores = new();
			var memo = new Dictionary<Tile, SiteYield>();
			var capital = player.cities.Find(c => c.IsCapital()) ?? player.cities.FirstOrDefault();
			var game = EngineStorage.gameData;
			var available = capital != null && game?.GetTradeNetwork().ConnectedToCapital(player, capital) == true
				? capital.GetAccessibleResources(game) : null;
			foreach (Tile t in candidates) {
				if (t.OwningPlayer() is Player owner && owner != player) continue;
				float score = GetTileYieldScore(t, player, memo, available).Total;
				float firstField = 0;

				// Consider all tiles within the BFC for total score.
				// Score contribution decreases linearly with distance, by 1/R with each step:
				// e.g., with four ranks of workable tiles, R=4:
				//	  city | 100% | 75% | 50% | 25% | 0% | 0% | ..
				var maxRank = player.rules.MaxRankOfWorkableTiles;
				foreach (Tile workable in t.GetTilesWithinRankDistance(maxRank)) {
					// Only count known land the new town can actually work.
					if (workable == Tile.NONE || !player.HasExploredTile(workable)
							|| workable.HasCity() || workable.personWorkingTile != null
							|| (workable.OwningPlayer() is Player neighbor && neighbor != player))
						continue;
					var rank = t.RankDistanceTo(workable);
					if (rank <= 0)
						continue;
					var adjustment = Math.Max(0, (maxRank - rank + 1f) / maxRank);
					var output = GetTileYieldScore(workable, player, memo, available);
					score += output.Total * adjustment;
					// Before the first border expansion a single resident
					// can work only one adjacent field. Don't count distant
					// resources or their trade value as early food.
					if (rank == 1)
						firstField = Math.Max(firstField, output.Start);
				}

				//Prefer hills for defense, and coast for boats and such.
				if (t.baseTerrainType.Key == "hills") {
					score += player.civilization.Adjustments.HillsBonus;
				}
				bool lake = t.neighbors.Values.Any(n => player.HasExploredTile(n) && n.isFreshWater && n.IsWater());
				if (t.neighbors.Values.Any(n => player.HasExploredTile(n) && n.IsWater() && !n.isFreshWater))
					score += player.civilization.Adjustments.WaterBonus;
				// Fresh water removes the first population cap without an aqueduct.
				if (lake || t.BordersRiver())
					score += player.civilization.Adjustments.WaterBonus;

				score += firstField;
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

		private readonly record struct SiteYield(float Total, float Start);

		private static SiteYield GetTileYieldScore(Tile t, Player owner, Dictionary<Tile, SiteYield> memo, HashSet<Resource> available) {
			if (memo.TryGetValue(t, out var value))
				return value;

			int food = t.FoodYield(owner).yield;
			float shields = owner.civilization.Adjustments.ProductionYieldBonus * t.ProductionYield(owner).yield;
			float score = owner.civilization.Adjustments.FoodYieldBonus * food + shields;
			float start = food >= owner.rules.FoodPerCitizen ? score : 0;
			score += owner.civilization.Adjustments.CommerceYieldBonus * t.CommerceYield(owner).yield;
			if (t.Resource != Resource.NONE && owner.KnowsAboutResource(t.Resource)) {
				var game = EngineStorage.gameData;
				if (!owner.isHuman && ScenarioFlags.Enabled(game) && game.rules.CaptureAnyFlag
						&& game.Buildings.Any(b => ScenarioAI.ProducesTreasure(b) && b.requiredResources.Contains(t.Resource)))
					score += 24;
				float weight = available?.Contains(t.Resource) == true ? 0.5f : 1f;
				if (t.Resource.Category == ResourceCategory.STRATEGIC) {
					score += weight * owner.civilization.Adjustments.StrategicResourceBonus;
				} else if (t.Resource.Category == ResourceCategory.LUXURY) {
					score += weight * owner.civilization.Adjustments.LuxuryResourceBonus;
				}
			}

			return memo[t] = new SiteYield(score, start);
		}

		// Build the exclusion set once per search. A reserved landing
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
	}
}
