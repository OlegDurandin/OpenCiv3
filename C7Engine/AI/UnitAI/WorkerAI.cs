using C7Engine.Pathing;
using C7GameData;
using System.Collections.Generic;
using System.Linq;
using C7GameData.AIData;
using C7Engine.AI;
using Serilog;

namespace C7Engine {
	public partial class WorkerAI : UnitAI {
		private static ILogger log = Log.ForContext<WorkerAI>();
		private WorkerAIData data;

		public WorkerAI(WorkerAIData d) {
			data = d;
		}

		public bool PollutionOnly => data?.pollutionOnly ?? false;
		internal bool HasNoPlan => data == null;
		internal Terraform PlannedJob => data?.workerMove;

		// Share tile evaluations only across consecutive idle workers of
		// one player. PlayerAI discards this before any unit takes action.
		// Paths and reservations are always individual.
		internal sealed class IdleWorkers {
			private readonly Dictionary<(UnitPrototype, Tile), Terraform> jobs = new();

			internal Terraform Evaluate(MapUnit worker, Tile tile) {
				var key = (worker.unitType, tile);
				if (!jobs.TryGetValue(key, out var job))
					jobs[key] = job = BestAiImprovement(tile, worker, false);
				return job;
			}
		}

		public static WorkerAIData MakeAiData(MapUnit unit, Player player, bool pollutionOnly = false) =>
			MakeAiData(unit, player, idle: null, pollutionOnly: pollutionOnly);

