using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine.AI;
using C7Engine.Pathing;
using C7GameData;
using C7GameData.AIData;

namespace C7Engine;

public partial class WorkerAI {
	// Review ordinary land workers when an AI city picks its next
	// project. A distant island cannot improve fields on this landmass.
	internal static (bool needed, bool essential) LocalDemand(City city, UnitPrototype type) {
		var player = city.owner;
		int continent = city.location.continent;
		var towns = player.cities.Where(c => c.location.continent == continent).ToList();
		int orders = towns.Count(c => c != city && c.itemBeingProduced is UnitPrototype { isWorker: true });
		var workers = player.units.Where(u => u.unitType.isWorker && !u.IsLoaded()
			&& u.location.continent == continent).ToList();
		if (workers.Count == 0 && orders == 0) return (true, true);

		// Compare actual work rates so two captured workers contribute as
		// much as one native worker. Existing jobs still count toward supply.
		var preview = type.GetInstance(ID.None(type.name), type, player, location: city.location);
		float rate = preview.workerSpeed();
		float supply = workers.Sum(u => u.workerSpeed()) + orders * rate;
		bool essential = supply < towns.Count * rate;
		var plan = MakeAiData(preview, player, idle: null, recruitment: true);
		if (plan == null) return (false, false);
		if (supply >= 1.5f * towns.Count * rate && !plan.relieveShortage && !plan.workerMove.CleansPollution())
			return (false, false);

		// A job may be open simply because an idle worker has not moved
		// yet. Check access before relying on it across a closed border.
		foreach (var worker in workers) {
			if (worker.WorkerJob != null || worker.currentAI is WorkerAI { data: not null }
					|| !worker.CanPerformTerraformAction(plan.workerMove, plan.destination)) continue;
			if (worker.location == plan.destination || PathingAlgorithmChooser.GetAlgorithm(worker, rally: true)
					.PathFrom(worker.location, plan.destination, worker).PathLength() > 0)
				return (false, false);
		}
		return (true, essential);
	}

	// Derive reservations from live orders so death, cancellation and capture
	// release them without another registry or a change to the save format.
	private static HashSet<Tile> ReservedByOthers(MapUnit worker) {
		HashSet<Tile> reserved = [];
		foreach (var other in worker.owner.units) {
			if (other == worker)
				continue;
			if (other.WorkerJob != null)
				reserved.Add(other.location);
			if (other.currentAI is WorkerAI { data: { destination: not null } plan }) {
				reserved.Add(plan.destination);
				if (plan.irrigationChain != null)
					reserved.UnionWith(plan.irrigationChain);
			}
		}
		return reserved;
	}

	private static bool Accessible(MapUnit worker, Tile tile) =>
		Tile.IsTileValid(tile) && tile.IsLand() && tile.continent == worker.location.continent
		&& worker.owner.tileKnowledge.isTileKnown(tile)
		&& (tile.OwningPlayer() == null || tile.OwningPlayer() == worker.owner)
		&& (tile == worker.location || (worker.CanEnterPeacefully(tile, out var intent) && intent == MapUnit.Intent.MoveFreely));

	private static WorkerAIData RouteJob(MapUnit worker, Terraform job, Tile tile, List<Tile> chain = null) {
		var path = tile == worker.location ? TilePath.EmptyPath(tile)
			: PathingAlgorithmChooser.GetAlgorithm(worker, rally: true).PathFrom(worker.location, tile, worker);
		if (tile != worker.location && path.PathLength() <= 0)
			return null;
		return new WorkerAIData {
			destination = tile, workerMove = job, pathToDestination = path,
			irrigationChain = chain, connectingRoad = job.Improvement?.layer == TerrainImprovement.Layer.Roads
		};
	}

