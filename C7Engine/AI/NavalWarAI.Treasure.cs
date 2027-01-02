using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.Pathing;
using C7Engine.AI.UnitAI;
using C7GameData;

namespace C7Engine.AI;

internal sealed partial class NavalWarAI {
	// The escort owns the objective even at sea. Rebuild routes from current
	// knowledge each turn so a reload or lost port doesn't strand the mission.
	private async Task DeliverTreasure(List<MapUnit> ships, GameData game) {
		var goals = ScenarioFlags.KnownGoals(game, player)
			.Where(t => t.OwningPlayer() is not Player host || host == player).ToList();
		var transports = ships.Where(s => Transport(s.unitType)).ToList();
		if (transports.Count == 0) return;

		// A loaded treasure vessel must never be reassigned to an invasion.
		foreach (var ship in transports.Where(s => !s.IsEmpty() && !assigned.Contains(s))) {
			var cargo = ship.location.unitsOnTile.Where(u => u.IsLoadedIn(ship)).ToList();
			if (!cargo.Any(u => u.flagOrigin != null && !u.unitType.isFlag)) continue;
			if (goals.Count == 0 && objectiveCity != null && ScenarioAI.RelicObjective(player, objectiveCity)) {
				// The invasion owns mixed cargo until the soldiers disembark.
				// Keep the carrier aboard offshore only while the siege is live.
				if (cargo.Any(u => u.flagOrigin == null && LandingTroop(u))) continue;
				if (ship.location.DistanceTo(objectiveCity) <= 3 && player.units.Any(u => !u.IsLoaded()
						&& u.flagOrigin == null && LandingTroop(u) && u.location.DistanceTo(objectiveCity) <= 2)) {
					Assign(ship);
					assigned.UnionWith(cargo);
					continue;
				}
			}
			Assign(ship);
			assigned.UnionWith(cargo);
			await ReturnTreasure(ship, cargo, goals);
		}

		if (goals.Count == 0) return;
		foreach (var escort in player.units.Where(u => !u.IsLoaded() && !assigned.Contains(u)
				&& u.flagOrigin != null && !u.unitType.isFlag && u.CanDefendOnLand()).ToList()) {
			// A previous pickup may already have taken several escorts from this port.
			if (assigned.Contains(escort) || escort.IsLoaded() || escort.flagOrigin == null) continue;
			if (goals.Any(t => t.continent == escort.location.continent)) {
				// A captured shrine across a bay can share the home continent.
				// Leave direct deliveries to the normal overland orders.
				if (!game.victoryConditions.ReverseCaptureTheFlag || goals.Contains(escort.location)
						|| VictoryLocationAI.Deliver(escort, game) != null) continue;
			}
			// Reserve the escort even when no charted crossing is open yet.
			Assign(escort);
			await CollectTreasure(escort, transports, goals);
		}
		if (ScenarioAI.ShipsTreasure(game) && player.campaign == null)
			await StageTreasureShip(transports, goals, game);
	}

	// After serving existing cargo, send one free hull ahead of a scheduled
	// shipment. Recheck the resource, escort and both sea lanes each turn.
	private async Task StageTreasureShip(List<MapUnit> transports, List<Tile> goals, GameData game) {
		foreach (var dock in ports.Where(p => goals.All(g => p.continent != g.continent))) {
			var city = dock.cityAtTile;
			int wait = city.constructed_buildings
				.Where(cb => ScenarioAI.ProducesTreasure(cb.building) && city.IsBuildingActive(cb.building)
					&& cb.building.requiredResources.All(city.GetAccessibleResources(game).Contains))
				.Select(cb => Math.Max(1, cb.building.unitFrequency - city.unitProductionTurns.GetValueOrDefault(cb.building)))
				.DefaultIfEmpty(int.MaxValue).Min();
			if (wait > 6 || wait >= game.timeOptions.turnLimit - game.turn) continue;
			var guard = dock.unitsOnTile.FirstOrDefault(u => u.owner == player && !u.IsLoaded()
				&& u.flagOrigin == null && u.CanDefendOnLand() && u.IsLoadable());
			if (guard == null) continue;
			foreach (var ship in transports.Where(s => !assigned.Contains(s) && s.IsEmpty()
					&& guard.GetTransportsToBoard(s.location).Contains(s)).OrderBy(s => s.location.DistanceTo(dock))) {
				if (Route(ship, [dock]) is not TilePath approach) continue;
				var preview = ship.unitType.GetInstance(ID.None(ship.unitType.name), ship.unitType, player, location: dock);
				if (TreasureRoute(preview, goals).route == null) continue;
				await Sail(ship, approach);
				return;
			}
		}
	}

