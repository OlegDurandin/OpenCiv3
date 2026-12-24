using C7Engine.Pathing;
using C7GameData;
using System.Collections.Generic;
using System.Linq;
using C7GameData.AIData;
using C7Engine.AI;
using Serilog;

namespace C7Engine {
	public class WorkerAI : UnitAI {
		private static ILogger log = Log.ForContext<WorkerAI>();
		private WorkerAIData data;

		public WorkerAI(WorkerAIData d) {
			data = d;
		}

		public bool PollutionOnly => data?.pollutionOnly ?? false;

		public static WorkerAIData MakeAiData(MapUnit unit, Player player, bool pollutionOnly = false) {
			if (pollutionOnly) {
				List<Tile> polluted = EngineStorage.gameData.map.tiles
					.Where(t => t.HasPollution() && t.OwningPlayer() == player)
					.ToList();
				return GetPlanToImproveNearestUnimproved(unit, player, polluted, pollutionOnly: true);
			}

			// First, check if there are any tiles our civ works that we can
			// improve.
			List<Tile> highPriorityTiles = new();
			List<Tile> foodShortages = new();
			foreach (City city in player.cities) {
				bool hungry = city.FoodGrowthPerTurn() < 0;
				foreach (CityResident cr in city.residents) {
					if (cr.tileWorked != Tile.NONE) {
						highPriorityTiles.Add(cr.tileWorked);
						if (hungry && cr.tileWorked.DistanceTo(unit.location) <= 4)
							foodShortages.Add(cr.tileWorked);
					}
				}
			}
			var urgent = GetPlanToImproveNearestUnimproved(unit, player, foodShortages, relieveShortage: true);
			if (urgent != null)
				return urgent;

			// Owned tiles that aren't worked are lower priority, but if they
			// have a resource they're a higher priority.
			List<Tile> lowPriorityTiles = new();
			foreach (City city in player.cities) {
				foreach (Tile t in city.GetTilesWithinBorders()) {
					if (t.OwningPlayer() != player || t.personWorkingTile != null)
						continue;
					bool tradeResource = t.Resource.Category == ResourceCategory.LUXURY || t.Resource.Category == ResourceCategory.STRATEGIC;
					if (t.HasPollution() || (tradeResource && player.KnowsAboutResource(t.Resource))) {
						highPriorityTiles.Add(t);
					} else {
						lowPriorityTiles.Add(t);
					}
				}
			}

			WorkerAIData? result = GetPlanToImproveNearestUnimproved(unit, player, highPriorityTiles);
			if (result != null) {
				return result;
			}

			// A trade resource outside everyone's borders that we can't get
			// yet is worth a colony.
			result = GetPlanToFoundColony(unit, player);
			if (result != null) {
				return result;
			}

			// If all our high priority tiles are improved, improve the lower
			// priority tiles.
			return GetPlanToImproveNearestUnimproved(unit, player, lowPriorityTiles);
		}

		public string SummarizePlan() {
			return "WorkerAI: " + data.ToString();
		}

		public void UpdateOnDeath() { }

		UnitAI.MoveResult UnitAI.PlayTurnImpl(Player player, MapUnit unit) {
			if (data == null) {
				return UnitAI.Result.Error;
			}

			// A colony needs a road to carry its resource home.
			if (!data.pollutionOnly && unit.location.IsRoaded() && IsWorthAColony(unit, player, unit.location)
				&& Colonies.BuildColony(unit)) {
				return UnitAI.Result.Done;
			}

			// If we're at the destination, do our planned move.
			if (unit.location == data.destination) {
				// Recheck before breaking ground. The city may have lost the
				// square or recovered while this worker was travelling.
				if (unit.WorkerJob == null && data.workerMove.Improvement?.layer == TerrainImprovement.Layer.ResourceDevelopment
					&& (unit.location.OwningPlayer() != player || data.workerMove.CalculateAIScore(player, unit.location) <= 0))
					return UnitAI.Result.Done;
				return PerformWorkerMove(unit, data.workerMove);
			}

			// Connect cities as we travel, but don't spend several turns
			// mining intermediate squares or delay emergency work.
			if (!data.pollutionOnly && !data.relieveShortage && !data.workerMove.CleansPollution()
					&& unit.location.IsLand() && (unit.location.OwningPlayer() == null || unit.location.OwningPlayer() == player)) {
				var road = unit.unitType.terraformActions.FirstOrDefault(t => t.ProvidesRoad() && unit.CanPerformTerraformAction(t));
				if (road != null)
					return PerformWorkerMove(unit, road);
			}

			return this.TryToMoveAlongPath(unit, ref data.pathToDestination);
		}