	// A reservation normally keeps workers apart. Help an active crew
	// when finishing a farm earlier can save a resident.
	private static WorkerAIData HelpHarvest(MapUnit worker, HashSet<Tile> reserved) {
		foreach (var tile in reserved) {
			if (tile.DistanceTo(worker.location) > 4 || tile.unitsOnTile.Count == 0) continue;
			var job = HarvestJob(worker, tile);
			if (job == null || RouteJob(worker, job, tile) is not { } plan) continue;
			// Count only workers who can actually start this turn.
			var moves = worker.movementPoints;
			var from = worker.location;
			foreach (var step in plan.pathToDestination.path) {
				moves.onUnitMove(TilePath.GetMovementCost(worker, from, from.DirectionTo(step), step));
				from = step;
			}
			if (!moves.canMove) continue;
			plan.relieveShortage = true;
			plan.harvestHelper = true;
			return plan;
		}
		return null;
	}

	private static Terraform HarvestJob(MapUnit worker, Tile tile) {
		var lead = tile.unitsOnTile.FirstOrDefault(u => u.owner == worker.owner && u.WorkerJob != null);
		var assigned = tile.personWorkingTile?.city ?? tile.cityAtTile;
		var city = assigned ?? (lead?.currentAI as WorkerAI)?.data?.farmFor;
		if (city == null || city.owner != worker.owner || city.residents.Count < 2) return null;
		if (lead?.WorkerJob is not Terraform job || (!job.CleansPollution() && job.Improvement == null)
				|| tile.OwningPlayer() != worker.owner || !Accessible(worker, tile)
				|| !worker.CanPerformTerraformAction(job, tile)) return null;
		// Worker jobs finish before the harvest. Only interrupt other plans
		// if this worker can bring completion forward to the current turn.
		int missing = -city.foodStored - city.FoodGrowthPerTurn();
		if (lead.TurnsToCompleteTerraform(job) <= 1
				|| lead.TurnsToCompleteTerraform(job, worker.workerSpeed()) != 1) return null;
		if (missing <= 0) {
			// Quelling runs after worker actions. A final shift now can
			// make the new field available to the returning citizen.
			if (job.Improvement?.key != Tile.TileOverlays.IRRIGATION || !city.RecentlyConquered(EngineStorage.gameData)
					|| !city.GetWorkableTiles().Contains(tile)) return null;
			int food = tile.PreviewImprovement(job.Improvement).FoodYield(city).yield;
			return NeedsFarmAfterGrowth(city, tile, food) ? job : null;
		}
		if (assigned == null) return null;
		var preview = tile.PreviewImprovement(job.Improvement);
		if (job.CleansPollution())
			preview.overlays.terrainImprovementByLayer.Remove(TerrainImprovement.Layer.Pollution);
		if (preview.FoodYield(city).yield - tile.FoodYield(city).yield < missing) return null;
		// RescueHarvest can switch one farmer before settlement. Do not
		// assume an entire workforce can rotate into better fields at once.
		var fields = city.GetWorkableTiles();
		if (fields.Any(t => t.personWorkingTile == null && city.residents.Any(r =>
				r.IsLaborer && r.tileWorked != Tile.NONE
				&& t.FoodYield(city).yield - r.tileWorked.FoodYield(city).yield >= missing))) return null;
		return job;
	}

	// Project the next harvest after a population increase. A citizen
	// returning from resistance can work a field as well as consume food.
	private static bool NeedsFarmAfterGrowth(City city, Tile field = null, int improvedFood = 0) {
		if (city.Governor != GovernorFocus.Manual || city.isInCivilDisorder
				|| city.owner.government.transitionType || city.FoodGrowthPerTurn() < 0) return false;
		int joining = CityTileAssignmentAI.PotentialReturns(city, EngineStorage.gameData);
		// Look ahead four harvests for a birth, or one quelling round
		// when a garrison can put citizens back to work.
		if (field != null && (joining == 0 || !city.RecentlyConquered(EngineStorage.gameData))) return false;
		if (joining == 0 && city.TurnsUntilGrowth() > 4) return false;
		int workers = city.residents.Count - city.ResisterCount() + Math.Max(1, joining);
		var limit = CityTileAssignmentAI.HarvestLimit(city, workers);
		return limit.deficit > 0 && (field == null || improvedFood > Math.Max(field.FoodYield(city).yield, limit.displaced));
	}

