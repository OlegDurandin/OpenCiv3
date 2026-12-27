using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.Pathing;
using C7GameData;

namespace C7Engine.AI;

internal sealed partial class NavalWarAI {
	// The escort owns the objective even at sea. Rebuild routes from current
	// knowledge each turn so a reload or lost port doesn't strand the mission.
	private async Task DeliverTreasure(List<MapUnit> ships, GameData game) {
		var goals = ScenarioFlags.KnownGoals(game, player).ToList();
		var transports = ships.Where(s => Transport(s.unitType)).ToList();
		if (transports.Count == 0) return;

		// A loaded treasure vessel must never be reassigned to an invasion.
		foreach (var ship in transports.Where(s => !s.IsEmpty() && !assigned.Contains(s))) {
			var cargo = ship.location.unitsOnTile.Where(u => u.IsLoadedIn(ship)).ToList();
			if (!cargo.Any(u => u.flagOrigin != null && !u.unitType.isFlag)) continue;
			Assign(ship);
			assigned.UnionWith(cargo);
			await ReturnTreasure(ship, cargo, goals);
		}

		if (goals.Count == 0) return;
		foreach (var escort in player.units.Where(u => !u.IsLoaded() && !assigned.Contains(u)
				&& u.flagOrigin != null && !u.unitType.isFlag && u.CanDefendOnLand()).ToList()) {
			// A previous pickup may already have taken several escorts from this port.
			if (assigned.Contains(escort) || escort.IsLoaded() || escort.flagOrigin == null
					|| goals.Any(t => t.continent == escort.location.continent)) continue;
			// Reserve the escort even when no charted crossing is open yet.
			Assign(escort);
			await CollectTreasure(escort, transports, goals);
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
				if (TreasureRoute(preview, goals) == null) continue;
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

	private TilePath TreasureRoute(MapUnit ship, List<Tile> goals) {
		// Prefer a direct delivery. An inland capital requires a landing at
		// a friendly port followed by the normal land delivery order.
		var direct = goals.Where(ports.Contains).ToHashSet();
		return Route(ship, direct) ?? Route(ship, ports.Where(p => goals.Any(g => g.continent == p.continent)).ToHashSet());
	}

	private async Task ReturnTreasure(MapUnit ship, List<MapUnit> cargo, List<Tile> goals) {
		var route = TreasureRoute(ship, goals);
		if (route == null) return;
		await Sail(ship, route);
		if (ship.location != route.destination || ship.hitPointsRemaining <= 0) return;
		foreach (var escort in cargo.Where(u => u.flagOrigin != null && !u.unitType.isFlag && u.IsLoadedIn(ship))) {
			escort.UnboardTransport(ship);
			ScenarioFlags.Visit(EngineStorage.gameData, escort);
		}
	}
}
