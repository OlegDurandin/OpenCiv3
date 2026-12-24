using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.Pathing;
using C7GameData;
using static C7GameData.PlayerRelationship;

namespace C7Engine.AI;

internal sealed partial class NavalWarAI {
	// Judge the hull, never the contents of an enemy transport or a
	// submarine outside the detection radius.
	private int ThreatPriority(Tile tile) {
		if (!tile.IsWater() || !player.tileKnowledge.isActiveTile(tile)) return 0;
		int priority = 0;
		foreach (var unit in tile.unitsOnTile) {
			if (!unit.IsWaterUnit() || unit.owner.isBarbarians || !AtWar(player, unit.owner) || !unit.IsVisibleTo(player))
				continue;
			if (Transport(unit.unitType) || unit.unitType.canCarryAircraft) return 3;
			priority = System.Math.Max(priority, unit.unitType.invisible ? 2 : 1);
		}
		return priority;
	}

	private bool CanEngage(MapUnit ship, Tile tile) {
		double attack = LandWarAI.Attack(ship);
		return ship.CanAttackThisTurn() && !tile.UnitsVisibleTo(player).Any(u =>
			u.IsWaterUnit() && AtWar(player, u.owner) && u.DefensiveValue(ship) > 1.5 * attack);
	}

	private async Task DefendCoast(List<MapUnit> warships) {
		if (ports.Count == 0 || warships.All(assigned.Contains)) return;

		// Once convoys have their escorts, respond to imminent landings
		// before sending the rest of the fleet to blockade foreign ports.
		var incursions = player.tileKnowledge.activeTiles.Where(EnemyShip)
			.Select(t => (tile: t, distance: ports.Min(p => p.DistanceTo(t))))
			.Where(t => t.distance <= 3).OrderByDescending(t => ThreatPriority(t.tile))
			.ThenBy(t => t.distance).ToList();
		foreach (var (tile, _) in incursions) {
			if (!EnemyShip(tile)) continue;
			foreach (var ship in warships.Where(s => !assigned.Contains(s) && s.location.DistanceTo(tile) <= 6)
				.OrderBy(s => s.location.DistanceTo(tile)).ThenByDescending(LandWarAI.Attack)) {
				if (await Fire(ship, tile)) break;
				if (!CanEngage(ship, tile) || Route(ship, [tile], attack: true) is not TilePath route
					|| route.PathLength() > ship.movementPoints.remaining + 1) continue;
				await Sail(ship, route, attack: true);
				break;
			}
		}

		// Screen the most important nearby harbor. Pick its outward
		// approach from charted geography, then check for new contacts
		// after the detector arrives. Leave other ships for offensive duty.
		var detectors = warships.Where(s => !assigned.Contains(s) && s.unitType.detectInvisible).ToList();
		if (detectors.Count == 0 || targets.Count == 0) return;
		foreach (var port in ports.OrderByDescending(p => p.cityAtTile.ActiveBuildings().Any(b => b.allowsWaterTrade))
			.ThenByDescending(p => p.cityAtTile.IsCapital())) {
			var patrol = detectors.Where(s => s.location.DistanceTo(port) <= 3)
				.OrderBy(s => s.location.DistanceTo(port)).FirstOrDefault();
			if (patrol == null) continue;
			Tile front = targets.MinBy(t => t.DistanceTo(port));
			foreach (Tile approach in Approaches(player, port).OrderBy(t => t.DistanceTo(front))
				.ThenBy(t => t.DistanceTo(patrol.location))) {
				if (Route(patrol, [approach]) is not TilePath route || route.PathLength() > patrol.movementPoints.remaining)
					continue;
				await Sail(patrol, route);
				if (patrol.movementPoints.canMove && !await Fire(patrol)) {
					// Submarines can detect each other but have no naval guns.
					// A contact next to the patrol can still be attacked directly.
					var contact = patrol.location.neighbors.Values.FirstOrDefault(t => Tile.IsTileValid(t)
						&& EnemyShip(t) && CanEngage(patrol, t));
					if (contact != null && Route(patrol, [contact], attack: true) is TilePath strike
						&& strike.PathLength() == 1) {
						await Sail(patrol, strike, attack: true);
					}
				}
				return;
			}
		}
	}
}