	// The worked-tile pass has already excluded other crews' orders.
	private static WorkerAIData PrepareFarm(MapUnit worker, List<Tile> worked) {
		var job = worker.unitType.terraformActions.FirstOrDefault(t => t.Improvement?.key == Tile.TileOverlays.IRRIGATION);
		if (job == null) return null;
		foreach (var tile in worked.Where(t => t.DistanceTo(worker.location) <= 4).OrderBy(t => t.DistanceTo(worker.location))) {
			if (tile.personWorkingTile?.city is not City city || tile.OwningPlayer() != worker.owner
					|| !Accessible(worker, tile) || tile.overlays.GetReplacementTarget(job) != null
					|| !worker.CanPerformTerraformAction(job, tile) || !NeedsFarmAfterGrowth(city)
					|| tile.PreviewImprovement(job.Improvement).FoodYield(city).yield <= tile.FoodYield(city).yield
					|| job.CalculateAIScore(worker.owner, tile) <= 0) continue;
			var plan = RouteJob(worker, job, tile);
			if (plan == null) continue;
			plan.growthFarmFor = city;
			plan.relieveShortage = true;
			return plan;
		}
		return null;
	}

	// Before quelling, compare the spare field with the next workforce's
	// alternatives. During a shortage it must beat a current assignment.
	private static bool WouldImproveHarvest(City city, Tile field, Terraform job) {
		if (city.Governor != GovernorFocus.Manual
				|| field.personWorkingTile != null || field.overlays.GetReplacementTarget(job) != null)
			return false;
		int food = field.PreviewImprovement(job.Improvement).FoodYield(city).yield;
		if (city.FoodGrowthPerTurn() >= 0) return NeedsFarmAfterGrowth(city, field, food);
		return food > field.FoodYield(city).yield && city.residents.Any(r =>
			r.IsLaborer && r.tileWorked != Tile.NONE && r.tileWorked.FoodYield(city).yield < food);
	}

	private static WorkerAIData IrrigateSpareField(MapUnit worker, HashSet<Tile> reserved, IEnumerable<City> candidates = null) {
		var job = worker.unitType.terraformActions.FirstOrDefault(t => t.Improvement?.key == Tile.TileOverlays.IRRIGATION);
		if (job == null)
			return null;
		candidates ??= worker.owner.cities.Where(c => c.location.continent == worker.location.continent
			&& c.FoodGrowthPerTurn() < 0);
		foreach (var city in candidates.OrderBy(c => c.foodStored)) {
			foreach (var tile in city.GetWorkableTiles().OrderBy(t => t.DistanceTo(worker.location))) {
				if (reserved.Contains(tile) || tile.DistanceTo(worker.location) > 4 || !Accessible(worker, tile)
						|| !worker.CanPerformTerraformAction(job, tile) || !WouldImproveHarvest(city, tile, job)
						|| job.CalculateAIScore(worker.owner, tile) <= 0)
					continue;
				var plan = RouteJob(worker, job, tile);
				if (plan == null)
					continue;
				plan.relieveShortage = true;
				plan.farmFor = city;
				return plan;
			}
		}
		return null;
	}

