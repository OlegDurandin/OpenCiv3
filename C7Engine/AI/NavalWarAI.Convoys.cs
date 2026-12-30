using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.Pathing;
using C7GameData;

namespace C7Engine.AI;

internal sealed partial class NavalWarAI {
	// End-of-turn positions covered by an escort. Fire only after all
	// groups have arrived, when the landing objectives are known.
	private readonly Dictionary<Tile, MapUnit> screens = new();

	private static int Steps(MapUnit ship) => (int)System.Math.Ceiling(ship.movementPoints.remaining);

	private bool AvailableEscort(MapUnit ship) => ship.owner == player && !assigned.Contains(ship)
		&& !ship.IsLoaded() && !ship.unitType.immobile && ship.movementPoints.canMove && ship.CanAttack()
		&& (Warship(ship.unitType) || (Transport(ship.unitType) && ship.IsEmpty()));

	private (MapUnit ship, TilePath route) FindEscort(IEnumerable<MapUnit> ships, Tile destination, bool immediate) {
		bool airRaid = ModernizationAI.AirThreat(player, destination) > 0;
		var candidates = ships.Where(AvailableEscort)
			.Where(s => !immediate || s.location.DistanceTo(destination) <= Steps(s))
			.OrderBy(s => s.location.DistanceTo(destination) > Steps(s))
			.ThenByDescending(s => Warship(s.unitType))
			.ThenByDescending(s => airRaid ? s.unitType.airDefense : 0)
			.ThenByDescending(s => s.unitType.detectInvisible)
			.ThenByDescending(s => s.unitType.hasRadar)
			.ThenBy(s => s.location.DistanceTo(destination));
		(MapUnit ship, TilePath route) fallback = default;
		foreach (var ship in candidates) {
			if (Route(ship, [destination]) is not TilePath route) continue;
			if (route.PathLength() <= Steps(ship)) return (ship, route);
			// A close ship across a peninsula may be several turns away.
			// Keep looking for immediate cover before recalling a distant ship.
			if (!immediate && (fallback.ship == null || route.PathLength() < fallback.route.PathLength()))
				fallback = (ship, route);
		}
		return fallback;
	}

	// Early fleets use the same hull for transport and protection.
	// Keep the last armed hull empty only when the embarked force can
	// already handle the known defense. Preserve a planned second lift.
	private bool KeepForCover(MapUnit ship, TilePath path, Tile objective) {
		if (!AvailableEscort(ship) || path.PathLength() == 0 || ship.location.unitsOnTile.Any(u =>
			u != ship && AvailableEscort(u) && !u.RisksSinkingAt(path.PeekNext()))) return false;
		var loaded = crossings.Where(c => c.ship.location == ship.location && c.objective == objective
			&& c.path.destination == path.destination && c.ship.movementPoints.canMove).Select(c => c.ship).ToHashSet();
		if (loaded.Count == 0 || (objective == objectiveCity && loaded.Count < 2)) return false;
		var troops = ship.location.unitsOnTile.Where(u => u.flagOrigin == null && LandingTroop(u) && loaded.Any(u.IsLoadedIn)).ToList();
		return troops.Count >= 2 && LandWarAI.CanPressAttack(player, objective, null,
			troops.Count, troops.Sum(LandWarAI.Attack));
	}

	// Load all holds before deciding which armed transports are spare.
	// Rebuild the groups each turn, including after a save or a lost ship.
	private async Task SailConvoys() {
		foreach (var convoy in crossings.GroupBy(c => (c.ship.location, c.path.destination))
			.OrderByDescending(g => g.Count())) {
			Tile departure = convoy.Key.Item1;
			await SailGroup(convoy.Select(c => (c.ship, c.path)).ToList());
			foreach (var (ship, path, beach, objective) in convoy) {
				if (ship.location != departure && ship.hitPointsRemaining > 0 && objective == objectiveCity
						&& objective != null && ScenarioAI.RelicObjective(player, objective)
						&& player.campaign is { } plan && plan.LastRelicConvoyMove != EngineStorage.gameData.turn) {
					var game = EngineStorage.gameData;
					player.campaign = plan with { LastRelicConvoyMove = game.turn, WaitingTransport = null };
					game.scenarioTrace?.Invoke(player, $"convoy/{objective.cityAtTile?.name}/{ship.location.DistanceTo(objective)}");
				}
				if (ship.location == beachhead && beach == beachhead && beach.cityAtTile?.owner == player) {
					foreach (var troop in beach.unitsOnTile.Where(u => u.IsLoadedIn(ship)).ToList())
						troop.UnboardTransport(ship);
					continue;
				}
				if (ship.location == path.destination && player.tileKnowledge.isActiveTile(beach)
					&& (beach.HasCity() || OpenBeach(beach))
					&& ship.location.unitsOnTile.Any(u => u.IsLoadedIn(ship) && u.movementPoints.canMove)) {
					landings.Add((ship, beach, objective));
				}
			}
		}
	}

	// Land command has already reserved garrisons and dealt with local
	// threats. Bring one replacement wave to the docks during the crossing.
	private async Task StageReserves(List<MapUnit> ships) {
		if (muster == null) return;
		var ferries = ships.Where(s => Transport(s.unitType) && (s.location.IsWater() || s.location == beachhead)
			&& (s.IsEmpty() || crossings.Any(c => c.ship == s && c.objective == objectiveCity))).ToList();
		if (ferries.Count == 0) return;
		int remaining = System.Math.Min(4, ferries.Sum(s => s.Capacity()));
		var reserves = player.units.Where(u => !assigned.Contains(u) && LandWarAI.CanMobilize(u)
				&& LandingTroop(u) && ferries.Any(s => CanCarry(s.unitType, u.unitType)) && u.location.continent == muster.continent
				&& u.location.DistanceTo(muster) <= 8 && u.movementPoints.canMove)
			.OrderBy(u => u.location.DistanceTo(muster)).ThenByDescending(LandWarAI.Attack).ToList();
		foreach (var troop in reserves) {
			if (troop.location != muster) {
				var path = PathingAlgorithmChooser.GetAlgorithm(troop)
					.PathFrom(troop.location, muster, troop);
				if (path.PathLength() <= 0) continue;
				await LandWarAI.March(troop, path);
			}
			Assign(troop);
			if (--remaining == 0) break;
		}
	}

	private async Task SailGroup(List<(MapUnit ship, TilePath path)> group) {
		var (lead, course) = group[0];
		int pace = group.Min(c => System.Math.Min(Steps(c.ship), c.path.PathLength()));
		var waypoints = course.path.Take(pace).Prepend(lead.location).ToList();
		var escorts = player.units.Where(AvailableEscort).ToList();
		// Prefer a rendezvous at full speed. Shorten this leg only when
		// the escort can actually meet us. Never wait out at sea.
		for (int i = pace; i >= 0; i--) {
			Tile stop = waypoints[i];
			if (i == 0 && pace > 0 && !stop.HasCity()) break;
			if (screens.ContainsKey(stop)) {
				pace = i;
				break;
			}
			var escort = FindEscort(escorts, stop, immediate: true);
			if (escort.ship == null || (i == 0 && pace > 0 && escort.ship.location == stop)) continue;
			await Sail(escort.ship, escort.route);
			if (escort.ship.location == stop) {
				pace = i;
				screens[stop] = escort.ship;
			}
			break;
		}
		foreach (var (ship, path) in group) {
			await Sail(ship, path, maxSteps: pace);
		}
	}
}