		internal static WorkerAIData MakeAiData(MapUnit unit, Player player, IdleWorkers idle, bool pollutionOnly = false, bool recruitment = false) {
			// Saved games retain the work in progress, not the route that led
			// here. Finish this job before choosing the next stretch.
			if (unit.WorkerJob is Terraform started && (!pollutionOnly || started.CleansPollution())
					&& unit.CanPerformTerraformAction(started)) {
				return new WorkerAIData {
					destination = unit.location, pathToDestination = TilePath.EmptyPath(unit.location),
					workerMove = started, pollutionOnly = pollutionOnly
				};
			}
			var reserved = ReservedByOthers(unit);
			if (pollutionOnly) {
				List<Tile> polluted = EngineStorage.gameData.map.tiles
					.Where(t => t.HasPollution() && t.OwningPlayer() == player && !reserved.Contains(t))
					.ToList();
				return GetPlanToImproveNearestUnimproved(unit, player, polluted, pollutionOnly: true);
			}

			if (!player.isHuman && !recruitment && unit.WorkerJob == null && HelpHarvest(unit, reserved) is { } help)
				return help;

			// First, check if there are any tiles our civ works that we can
			// improve.
			List<Tile> highPriorityTiles = new();
			List<Tile> foodShortages = new();
			List<City> recovering = null;
			List<City> shortOfFarmers = null;
			List<City> returning = null;
			List<Tile> slowGrowth = new();
			foreach (City city in player.cities) {
				if (city.location.continent != unit.location.continent)
					continue;
				int food = city.FoodGrowthPerTurn();
				if (!player.isHuman && !recruitment && city.residents.Count > 1
						&& city.RecentlyConquered(EngineStorage.gameData) && city.location.DistanceTo(unit.location) <= 6) {
					if (food < 0 && city.residents.Any(r => !r.isResisting && !r.IsLaborer))
						(shortOfFarmers ??= []).Add(city);
					if (food < 0 && city.foodStored + food < 0)
						(recovering ??= []).Add(city);
					else if (food >= 0 && city.ResisterCount() > 0)
						(returning ??= []).Add(city);
				}
				// Imported city centers can be polluted too. They have no
				// assigned resident, even when losing their food causes hunger.
				if (!player.isHuman && food < 0 && city.location.HasPollution()
						&& !reserved.Contains(city.location) && city.location.DistanceTo(unit.location) <= 4)
					foodShortages.Add(city.location);
				bool needsWater = food < 2 && city.CanGrowPopulationBy(1, EngineStorage.gameData)
					&& city.Governor != GovernorFocus.Production;
				foreach (CityResident cr in city.residents) {
					if (cr.tileWorked != Tile.NONE && !reserved.Contains(cr.tileWorked)) {
						highPriorityTiles.Add(cr.tileWorked);
						if (cr.tileWorked.DistanceTo(unit.location) <= 4) {
							if (food < 0)
								foodShortages.Add(cr.tileWorked);
							else if (needsWater)
								slowGrowth.Add(cr.tileWorked);
						}
					}
				}
			}
			// Help already worked fields first. A newly captured town may
			// have every worked field reserved and still need a spare farm.
			var urgent = GetPlanToImproveNearestUnimproved(unit, player, foodShortages, relieveShortage: true)
				?? Irrigate(unit, foodShortages, reserved);
			if (urgent == null && !player.isHuman && (foodShortages.Count > 0 || recovering != null))
				urgent = IrrigateSpareField(unit, reserved, foodShortages.Count > 0 ? null : recovering);
			if (urgent != null)
				return urgent;
			// Use the time while food stores still cover the deficit.
			if (shortOfFarmers != null && RestoreHarvestLink(unit, shortOfFarmers, reserved) is { } repair)
				return repair;

			// Owned tiles that aren't worked are lower priority, but if they
			// have a resource they're a higher priority.
			List<Tile> lowPriorityTiles = new();
			HashSet<Tile> resources = [];
			// A polluted field may already have lost its resident. Find it in
			// the same pass as resources, even when a rail project is pending.
			var pollution = player.isHuman ? null : EngineStorage.gameData.terrainImprovements
				.Find(i => i.key == Tile.TileOverlays.POLLUTION);
			List<Tile> cleanup = null;
			foreach (var t in player.tileKnowledge.knownTiles) {
				if (t.continent != unit.location.continent || !t.IsLand()) continue;
				if (t.Resource.Category is ResourceCategory.LUXURY or ResourceCategory.STRATEGIC
						&& (t.OwningPlayer() == player || t.IsColonyOf(player)) && player.KnowsAboutResource(t.Resource))
					resources.Add(t);
				if (pollution != null && t.overlays.HasImprovement(pollution) && !reserved.Contains(t)
						&& t.OwningPlayer() == player && (t.HasCity() || t.personWorkingTile != null
							|| t.owningCity?.location.RankDistanceTo(t) <= player.rules.MaxRankOfWorkableTiles))
					(cleanup ??= []).Add(t);
			}
			if (cleanup != null) {
				foreach (var t in cleanup.OrderByDescending(t => t.HasCity()).ThenByDescending(t => t.personWorkingTile != null)
						.ThenBy(t => t.DistanceTo(unit.location))) {
					if (Accessible(unit, t) && GetTileImprovement(t, unit, pollutionOnly: true, relieveShortage: false) is { } clean
							&& RouteJob(unit, clean, t) is { } plan)
						return plan;
				}
			}
			// A connection or irrigation order needs no inventory of spare
			// land. Defer that scan until the worker actually needs it.
			bool useAiPlanning = !player.isHuman;
			WorkerAIData Infrastructure() => Connect(unit, resources, reserved)
				?? (useAiPlanning && !recruitment ? PrepareApproach(unit, reserved) : null)
				?? Irrigate(unit, slowGrowth, reserved);
			if (useAiPlanning && Infrastructure() is { } route)
				return route;
			if (useAiPlanning && !recruitment && PrepareFarm(unit, highPriorityTiles) is { } farm)
				return farm;
			if (returning != null && IrrigateSpareField(unit, reserved, returning) is { } spare)
				return spare;
			// A recruit is never trained just to build a fortress.
			if (useAiPlanning && !recruitment && FortificationAI.Plan(unit, player, reserved, EngineStorage.gameData) is { } works)
				return works;
			foreach (City city in player.cities) {
				if (city.location.continent != unit.location.continent)
					continue;
				foreach (Tile t in city.GetTilesWithinBorders()) {
					if (t.OwningPlayer() != player || !t.IsLand())
						continue;
					if (t.personWorkingTile != null || reserved.Contains(t))
						continue;
					if (t.HasPollution() || resources.Contains(t)) {
						highPriorityTiles.Add(t);
					} else if (!recruitment) {
						lowPriorityTiles.Add(t);
					}
				}
			}

			var result = (useAiPlanning ? null : Infrastructure())
				?? GetPlanToImproveNearestUnimproved(unit, player, highPriorityTiles, idle: idle);
			// A new worker costs a citizen. Reserve colonies and unworked
			// low-priority land for workers already in the field.
			if (result != null || recruitment) {
				return result;
			}

			// A trade resource outside everyone's borders that we can't get
			// yet is worth a colony.
			result = GetPlanToFoundColony(unit, player, reserved);
			if (result != null) {
				return result;
			}

			// If all our high priority tiles are improved, improve the lower
			// priority tiles.
			return GetPlanToImproveNearestUnimproved(unit, player, lowPriorityTiles, idle: idle);
		}