	// Search backwards from a dry field. Only the square at the water end
	// needs to be irrigable *now*. The others need water from their predecessor.
	private static WorkerAIData Irrigate(MapUnit worker, IEnumerable<Tile> fields, HashSet<Tile> reserved) {
		var job = worker.unitType.terraformActions.FirstOrDefault(t => t.Improvement?.key == Tile.TileOverlays.IRRIGATION);
		if (job == null || !worker.owner.HasTech(job.RequiredTech))
			return null;
		foreach (var field in fields.OrderBy(t => t.DistanceTo(worker.location))) {
			if (reserved.Contains(field) || !Accessible(worker, field) || field.HasIrrigation()
					|| job.Improvement.GetYieldBonus(field.overlayTerrainType, Tile.YieldType.Food) <= 0
					|| field.CanBeIrrigated(job.Improvement, worker.owner) || job.CalculateAIScore(worker.owner, field) <= 0)
				continue;

			Queue<Tile> queue = new();
			Dictionary<Tile, Tile> downstream = new() { [field] = null };
			queue.Enqueue(field);
			while (queue.TryDequeue(out var current)) {
				foreach (Tile next in current.neighbors.Values) {
					if (downstream.ContainsKey(next) || reserved.Contains(next) || !Accessible(worker, next)
							|| next.OwningPlayer() != worker.owner)
						continue;
					// A town relays water from an adjacent irrigated square.
					if (!next.HasCity() && (next.overlays.ImprovementAtLayer(TerrainImprovement.Layer.ResourceDevelopment) != null
							|| job.Improvement.GetYieldBonus(next.overlayTerrainType, Tile.YieldType.Food) <= 0))
						continue;
					downstream[next] = current;
					if (!next.HasCity() && worker.CanPerformTerraformAction(job, next)) {
						List<Tile> chain = [];
						for (Tile t = next; t != null; t = downstream[t])
							if (!t.HasCity())
								chain.Add(t);
						var plan = RouteJob(worker, job, next, chain);
						if (plan != null)
							return plan;
					}
					queue.Enqueue(next);
				}
			}
		}
		return null;
	}

	// Start at every town for resources. For disconnected towns, expand
	// from the local hub's network, even on islands without the capital.
	private static WorkerAIData Connect(MapUnit worker, IEnumerable<Tile> resources, HashSet<Tile> reserved) {
		var road = worker.unitType.terraformActions.FirstOrDefault(t => t.ProvidesRoad());
		var player = worker.owner;
		if (road == null || !player.HasTech(road.RequiredTech))
			return null;
		var towns = player.cities.Where(c => c.location.continent == worker.location.continent).ToList();
		if (towns.Count == 0)
			return null;
		var network = EngineStorage.gameData.GetTradeNetwork();
		var hub = towns.FirstOrDefault(c => c.IsCapital()) ?? towns.FirstOrDefault(c => network.ConnectedToCapital(player, c)) ?? towns[0];
		var isolated = towns.Where(c => !network.ConnectedToCity(hub, c.location)).Select(c => c.location).ToHashSet();
		var missing = resources.Where(t => t.continent == worker.location.continent
			&& !towns.Any(c => network.ConnectedToCity(c, t))).ToHashSet();
		var rail = worker.unitType.terraformActions.FirstOrDefault(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD);
		// Do not divert crews from the first source of a missing good.
		// For a single remaining town with no competing spur RoadTo already
		// prefers the cheapest connection.
		if (!player.isHuman && isolated.Count > 0 && (isolated.Count > 1 || missing.Count > 0)
				&& RepairSupplyLink(worker, road, hub, isolated, missing, reserved) is { } repair)
			return repair;
		if (missing.Count > 0) {
			// Finish the last gap outside a town before starting a resource
			// spur. Longer connections must not starve strategic resources.
			if (!player.isHuman && isolated.Count != 0
					&& FinishTownLink(worker, road, hub, isolated, reserved) is { } link)
				return link;
			// Connect a first source before developing spare exports. Keep
			// the ordinary search as a fallback for unreachable priorities.
			if (!player.isHuman && missing.Count > 1) {
				var available = hub.GetAccessibleResources(EngineStorage.gameData);
				// Work from the local hub, including on islands without a
				// capital connection. A single domestic source can also
				// replace a rail input currently available only by import.
				if (rail != null && player.HasTech(rail.RequiredTech)) {
					var inputs = missing.Where(t => rail.RequiredResources.Contains(t.Resource)
						&& (!available.Contains(t.Resource) || network.DependsOnImport(player, t.Resource))
						&& rail.RequiredResources.All(r => r == t.Resource || available.Contains(r))).ToHashSet();
					if (inputs.Count > 0 && inputs.Count < missing.Count
							&& RoadTo(worker, road, towns, inputs, reserved) is { } supply)
						return supply;
				}
				var firstSources = missing.Where(t => !available.Contains(t.Resource)).ToHashSet();
				if (firstSources.Count > 0 && firstSources.Count < missing.Count
						&& RoadTo(worker, road, towns, firstSources, reserved) is { } first)
					return first;
			}
			var plan = RoadTo(worker, road, towns, missing, reserved);
			if (plan != null)
				return plan;
		}

		if (isolated.Count > 0 && RoadTo(worker, road, towns.Where(c => !isolated.Contains(c.location)), isolated, reserved) is { } roadPlan)
			return roadPlan;

		// Once ordinary links are in place, upgrade a continuous corridor
		// from the hub. Sea trade alone does not provide rail movement.
		if (player.isHuman || towns.Count < 2) return null;
		if (rail == null || !player.HasTech(rail.RequiredTech)) return null;
		var remaining = towns.Where(c => c != hub).Select(c => c.location).ToHashSet();
		var upgrade = RoadTo(worker, rail, [hub], remaining, reserved);
		// RoadTo removes every reached target. Air and sea trade can hide
		// a missing land connection even on the same continent. Prepare a
		// roadbed for priority towns only if the hub can supply the rails.
		if (upgrade != null || remaining.Count == 0
				|| !rail.RequiredResources.All(r => network.HasTradeAccess(hub.location, player, r)))
			return upgrade;
		remaining.RemoveWhere(t => !RailPriority(t.cityAtTile) || !network.ConnectedToCity(hub, t));
		return remaining.Count == 0 ? null : RoadTo(worker, road, [hub], remaining, reserved);
	}

