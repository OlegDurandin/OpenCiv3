using System.Collections.Generic;
using System.Linq;
using C7Engine.AI;
using C7GameData;
using C7GameData.AIData;

namespace C7Engine;

public partial class WorkerAI {
	private City crewTarget;
	private bool approaching;
	private int crewFinishTurn;

	// Combat units have moved, so this also sees towns taken outside a campaign.
	internal static void CoordinateRoads(Player player, HashSet<MapUnit> assigned) {
		if (player.isHuman || player.isBarbarians) return;
		var game = EngineStorage.gameData;
		var workers = player.units.Where(w => w.unitType.isWorker && !w.unitType.isSettler
			&& !assigned.Contains(w) && !w.IsLoaded() && w.movementPoints.canMove && w.automationTarget == null
			&& (w.currentAI == null || w.currentAI is WorkerAI)).ToList();
		if (workers.Count < 2) return;

		foreach (var town in player.cities.Where(c => c.RecentlyConquered(game))
				.OrderByDescending(c => c.lastConquestTurn == game.turn)) {
			bool recovering = town.lastConquestTurn == game.turn && town.residents.Count >= 6 && town.ResisterCount() >= 2;
			// The first harvest can look healthy while most residents resist.
			// Later, require a food deficit that the extra goods can actually fix.
			if (recovering && town.foodStored + town.FoodGrowthPerTurn() >=
					CityTileAssignmentAI.PotentialReturns(town, game) * town.FoodPerCitizen) continue;
			if (!recovering && (town.FoodGrowthPerTurn() >= 0
					|| !town.residents.Any(r => !r.isResisting && !r.IsLaborer))) continue;
			var local = town.GetLuxuries(game);
			var network = game.GetTradeNetwork();
			var sources = player.cities.Where(c => c.location.continent == town.location.continent
				&& !network.ConnectedToCity(town, c.location))
				.Select(c => (city: c, extra: c.GetLuxuries(game).Keys.Count(r => !local.ContainsKey(r))))
				.Where(s => s.extra >= (recovering ? 2 : 1)).ToList();
			if (sources.Count == 0) continue;
			foreach (var gap in town.location.GetTilesWithinTileSquare(3).Where(t => Tile.IsTileValid(t)
					&& player.tileKnowledge.isTileKnown(t) && t.IsLand() && !t.IsRoaded() && !t.HasCity()
					&& BordersNetwork(t, town, network)).OrderBy(t => t.DistanceTo(town.location))) {
				int extra = sources.Where(s => BordersNetwork(gap, s.city, network)).Select(s => s.extra).DefaultIfEmpty().Max();
				if (extra == 0 || (!recovering && !CityTileAssignmentAI.RestoresHarvest(town, game, newLuxuries: extra))) continue;
				if (SendPair(workers, town, gap, false)) return;
			}
		}
		PrepareFrontRoad(player, workers, game);
	}

	private static void PrepareFrontRoad(Player player, List<MapUnit> workers, GameData game) {
		// Idle crews behind a land offensive can prepare the rear section
		// of a short break. Never assume that the enemy road is ours yet.
		var spare = workers.Where(w => w.WorkerJob == null && (w.currentAI == null ||
			w.currentAI is WorkerAI ai && (ai.HasNoPlan || ai.crewTarget != null && ai.data.destination.IsRoaded()))).ToList();
		if (spare.Count < 2) return;
		foreach (var group in spare.GroupBy(w => w.location).Where(g => g.Count() >= 2)) {
			var start = group.Key;
			foreach (var enemy in game.players.Where(p => p != player && !p.isBarbarians && PlayerRelationship.AtWar(player, p))) {
				foreach (var city in enemy.cities.Where(c => player.tileKnowledge.isTileKnown(c.location)
						&& c.location.continent == start.continent && c.location.DistanceTo(start) <= 8)) {
					if (player.units.Count(u => !u.IsLoaded() && u.CanAttack() && u.IsLandUnit()
							&& u.location.DistanceTo(city.location) <= 5) < 4) continue;
					var network = game.GetTradeNetwork();
					var hub = player.cities.FirstOrDefault(c => network.ConnectedToCity(c, start) && c.GetLuxuries(game).Count >= 3);
					if (hub == null) continue;
					bool Open(Tile t) => Tile.IsTileValid(t) && player.tileKnowledge.isActiveTile(t) && t.IsLand()
						&& !t.HasCity() && !t.IsRoaded() && (t.OwningPlayer() == null || t.OwningPlayer() == player);
					bool Front(Tile t) => t.neighbors.Values.Any(n => player.tileKnowledge.isActiveTile(n)
						&& n.OwningPlayer() == enemy && n.IsRoaded() && n.DistanceTo(city.location) <= 3);
					foreach (var gap in start.GetTilesWithinTileSquare(2).Where(t => Open(t)
							&& t.DistanceTo(city.location) < start.DistanceTo(city.location) && BordersNetwork(t, hub, network)
							&& (Front(t) || t.neighbors.Values.Any(n => Open(n) && Front(n))))
							.OrderByDescending(Front)
							.ThenBy(t => t.neighbors.Values.Count(n => player.tileKnowledge.isActiveTile(n) && n.OwningPlayer() == enemy))
							.ThenBy(t => t.DistanceTo(city.location))) {
						if (SendPair(group.ToList(), city, gap, true)) return;
					}
				}
			}
		}
	}