		private static Terraform? GetTileImprovement(Tile t, MapUnit unit, bool pollutionOnly, bool relieveShortage) {
			if (pollutionOnly) {
				return EngineStorage.gameData.Terraforms
					.FirstOrDefault(tf => tf.CleansPollution() && unit.CanPerformTerraformAction(tf, t));
			}

			Player player = unit.owner;
			var best = (
				from at in EngineStorage.gameData.Terraforms
				where !relieveShortage || at.CleansPollution() || at.Improvement?.GetYieldBonus(t.overlayTerrainType, Tile.YieldType.Food) > 0
				where unit.CanPerformTerraformAction(at, t)
				let aiScore = at.CalculateAIScore(player, t)
				where aiScore > 0
				orderby aiScore descending, at.TurnsToComplete
				select at
			).FirstOrDefault();

			return best;
		}

		private UnitAI.Result PerformWorkerMove(MapUnit unit, Terraform workerMove) {
			if (unit.CanPerformTerraformAction(workerMove)) {
				unit.PerformTerraformAction(workerMove);
				return UnitAI.Result.InProgress;
			}

			return UnitAI.Result.Done;
		}

		// How far from our cities a worker goes to found a colony.
		internal const int ColonyRange = 6;

		// A square for a colony: one we can have, near one of our cities, with
		// a resource none of our cities gets yet, and the worker not our last.
		internal static bool IsWorthAColony(MapUnit unit, Player player, Tile tile) {
			if (!unit.unitType.actions.Contains(UnitAction.BuildColony) || !Colonies.CanHaveColony(player, tile)) {
				return false;
			}
			if (player.units.Count(u => u.unitType.actions.Contains(UnitAction.BuildColony)) < 2) {
				return false;
			}
			City home = player.cities
				.OrderBy(c => c.location.DistanceTo(tile))
				.FirstOrDefault();
			if (home == null || home.location.DistanceTo(tile) > ColonyRange) {
				return false;
			}
			return !player.cities.Any(c => c.GetAccessibleResources(EngineStorage.gameData).Contains(tile.Resource));
		}

		internal static WorkerAIData? GetPlanToFoundColony(MapUnit unit, Player player) {
			Terraform? road = EngineStorage.gameData.Terraforms.FirstOrDefault(tf => tf.ProvidesRoad());
			if (road == null) {
				return null;
			}
			IEnumerable<Tile> sites = EngineStorage.gameData.map.tiles
				.Where(t => t.continent == unit.location.continent && IsWorthAColony(unit, player, t))
				.OrderBy(t => t.DistanceTo(unit.location));
			foreach (Tile site in sites) {
				PathingAlgorithm algorithm = PathingAlgorithmChooser.GetAlgorithm(unit);
				TilePath path = site == unit.location ? TilePath.EmptyPath(site) : algorithm.PathFrom(unit.location, site, unit);
				if (site != unit.location && path.PathLength() <= 0) {
					continue;
				}
				log.Information($"Set AI for unit at {unit.location} to found a colony at {site}");
				return new WorkerAIData() {
					workerMove = road,
					destination = site,
					pathToDestination = path,
				};
			}
			return null;
		}

		// Given a list of tile candidates, return a plan to improve the nearest
		// unimproved tile.
		private static WorkerAIData? GetPlanToImproveNearestUnimproved(MapUnit unit, Player player, List<Tile> tiles,
				bool pollutionOnly = false, bool relieveShortage = false) {
			List<Tile> nearestTiles =
				tiles.Distinct().Where(t => t.IsLand() && t.continent == unit.location.continent && t.OwningPlayer() == player)
					.OrderBy(x => x.DistanceTo(unit.location))
					.ThenByDescending(x => CityTileAssignmentAI.CalculateTileYieldScore(x, 2, player))
					.ToList();
			foreach (Tile t in nearestTiles) {
				Terraform? improvement = GetTileImprovement(t, unit, pollutionOnly, relieveShortage);
				if (improvement != null) {
					var path = t == unit.location ? TilePath.EmptyPath(t) :
						PathingAlgorithmChooser.GetAlgorithm(unit).PathFrom(unit.location, t, unit);
					if (t != unit.location && path.PathLength() <= 0)
						continue;
					WorkerAIData result = new () {
						workerMove = improvement,
						destination = t,
						pollutionOnly = pollutionOnly,
						relieveShortage = relieveShortage,
						pathToDestination = path,
					};
					log.Information($"Set AI for unit at {unit.location} to {improvement} with destination of " + result.destination);

					return result;
				}
			}
			return null;
		}
	}
}