	// A sea trade segment can run next to the gap but only a land
	// connection can be extended by building a road here.
	private static bool BordersNetwork(Tile gap, City town, TradeNetwork network) =>
		gap.neighbors.Values.Any(n => network.ConnectedToCity(town, n) && n.IsLand());

	private static bool StillNeedsLink(MapUnit worker, Tile gap, City hub, City town) {
		if (hub.owner != worker.owner || town.owner != worker.owner || !Accessible(worker, gap) || gap.IsRoaded())
			return false;
		var game = EngineStorage.gameData;
		var network = game.GetTradeNetwork();
		return !network.ConnectedToCity(hub, town.location)
			&& BordersNetwork(gap, hub, network) && BordersNetwork(gap, town, network)
			&& hub.GetLuxuries(game).Keys.Except(town.GetLuxuries(game).Keys).Any();
	}

	// A nearby network can supply a town even when neither side is
	// connected to the capital. Count distinct goods, not export copies.
	internal static WorkerAIData RestoreHarvestLink(MapUnit worker, IEnumerable<City> towns, HashSet<Tile> reserved) {
		var game = EngineStorage.gameData;
		var road = worker.unitType.terraformActions.FirstOrDefault(t => t.ProvidesRoad());
		if (road == null || !worker.owner.HasTech(road.RequiredTech)) return null;
		var network = game.GetTradeNetwork();
		foreach (var town in towns) {
			if (!town.residents.Any(r => !r.isResisting && !r.IsLaborer)) continue;
			var current = town.GetLuxuries(game);
			foreach (var source in worker.owner.cities) {
				if (source.location.continent != town.location.continent || network.ConnectedToCity(town, source.location)) continue;
				int extra = source.GetLuxuries(game).Keys.Count(r => !current.ContainsKey(r));
				if (extra == 0) continue;
				foreach (var gap in worker.location.GetTilesWithinTileSquare(1).OrderBy(t => t.DistanceTo(worker.location))) {
					if (reserved.Contains(gap) || !StillNeedsLink(worker, gap, source, town)
							|| !worker.CanPerformTerraformAction(road, gap)
							|| !CityTileAssignmentAI.RestoresHarvest(town, game, newLuxuries: extra)
							|| RouteJob(worker, road, gap) is not { } plan) continue;
					plan.supplyLink = (source, town);
					return plan;
				}
			}
		}
		// Preserve immediate repairs across all towns before looking
		// for a longer project. Replan after each completed section.
		foreach (var town in towns) {
			var current = town.GetLuxuries(game);
			foreach (var source in worker.owner.cities) {
				if (source.location.continent != town.location.continent || network.ConnectedToCity(town, source.location)) continue;
				int extra = source.GetLuxuries(game).Keys.Count(r => !current.ContainsKey(r));
				if (extra > 0 && CityTileAssignmentAI.RestoresHarvest(town, game, newLuxuries: extra)
						&& RoadTo(worker, road, [source], [town.location], reserved, supply: true) is { } plan) {
					plan.harvestTarget = town;
					return plan;
				}
			}
		}
		return null;
	}