	private async Task CollectTreasure(MapUnit escort, List<MapUnit> transports, List<Tile> goals) {
		var available = transports.Where(s => s.IsEmpty() && !assigned.Contains(s)
			&& escort.GetTransportsToBoard(s.location).Contains(s)).ToList();
		if (available.Count == 0) return;
		foreach (var dock in ports.Where(t => t.continent == escort.location.continent)
				.OrderBy(t => t.DistanceTo(escort.location))) {
			TilePath approach = null;
			if (escort.location != dock) {
				approach = PathingAlgorithmChooser.GetAlgorithm(escort).PathFrom(escort.location, dock, escort);
				if (approach?.PathLength() is not > 0) continue;
			}
			// A nearer dock can face the wrong sea. Check both legs before moving either unit.
			foreach (var ship in available.OrderBy(s => s.location.DistanceTo(dock))) {
				if (Route(ship, [dock]) is not TilePath pickup) continue;
				var preview = ship.unitType.GetInstance(ID.None(ship.unitType.name), ship.unitType, player, location: dock);
				if (TreasureRoute(preview, goals).route == null) continue;
				if (approach != null) await LandWarAI.March(escort, approach);
				await Sail(ship, pickup);
				if (escort.location == dock && ship.location == dock && escort.movementPoints.canMove
						&& escort.GetTransportsToBoard(dock).Contains(ship)) {
					escort.BoardTransport(ship);
					var cargo = new List<MapUnit> { escort };
					foreach (var other in dock.unitsOnTile.Where(u => u.owner == player && !assigned.Contains(u)
							&& !u.IsLoaded() && u.flagOrigin != null && !u.unitType.isFlag && u.movementPoints.canMove).ToList()) {
						if (ship.IsFull()) break;
						if (!other.GetTransportsToBoard(dock).Contains(ship)) continue;
						Assign(other);
						other.BoardTransport(ship);
						cargo.Add(other);
					}
					await ReturnTreasure(ship, cargo, goals);
				}
				return;
			}
		}
	}

	private (TilePath route, Tile beach) TreasureRoute(MapUnit ship, List<Tile> goals) {
		var direct = goals.Where(ports.Contains).ToHashSet();
		if (Route(ship, direct) is TilePath port) return (port, null);

		// A newly secured inland objective may have no friendly port.
		// Land only on a charted, friendly beach one step from the goal.
		if (EngineStorage.gameData.victoryConditions.ReverseCaptureTheFlag) {
			Dictionary<Tile, Tile> stations = new();
			foreach (var goal in goals.Where(g => g.cityAtTile?.owner == player)) {
				foreach (var beach in goal.neighbors.Values.Where(t => OpenBeach(t) && t.OwningPlayer() == player
						&& !t.overlayTerrainType.impassable)) {
					foreach (var water in beach.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsWater()))
						stations.TryAdd(water, beach);
				}
			}
			if (Route(ship, stations.Keys.ToHashSet()) is TilePath crossing)
				return (crossing, stations[crossing.destination]);
		}

		// For more distant inland goals, finish overland from a friendly
		// port. Never take a zero-length ferry back to the pickup dock.
		var docks = ports.Where(p => goals.Any(g => g.continent == p.continent
			&& (ship.location.IsWater() || ship.location.continent != g.continent))).ToHashSet();
		return (Route(ship, docks), null);
	}

	private async Task ReturnTreasure(MapUnit ship, List<MapUnit> cargo, List<Tile> goals) {
		var (route, beach) = TreasureRoute(ship, goals);
		if (route == null) {
			// If the destination fell during the crossing, get the relic
			// back to safety instead of stranding its ship indefinitely.
			route = Route(ship, ports.ToHashSet());
			if (route == null) return;
		}
		await Sail(ship, route);
		if (ship.location != route.destination || ship.hitPointsRemaining <= 0) return;
		foreach (var escort in cargo.Where(u => u.flagOrigin != null && !u.unitType.isFlag && u.IsLoadedIn(ship))) {
			if (beach != null) {
				if (escort.movementPoints.canMove && player.tileKnowledge.isActiveTile(beach) && OpenBeach(beach)
						&& escort.CanEnterPeacefully(beach, out var intent) && intent == MapUnit.Intent.MoveFreely)
					await escort.Move(ship.location.DirectionTo(beach));
				continue;
			}
			escort.UnboardTransport(ship);
			ScenarioFlags.Visit(EngineStorage.gameData, escort);
		}
	}
}