		public string SummarizePlan() {
			return "WorkerAI: " + data.ToString();
		}

		public void UpdateOnDeath() { }

		UnitAI.MoveResult UnitAI.PlayTurnImpl(Player player, MapUnit unit) {
			if (data == null) {
				return UnitAI.Result.Error;
			}

			// A teammate can finish the section before this worker moves.
			// Keep them together for the next approach assessment.
			if (approaching && unit.location == data.destination && data.destination.IsRoaded()
					&& EngineStorage.gameData.turn == crewFinishTurn && FortificationAI.Safe(player, unit.location)) {
				unit.movementPoints.skipTurn();
				return UnitAI.Result.InProgress;
			}
			if (crewTarget != null && !CrewStillSafe(unit)) {
				if (unit.WorkerJob == data.workerMove) unit.resetWorkerJob();
				return UnitAI.Result.Done;
			}

			// Recheck the crew and food reserve before moving or joining.
			if (data.harvestHelper && unit.WorkerJob == null && HarvestJob(unit, data.destination) != data.workerMove)
				return UnitAI.Result.Done;
			// A cleanup destination can change hands or another crew can
			// finish the work before we arrive.
			bool cleaning = data.workerMove.CleansPollution();
			if (cleaning && unit.WorkerJob == null && (data.destination.OwningPlayer() != player || !data.destination.HasPollution()))
				return UnitAI.Result.Done;

			if (unit.WorkerJob == null && data.supplyLink is { } link
					&& !StillNeedsLink(unit, data.destination, link.Hub, link.Town))
				return UnitAI.Result.Done;

			if (unit.WorkerJob == null && (data.advanceTarget != null || data.harvestTarget != null)) {
				var reserved = ReservedByOthers(unit);
				var refreshed = data.advanceTarget != null ? PrepareApproach(unit, reserved)
					: player.cities.Contains(data.harvestTarget) ? RestoreHarvestLink(unit, [data.harvestTarget], reserved) : null;
				if (refreshed?.destination != data.destination || refreshed.advanceTarget != data.advanceTarget
						|| !FortificationAI.Safe(player, data.destination))
					return UnitAI.Result.Done;
				data.pathToDestination = refreshed.pathToDestination;
			}

			// A colony needs a road to carry its resource home.
			if (!cleaning && !data.pollutionOnly && !data.IsRoute && unit.location.IsRoaded() && IsWorthAColony(unit, player, unit.location)
				&& Colonies.BuildColony(unit)) {
				return UnitAI.Result.Done;
			}

			// If we're at the destination, do our planned move.
			if (unit.location == data.destination) {
				// Recheck before breaking ground. The city may have lost the
				// square or recovered while this worker was travelling.
				if (unit.WorkerJob == null && data.growthFarmFor is City town
						&& (town.owner != player || !player.cities.Contains(town) || unit.location.personWorkingTile?.city != town
							|| unit.location.overlays.GetReplacementTarget(data.workerMove) != null
							|| (town.FoodGrowthPerTurn() >= 0 && !NeedsFarmAfterGrowth(town))))
					return UnitAI.Result.Done;
				if (unit.WorkerJob == null && data.farmFor != null
						&& (data.farmFor.owner != player || !player.cities.Contains(data.farmFor)
							|| !data.farmFor.GetWorkableTiles().Contains(unit.location)
							|| !WouldImproveHarvest(data.farmFor, unit.location, data.workerMove)))
					return UnitAI.Result.Done;
				if (unit.WorkerJob == null && data.irrigationChain is { } chain) {
					// A link may give no local food under despotism. Its value
					// comes from the field downstream, not its own yield.
					Tile field = chain[^1];
					if (chain.Any(t => t.OwningPlayer() != player || (t != field && t.overlays.GetReplacementTarget(data.workerMove) != null))
						|| field.personWorkingTile == null || data.workerMove.CalculateAIScore(player, field) <= 0)
						return UnitAI.Result.Done;
				} else if (unit.WorkerJob == null && data.workerMove.Improvement?.layer == TerrainImprovement.Layer.ResourceDevelopment
					&& (unit.location.OwningPlayer() != player || data.workerMove.CalculateAIScore(player, unit.location) <= 0))
					return UnitAI.Result.Done;
				if (data.connectingRoad && unit.location.OwningPlayer() is Player owner && owner != player)
					return UnitAI.Result.Done;
				bool starting = unit.WorkerJob == null;
				var result = PerformWorkerMove(unit, data.workerMove);
				if (starting && result == UnitAI.Result.InProgress) {
					if (data.harvestHelper)
						EngineStorage.gameData.scenarioTrace?.Invoke(player, "harvest-helper");
					if (EngineStorage.gameData.scenarioTrace != null && data.farmFor?.FoodGrowthPerTurn() >= 0)
						EngineStorage.gameData.scenarioTrace?.Invoke(player, "return-farm");
					if (data.growthFarmFor != null)
						EngineStorage.gameData.scenarioTrace?.Invoke(player, "preventive-irrigation");
					if (data.advanceTarget != null) EngineStorage.gameData.scenarioTrace?.Invoke(player, "advance-road");
					if (data.harvestTarget != null) EngineStorage.gameData.scenarioTrace?.Invoke(player, "harvest-road");
					if (data.supplyLink != null) EngineStorage.gameData.scenarioTrace?.Invoke(player, "supply-repair");
					if (data.farmFor?.RecentlyConquered(EngineStorage.gameData) == true)
						EngineStorage.gameData.scenarioTrace?.Invoke(player, "recovery-farm");
				}
				return result;
			}

			// Borders and unit positions can change during the journey.
			if ((data.IsRoute || data.harvestHelper) && !Accessible(unit, data.pathToDestination.PeekNext()))
				return UnitAI.Result.Done;

			// Connect cities as we travel, but don't spend several turns
			// mining intermediate squares or delay emergency work.
			if (!data.IsRoute && !data.pollutionOnly && !data.relieveShortage && !cleaning
					&& !FortificationAI.IsMilitary(data.workerMove)
					&& unit.location.IsLand() && (unit.location.OwningPlayer() == null || unit.location.OwningPlayer() == player)
					&& !ReservedByOthers(unit).Contains(unit.location)) {
				var road = unit.unitType.terraformActions.FirstOrDefault(t => t.ProvidesRoad() && unit.CanPerformTerraformAction(t));
				if (road != null)
					return PerformWorkerMove(unit, road);
			}

			if (data.advanceTarget != null) EngineStorage.gameData.scenarioTrace?.Invoke(player, "advance-road-move");
			if (data.harvestTarget != null) EngineStorage.gameData.scenarioTrace?.Invoke(player, "harvest-road-move");
			return this.TryToMoveAlongPath(unit, ref data.pathToDestination);
		}