	private static bool SendPair(List<MapUnit> workers, City town, Tile gap, bool advance) {
		var player = workers[0].owner;
		if (!FortificationAI.Safe(player, gap) || player.units.Any(u => u.WorkerJob != null && u.location == gap
				|| u.currentAI is WorkerAI ai && ai.data?.destination == gap)) return false;
		List<(MapUnit unit, WorkerAIData plan, int delay)> candidates = [];
		foreach (var w in workers) {
			if (w.location.DistanceTo(gap) > 5 || !Accessible(w, gap)) continue;
			var prior = (w.currentAI as WorkerAI)?.data;
			if (!advance && (prior?.relieveShortage == true || prior?.farmFor != null || prior?.connectingRoad == true
					|| prior?.workerMove?.CleansPollution() == true || w.WorkerJob != null &&
					(w.WorkerJob.ProvidesRoad() || w.WorkerJob.CleansPollution() || w.TurnsToCompleteTerraform(w.WorkerJob) <= 1))) continue;
			var road = w.unitType.terraformActions.FirstOrDefault(t => t.ProvidesRoad() && w.CanPerformTerraformAction(t, gap));
			if (road == null || RouteJob(w, road, gap) is not { } plan || plan.pathToDestination.path.Any(t =>
					!Accessible(w, t) || !FortificationAI.Safe(player, t))) continue;
			var moves = w.movementPoints;
			var pos = w.location;
			int delay = 0;
			foreach (var step in plan.pathToDestination.path) {
				moves.onUnitMove(TilePath.GetMovementCost(w, pos, pos.DirectionTo(step), step));
				if (!moves.canMove) {
					delay++;
					moves.reset(w.MaxMovementPoints());
				}
				pos = step;
			}
			if (delay <= 3) candidates.Add((w, plan, delay));
		}
		// The second crew must save at least one harvest. Never cancel
		// an existing job until both paths and the completion time are known.
		for (int turns = 1; turns <= 4; turns++) {
			if (candidates.Any(c => (turns - c.delay) * c.unit.workerSpeed() >=
					gap.overlayTerrainType.movementCost * c.plan.workerMove.TurnsToComplete)) return false;
			foreach (var a in candidates) {
				foreach (var b in candidates) {
					if (a.unit == b.unit || a.plan.workerMove != b.plan.workerMove) continue;
					int cost = gap.overlayTerrainType.movementCost * a.plan.workerMove.TurnsToComplete;
					float x = (turns - a.delay) * a.unit.workerSpeed();
					float y = (turns - b.delay) * b.unit.workerSpeed();
					if (x + y < cost) continue;
					foreach (var member in new[] { a, b }) {
						if (member.unit.WorkerJob != null) member.unit.resetWorkerJob();
						member.unit.Wake();
						member.unit.currentAI = new WorkerAI(member.plan) {
							crewTarget = town, approaching = advance,
							crewFinishTurn = EngineStorage.gameData.turn + turns - 1
						};
					}
					EngineStorage.gameData.scenarioTrace?.Invoke(player, advance ? "approach-pair" : "capture-pair");
					return true;
				}
			}
		}
		return false;
	}

	private bool CrewStillSafe(MapUnit worker) {
		var player = worker.owner;
		if (crewTarget.location.cityAtTile != crewTarget || (crewTarget.owner != player &&
				(!approaching || !PlayerRelationship.AtWar(player, crewTarget.owner)))) return false;
		bool Safe(Tile t) => Accessible(worker, t) && FortificationAI.Safe(player, t);
		return !data.destination.IsRoaded() && Safe(data.destination)
			&& (worker.location == data.destination || Safe(data.pathToDestination.PeekNext()));
	}
}