	internal static WorkerAIData PrepareApproach(MapUnit worker, HashSet<Tile> reserved) {
		var player = worker.owner;
		if (player.isHuman || player.campaign is not { Overseas: false, Launched: true, Objective: not null } campaign)
			return null;
		var game = EngineStorage.gameData;
		var enemy = game.players.Find(p => p.id == campaign.Enemy);
		if (enemy == null || !PlayerRelationship.AtWar(player, enemy)) return null;
		var target = enemy.cities.FirstOrDefault(c => c.id == campaign.Objective);
		var source = player.cities.FirstOrDefault(c => c.id == campaign.Muster);
		if (target == null || source == null || !player.tileKnowledge.isTileKnown(target.location)
				|| target.location.continent != worker.location.continent || source.location.continent != worker.location.continent
				|| worker.location.DistanceTo(target.location) > 6 || source.GetLuxuries(game).Count == 0) return null;
		var road = worker.unitType.terraformActions.FirstOrDefault(t => t.ProvidesRoad());
		if (road == null || !player.HasTech(road.RequiredTech)) return null;
		// Stop on our side of the border. Do not assume enemy roads survive capture.
		var goals = target.location.GetTilesWithinTileSquare(2).Where(t => Accessible(worker, t)
			&& t.OwningPlayer() == player && t.neighbors.Values.Any(n => player.tileKnowledge.isTileKnown(n)
				&& n.IsLand() && n.OwningPlayer() == enemy)).ToHashSet();
		var network = game.GetTradeNetwork();
		if (goals.Count == 0 || goals.Any(t => network.ConnectedToCity(source, t))) return null;
		var plan = RoadTo(worker, road, [source], goals, reserved, supply: true, domestic: true);
		if (plan != null) plan.advanceTarget = target;
		return plan;
	}

	// One broken road can cut a captured city off from luxuries and
	// tie up its farmers as entertainers. Check both ends of the gap,
	// including road segments that already extend beyond the city gates.
	private static WorkerAIData RepairSupplyLink(MapUnit worker, Terraform road, City hub,
			HashSet<Tile> isolated, HashSet<Tile> missing, HashSet<Tile> reserved) {
		var game = EngineStorage.gameData;
		var network = game.GetTradeNetwork();
		var towns = isolated.Select(t => t.cityAtTile).Where(c => c.RecentlyConquered(game)
			&& (c.ResisterCount() > 0 || c.FoodGrowthPerTurn() < 0 || c.residents.Any(r => r.citizenType.Luxuries > 0))).ToList();
		if (towns.Count == 0) return null;
		var goods = hub.GetAccessibleResources(game);
		if (missing.Any(t => !goods.Contains(t.Resource))) return null;
		goods.RemoveWhere(r => r.Category != ResourceCategory.LUXURY);
		if (goods.Count == 0) return null;
		towns.RemoveAll(c => !goods.Except(c.GetLuxuries(game).Keys).Any());
		if (towns.Count == 0) return null;
		// Only interrupt the normal road plan for a local repair. Distant
		// gaps remain candidates for the least-cost network search.
		foreach (var gap in worker.location.GetTilesWithinTileSquare(1).Where(t => Accessible(worker, t)
				&& !t.IsRoaded() && !t.HasCity() && !reserved.Contains(t)
				&& BordersNetwork(t, hub, network)).OrderBy(t => t.DistanceTo(worker.location))) {
			var town = towns.FirstOrDefault(c => BordersNetwork(gap, c, network));
			if (town != null && worker.CanPerformTerraformAction(road, gap) && RouteJob(worker, road, gap) is { } link) {
				link.supplyLink = (hub, town);
				return link;
			}
		}
		return null;
	}