		internal static Terraform? GetTileImprovement(Tile t, MapUnit unit, bool pollutionOnly, bool relieveShortage) {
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

		// Workers and recruitment previews can inspect hundreds of squares.
		// Keep the same score, completion-time and ruleset order without
		// allocating and sorting a query for each square.
		internal static Terraform BestAiImprovement(Tile tile, MapUnit unit, bool relieveShortage) {
			Terraform best = null;
			int highest = 0;
			foreach (var job in EngineStorage.gameData.Terraforms) {
				if (!unit.unitType.terraformActions.Contains(job) || !unit.owner.HasTech(job.RequiredTech))
					continue;
				if (relieveShortage && !job.CleansPollution()
						&& !(job.Improvement?.GetYieldBonus(tile.overlayTerrainType, Tile.YieldType.Food) > 0))
					continue;
				if (!unit.CanPerformTerraformAction(job, tile)) continue;
				int score = job.CalculateAIScore(unit.owner, tile);
				if (score > highest || (score == highest && best != null && job.TurnsToComplete < best.TurnsToComplete)) {
					highest = score;
					best = job;
				}
			}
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

		internal static WorkerAIData? GetPlanToFoundColony(MapUnit unit, Player player, HashSet<Tile> reserved = null) {
			Terraform? road = EngineStorage.gameData.Terraforms.FirstOrDefault(tf => tf.ProvidesRoad());
			if (road == null) {
				return null;
			}
			IEnumerable<Tile> land = EngineStorage.gameData.map.tiles;
			if (!player.isHuman)
				land = land.Where(t => t.Resource?.Category is ResourceCategory.LUXURY or ResourceCategory.STRATEGIC);
			IEnumerable<Tile> sites = land
				.Where(t => t.continent == unit.location.continent && reserved?.Contains(t) != true && IsWorthAColony(unit, player, t))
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

		// Evaluate only as far as the first reachable job. A tile's yields
		// matter only if another job at the same distance competes with it.
		internal static IEnumerable<(Tile tile, Terraform job)> RankedJobs(MapUnit unit, IEnumerable<Tile> candidates, bool shortage, IdleWorkers idle = null) {
			var ordered = candidates.OrderBy(t => t.DistanceTo(unit.location));
			List<(Tile tile, Terraform job)> ties = new();
			int distance = -1;
			foreach (var tile in ordered) {
				int next = tile.DistanceTo(unit.location);
				if (ties.Count > 0 && distance != next) {
					foreach (var job in Ranked()) yield return job;
					ties.Clear();
				}
				distance = next;
				var improvement = idle != null && !shortage ? idle.Evaluate(unit, tile) : BestAiImprovement(tile, unit, shortage);
				if (improvement != null)
					ties.Add((tile, improvement));
			}
			foreach (var job in Ranked()) yield return job;

			IEnumerable<(Tile tile, Terraform job)> Ranked() => ties.Count < 2 ? ties :
				ties.OrderByDescending(pair => CityTileAssignmentAI.CalculateTileYieldScore(pair.tile, 2, unit.owner));
		}

		// Given a list of tile candidates, return a plan to improve the nearest
		// unimproved tile.
		private static WorkerAIData? GetPlanToImproveNearestUnimproved(MapUnit unit, Player player, List<Tile> tiles,
				bool pollutionOnly = false, bool relieveShortage = false, IdleWorkers idle = null) {
			if (tiles.Count == 0) return null;
			var candidates = tiles.Distinct().Where(t => t.IsLand() && t.continent == unit.location.continent && t.OwningPlayer() == player);
			var jobs = !player.isHuman && !pollutionOnly
				? RankedJobs(unit, candidates, relieveShortage, idle)
				: candidates
					.OrderBy(x => x.DistanceTo(unit.location))
					.ThenByDescending(x => CityTileAssignmentAI.CalculateTileYieldScore(x, 2, player))
					.Select(t => (t, GetTileImprovement(t, unit, pollutionOnly, relieveShortage)));
			foreach (var (t, improvement) in jobs) {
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