	internal static WorkerAIData FinishTownLink(MapUnit worker, Terraform road, City hub, IEnumerable<Tile> isolated, HashSet<Tile> reserved) {
		var network = EngineStorage.gameData.GetTradeNetwork();
		foreach (var gap in isolated.SelectMany(t => t.neighbors.Values).Distinct().Where(t => Accessible(worker, t)
				&& !t.IsRoaded() && !t.HasCity() && !reserved.Contains(t)
				&& t.neighbors.Values.Any(n => network.ConnectedToCity(hub, n)))
				.OrderBy(t => t.DistanceTo(worker.location))) {
			if (worker.CanPerformTerraformAction(road, gap) && RouteJob(worker, road, gap) is { } link)
				return link;
		}
		return null;
	}

	private static bool RailPriority(City town) =>
		town.owner.campaign?.Muster == town.id || DomesticAI.IsIndustrialCenter(town);

	// Prefer a short stretch of new road over an expensive shortcut across
	// mountains. Break equal construction costs by route length and FIFO order.
	private static WorkerAIData RoadTo(MapUnit worker, Terraform road, IEnumerable<City> starts,
			HashSet<Tile> targets, HashSet<Tile> reserved, bool supply = false, bool domestic = false) {
		bool rail = road.Improvement.key == Tile.TileOverlays.RAILROAD;
		bool Gap(Tile t) => !t.HasCity() && !(rail ? t.HasRailroad() : t.IsRoaded());
		PriorityQueue<Tile, (int work, int steps, int order)> queue = new();
		Dictionary<Tile, Tile> parent = [];
		int order = 0;
		foreach (City town in starts.OrderBy(c => c.location.DistanceTo(worker.location))) {
			parent[town.location] = null;
			queue.Enqueue(town.location, (0, 0, order++));
		}
		WorkerAIData PlanGaps(Tile target) {
			List<Tile> gaps = [];
			for (Tile t = target; t != null; t = parent[t])
				if (Gap(t) && !reserved.Contains(t))
					gaps.Add(t);
			foreach (var gap in gaps.OrderBy(t => t.DistanceTo(worker.location)))
				if (RouteJob(worker, road, gap) is { } plan && (!supply ||
						(plan.pathToDestination.PathLength() <= 4 && plan.pathToDestination.path.All(t =>
							(!domestic || t.OwningPlayer() == worker.owner) && FortificationAI.Safe(worker.owner, t)))))
					return plan;
			return null;
		}

		WorkerAIData best = null;
		int bestScore = int.MaxValue;
		while (queue.TryDequeue(out Tile tile, out var cost)) {
			// Costs only increase. Prefer a factory or muster point by up to
			// one extra plain tile, without delaying a one-work finish.
			if (cost.work >= bestScore || (supply && cost.work > 4)) break;
			if (targets.Remove(tile)) {
				int penalty = rail && cost.work > 1 && !RailPriority(tile.cityAtTile) ? 2 : 0;
				int score = cost.work + penalty;
				if (cost.work > 0 && score < bestScore && PlanGaps(tile) is { } plan) {
					if (penalty == 0) return plan;
					best = plan;
					bestScore = score;
				}
				if (targets.Count == 0)
					break;
			}
			foreach (Tile next in tile.neighbors.Values) {
				// The cost of entering a square is independent of its parent,
				// so its first popped predecessor is already the cheapest.
				if (parent.ContainsKey(next) || !Accessible(worker, next) || (domestic && next.OwningPlayer() != worker.owner))
					continue;
				int work = 0;
				if (Gap(next)) {
					if (rail && !next.IsRoaded()) continue;
					if (supply && !FortificationAI.Safe(worker.owner, next)) continue;
					if (!worker.CanPerformTerraformAction(road, next))
						continue;
					work = Math.Max(1, next.overlayTerrainType.movementCost);
				}
				parent[next] = tile;
				queue.Enqueue(next, (cost.work + work, cost.steps + 1, order++));
			}
		}
		return best;
	}
}
