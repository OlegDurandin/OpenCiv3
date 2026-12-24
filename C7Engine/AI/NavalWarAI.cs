using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.AI.UnitAI;
using C7Engine.Pathing;
using C7GameData;
using static C7GameData.PlayerRelationship;

namespace C7Engine.AI;

// Ports recruit only after the land orders have reserved garrisons and reinforcements.
// Rebuild sea routes after loading from current visibility, cargo and any reserved settlement site.
internal sealed partial class NavalWarAI {
	private readonly Player player;
	private readonly HashSet<MapUnit> assigned;
	private readonly List<Tile> ports;
	private readonly List<Tile> targets;
	private readonly Player prospectiveEnemy;
	private readonly List<(MapUnit ship, Tile beach, Tile objective)> landings = new();

	internal static bool Transport(UnitPrototype type) => type.IsSeaUnit() && type.capacity > 0
		&& type.actions.Contains(UnitAction.Unload) && !type.canCarryAircraft && !type.canCarryTacticalMissiles;

	internal static bool Warship(UnitPrototype type) => type.IsSeaUnit() && !Transport(type)
		&& !type.canCarryAircraft && !type.canCarryTacticalMissiles && type.attack > 0;

	internal static IEnumerable<Tile> KnownTargets(Player player) =>
		player.tileKnowledge.knownTiles.Where(t => t.cityAtTile is City city && !city.owner.isBarbarians
			&& AtWar(player, city.owner));

	private NavalWarAI(Player player, HashSet<MapUnit> assigned, Tile preview = null) {
		this.player = player;
		this.assigned = assigned;
		ports = player.cities.Select(c => c.location).Where(t => t.NeighborsOcean()).ToList();
		targets = preview == null ? KnownTargets(player).ToList() : [preview];
		prospectiveEnemy = preview?.cityAtTile?.owner;
	}

	// Preview the same sea lanes and beaches that the invasion will use, allowing
	// entry into the future enemy's waters only in this hypothetical search.
	internal static bool CanInvade(City port, Tile target, UnitPrototype type, List<MapUnit> wave = null) {
		if (!Transport(type) || type.capacity < 2 || type.immobile) {
			return false;
		}
		var ship = type.GetInstance(ID.None(type.name), type, port.owner, location: port.location);
		return new NavalWarAI(port.owner, new(), target).Landing(ship, wave ?? []).path != null;
	}

	internal static async Task<bool> GatherTransport(City port, Tile target, HashSet<MapUnit> assigned, int seats) {
		var fleet = new NavalWarAI(port.owner, assigned);
		foreach (var ship in port.owner.units.Where(u => Transport(u.unitType) && u.IsEmpty() && !u.unitType.immobile
				&& !assigned.Contains(u) && !u.IsLoaded())
			.OrderBy(u => u.location.DistanceTo(port.location)).ThenByDescending(u => u.FreeCapacity())) {
			if (CanInvade(port, target, ship.unitType) && fleet.Route(ship, [port.location]) is TilePath route) {
				await fleet.Sail(ship, route);
				seats -= ship.FreeCapacity();
				if (seats <= 0) {
					// Bring protection to the embarkation port during preparation.
					// Do not delay a viable invasion for a ship we don't have.
					await fleet.SendEscort(port.owner.units, port.location, preparing: true);
					return true;
				}
			}
		}
		return false;
	}

	internal static async Task Execute(Player player, HashSet<MapUnit> assigned) {
		var ships = player.units.Where(u => u.IsWaterUnit() && !u.IsLoaded() && !u.unitType.immobile
			&& (Transport(u.unitType) || Warship(u.unitType) || u.unitType.canCarryAircraft)).ToList();
		if (ships.Count == 0 || player.isHuman || player.isBarbarians) {
			return;
		}
		bool war = IsInAnyWar(player, EngineStorage.gameData.players);
		var plan = new NavalWarAI(player, assigned);
		if (!war && player.campaign == null) {
			await plan.DispatchSettlers(ships);
		}
		// Empty ships at sea can cover a convoy before returning for more troops.
		foreach (var ship in ships.Where(s => Transport(s.unitType) && !assigned.Contains(s)
				&& (!s.IsEmpty() || (war && s.location.cityAtTile?.owner == player)))
				.OrderByDescending(s => s.unitType.canCarryFootUnitsOnly)) {
			await plan.TransportTroops(ship);
		}
		foreach (var carrier in ships.Where(s => s.unitType.canCarryAircraft && !assigned.Contains(s))) {
			await plan.DeployCarrier(carrier);
		}
		if (war) {
			await plan.DeployFleet(ships);
			// Escorts fire first. Remaining bombers can then support the
			// landing before we assess the surviving defenders as one wave.
			await AirAI.SupportAssaults(player, assigned, plan.landings.Select(l => l.objective));
			foreach (var wave in plan.landings.GroupBy(l => l.beach, l => l.ship)) {
				await plan.Disembark(wave.Key, wave);
			}
		}
	}

	private void Assign(MapUnit unit) => PlayerAI.AssignForTurn(unit, assigned);

	private bool MayEnter(Tile tile) => tile.OwningPlayer() is not Player owner || owner == prospectiveEnemy || !Trespass.WouldTrespass(player, owner);

	// A single breadth-first search finds the nearest reachable member of a set
	// of ports, landing stations or enemy ships. A loaded ship's Unload intent
	// on land must never be treated as permission to sail across the land.
	private TilePath Route(MapUnit ship, HashSet<Tile> goals, bool attack = false) {
		if (goals.Count == 0) {
			return null;
		}
		Queue<Tile> open = new();
		Dictionary<Tile, Tile> previous = new() { [ship.location] = null };
		open.Enqueue(ship.location);
		while (open.TryDequeue(out Tile here)) {
			if (goals.Contains(here)) {
				Stack<Tile> steps = new();
				for (Tile t = here; t != ship.location; t = previous[t]) {
					steps.Push(t);
				}
				return new TilePath(here, new Queue<Tile>(steps));
			}
			foreach (Tile next in here.neighbors.Values) {
				if (!Tile.IsTileValid(next) || previous.ContainsKey(next)
					|| (!next.IsWater() && next.cityAtTile?.owner != player)
					|| !player.tileKnowledge.isTileKnown(next) || !MayEnter(next)
					|| GameMap.IsLandStrip(here, next) || ship.RisksSinkingAt(next)) {
					continue;
				}
				// CanEnterPeacefully also sees hidden submarines. Only use
				// observed obstacles for planning and check real collisions in Sail.
				if (next.IsImpassableTo(ship.unitType) || (player.tileKnowledge.isActiveTile(next)
					&& next.unitsOnTile.Any(u => u.owner != player && u.IsVisibleTo(player))
					&& !(attack && goals.Contains(next) && EnemyShip(next)))) {
					continue;
				}
				previous[next] = here;
				open.Enqueue(next);
			}
		}
		return null;
	}

	private async Task Sail(MapUnit ship, TilePath path, bool attack = false, int maxSteps = int.MaxValue) {
		Assign(ship);
		foreach (Tile step in path.path.Take(maxSteps)) {
			if (!ship.movementPoints.canMove || ship.RisksSinkingAt(step)) {
				break;
			}
			if (attack && step == path.destination) {
				if (ship.CanAttackThisTurn() && EnemyShip(step) && ship.CanEnter(step)) {
					await ship.Move(ship.location.DirectionTo(step));
				}
				break;
			}
			if (!ship.CanEnterPeacefully(step) || !await ship.Move(ship.location.DirectionTo(step)) || ship.location != step) {
				break;
			}
		}
	}

	private bool OpenBeach(Tile tile) => Tile.IsTileValid(tile) && player.tileKnowledge.isTileKnown(tile)
		&& tile.IsLand() && !tile.HasCity() && !tile.HasBarbarianCamp() && MayEnter(tile)
		&& (!player.tileKnowledge.isActiveTile(tile) || !tile.UnitsVisibleTo(player).Any(u => u.owner != player));

	private (TilePath path, Tile beach, Tile objective) Landing(MapUnit ship, List<MapUnit> cargo) {
		var stations = new Dictionary<Tile, (Tile beach, Tile objective)>();
		var assaults = new Dictionary<Tile, Tile>();
		bool marines = cargo.Count == 0
			? player.units.Any(u => u.unitType.amphibious && !assigned.Contains(u) && LandWarAI.CanMobilize(u))
			: cargo.All(u => u.unitType.amphibious);
		foreach (Tile city in targets.OrderByDescending(t => t.cityAtTile.id == player.campaign?.Objective)
			.ThenBy(t => ship.location.DistanceTo(t))) {
			bool local = ship.location.IsLand() ? city.continent == ship.location.continent
				: ports.Count > 0 && ports.All(p => p.continent == city.continent);
			if (local) {
				continue;
			}
			if (marines) {
				foreach (Tile water in city.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsWater())) {
					assaults.TryAdd(water, city);
				}
			}
			foreach (Tile beach in city.GetTilesWithinRankDistance(2).Where(OpenBeach)
				.Where(t => t.continent == city.continent && cargo.All(u => !t.IsImpassableTo(u.unitType)))
				.OrderBy(t => t.DistanceTo(city))) {
				foreach (Tile water in beach.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsWater())) {
					stations.TryAdd(water, (beach, city));
				}
			}
			if (city.cityAtTile.id == player.campaign?.Objective) {
				if (Route(ship, stations.Keys.ToHashSet()) is TilePath priority) {
					return (priority, stations[priority.destination].beach, city);
				}
				if (Route(ship, assaults.Keys.ToHashSet()) is TilePath assault) {
					return (assault, city, city);
				}
			}
		}
		TilePath path = Route(ship, stations.Keys.ToHashSet());
		if (path != null) {
			var station = stations[path.destination];
			return (path, station.beach, station.objective);
		}
		// A one-tile island may have no open beach at all.
		path = Route(ship, assaults.Keys.ToHashSet());
		return path == null ? (null, null, null) : (path, assaults[path.destination], assaults[path.destination]);
	}

	private static bool LandingTroop(MapUnit unit) => unit.CanAttack() && unit.CanDefendOnLand()
		&& !unit.IsArmy() && !unit.unitType.immobile && !unit.unitType.isKing && !unit.unitType.isLeader
		&& !unit.unitType.isSettler && !unit.unitType.isWorker && !unit.IsMissile();

	// Wait for a reserved seat only while its recruit is making progress.
	private async Task<bool> Embark(MapUnit ship, Tile port, Tile beach, List<MapUnit> cargo) {
		bool waiting = false;
		int places = ship.FreeCapacity();
		var recruits = player.units.Where(u => !assigned.Contains(u) && LandWarAI.CanMobilize(u)
			&& LandingTroop(u)
			&& u.movementPoints.canMove && !beach.IsImpassableTo(u.unitType)
			&& (!beach.HasCity() || u.unitType.amphibious)
			&& u.location.continent == port.continent && u.location.DistanceTo(port) <= 5
			&& u.GetTransportsToBoard(port).Contains(ship))
			.OrderBy(u => u.location.DistanceTo(port)).ThenByDescending(LandWarAI.Attack).ToList();
		foreach (MapUnit soldier in recruits) {
			if (places == 0) {
				break;
			}
			if (soldier.location != port) {
				TilePath path = PathingAlgorithmChooser.GetAlgorithm(soldier).PathFrom(soldier.location, port, soldier);
				if (path.PathLength() <= 0) {
					continue;
				}
				Tile origin = soldier.location;
				await LandWarAI.March(soldier, path);
				if (soldier.location == origin) continue;
			}
			Assign(ship);
			Assign(soldier);
			--places;
			if (soldier.location == port && soldier.movementPoints.canMove && soldier.GetTransportsToBoard(port).Contains(ship)) {
				soldier.BoardTransport(ship);
				cargo.Add(soldier);
			} else {
				waiting = true;
			}
		}
		return waiting;
	}

	private async Task TransportTroops(MapUnit ship) {
		var cargo = ship.location.unitsOnTile.Where(u => u.IsLoadedIn(ship)).ToList();
		if (cargo.FirstOrDefault(u => u.unitType.isSettler && u.settlementTarget != null) is MapUnit settler) {
			if (await ContinueExpedition(ship, settler, cargo))
				return;
			settler.settlementTarget = null;
		}
		// A scenario or saved game may already have civilians aboard. Preserve
		// their orders and bring them home instead of landing them in enemy territory.
		assigned.UnionWith(cargo);
		bool inPort = ship.location.cityAtTile?.owner == player;
		var embarkation = ports.Where(p => targets.Any(t => t.continent != p.continent)).ToHashSet();
		if (cargo.Count == 0 && !embarkation.Contains(ship.location)) {
			if (Route(ship, embarkation) is TilePath home) {
				await Sail(ship, home);
			}
			return;
		}

		var (path, beach, objective) = cargo.All(LandingTroop) ? Landing(ship, cargo) : (null, null, null);
		if (path == null) {
			if (cargo.Count == 0) {
				return;
			}
			// A treaty or a lost beachhead can end a mission in mid-crossing.
			Assign(ship);
			if (!inPort && Route(ship, ports.ToHashSet()) is TilePath home) {
				await Sail(ship, home);
			}
			if (ship.location.cityAtTile?.owner == player) {
				foreach (var passenger in cargo) {
					passenger.UnboardTransport(ship);
				}
			}
			return;
		}

		if (inPort && await Embark(ship, ship.location, beach, cargo)) {
			return;
		}
		if (cargo.Count == 0) {
			return;
		}
		await SailWithEscort(ship, path);
		if (ship.location == path.destination && player.tileKnowledge.isActiveTile(beach)
			&& (beach.HasCity() || OpenBeach(beach)) && cargo.Any(u => u.movementPoints.canMove)) {
			landings.Add((ship, beach, objective));
		}
	}

	private async Task SailWithEscort(MapUnit ship, TilePath path) {
		// Keep a faster ship within reach of its escort. Only slow
		// down for a warship sharing the route, never for a stranded ship.
		int pace = ship.location.unitsOnTile.Where(u => u.owner == player && Warship(u.unitType)
				&& !u.IsLoaded() && !u.unitType.immobile && !assigned.Contains(u) && u.movementPoints.canMove
				&& path.path.Take((int)System.Math.Ceiling(u.movementPoints.remaining))
					.All(t => !t.IsImpassableTo(u.unitType) && !u.RisksSinkingAt(t)))
			.Select(u => (int)System.Math.Ceiling(u.movementPoints.remaining)).DefaultIfEmpty(int.MaxValue).Max();
		await Sail(ship, path, maxSteps: pace);
	}

	private async Task Disembark(Tile beach, IEnumerable<MapUnit> ships) {
		if (!player.tileKnowledge.isActiveTile(beach)) {
			return;
		}
		var troops = ships.Where(s => s.location.DistanceTo(beach) == 1)
			.SelectMany(s => s.location.unitsOnTile.Where(u => u.IsLoadedIn(s) && u.movementPoints.canMove))
			.OrderByDescending(LandWarAI.Attack).ToList();
		if (beach.HasCity()) {
			troops.RemoveAll(u => !u.unitType.amphibious);
			await LandWarAI.Assault(player, beach, troops);
		} else if (OpenBeach(beach)) {
			foreach (var soldier in troops) {
				if (soldier.CanEnterPeacefully(beach, out var intent) && intent == MapUnit.Intent.MoveFreely) {
					await soldier.Move(soldier.location.DirectionTo(beach));
				}
			}
		}
	}

	private bool EnemyShip(Tile tile) => ThreatPriority(tile) > 0;

	// The trade network checks each water neighbor of a harbor separately.
	// Use charted approaches only, without looking up buildings under fog.
	internal static IEnumerable<Tile> Approaches(Player player, Tile city) =>
		city.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsWater() && !t.isFreshWater
			&& player.tileKnowledge.isTileKnown(t));

	private async Task SendEscort(IEnumerable<MapUnit> ships, Tile destination, bool preparing) {
		// Prefer a dedicated warship that can reach the convoy this turn.
		// An idle armed galley is useful before frigates are available.
		var candidates = ships.Where(s => !assigned.Contains(s) && !s.IsLoaded() && !s.unitType.immobile
				&& s.movementPoints.canMove && s.CanAttack()
				&& (Warship(s.unitType) || (Transport(s.unitType) && s.IsEmpty())))
			.OrderBy(s => s.location.DistanceTo(destination) > s.movementPoints.remaining)
			.ThenByDescending(s => Warship(s.unitType))
			.ThenByDescending(s => s.unitType.detectInvisible)
			.ThenByDescending(s => s.unitType.hasRadar)
			.ThenBy(s => s.location.DistanceTo(destination));
		// A nearby detector might be on the other side of a peninsula.
		// Check the actual route before passing up an immediate escort.
		(MapUnit ship, TilePath route) escort = default;
		foreach (var ship in candidates) {
			if (Route(ship, [destination]) is not TilePath route) continue;
			if (route.PathLength() > ship.movementPoints.remaining) {
				if ((preparing || Warship(ship.unitType)) && escort.ship == null)
					escort = (ship, route);
				continue;
			}
			escort = (ship, route);
			break;
		}
		if (escort.ship != null) {
			await Sail(escort.ship, escort.route);
			if (!preparing) await Fire(escort.ship);
		}
	}

	private async Task<bool> Intercept(MapUnit ship) {
		if (!ship.CanAttackThisTurn()) {
			return false;
		}
		var threats = player.tileKnowledge.activeTiles.Where(EnemyShip)
			.Where(t => t.DistanceTo(ship.location) <= 10 && CanEngage(ship, t))
			.ToHashSet();
		if (Route(ship, threats, attack: true) is not TilePath path) {
			return false;
		}
		await Sail(ship, path, attack: true);
		return true;
	}

	private async Task DeployFleet(List<MapUnit> ships) {
		var escorts = ships.Where(s => Warship(s.unitType) && !assigned.Contains(s) && s.movementPoints.canMove).ToList();
		var convoys = ships.Where(s => (Transport(s.unitType) || s.unitType.canCarryAircraft)
				&& !s.IsEmpty() && s.location.IsWater())
			.GroupBy(s => s.location).OrderByDescending(g => g.Count());
		foreach (var convoy in convoys) {
			await SendEscort(ships, convoy.Key, preparing: false);
		}
		await DefendCoast(escorts);
		// Return unneeded transports for the next wave. Prefer the
		// original staging port when it still serves the active campaign.
		var pickups = ports.Where(p => targets.Any(t => t.continent != p.continent)).ToHashSet();
		var muster = pickups.FirstOrDefault(p => p.cityAtTile.id == player.campaign?.Muster);
		foreach (var ship in ships.Where(s => Transport(s.unitType) && s.IsEmpty() && !assigned.Contains(s)
				&& s.location.IsWater() && s.movementPoints.canMove)) {
			var home = (muster == null ? null : Route(ship, [muster])) ?? Route(ship, pickups);
			if (home != null) await Sail(ship, home);
		}
		// Early fleets may only have galleys. Keep idle armed transports
		// available for local interception without risking their passengers.
		foreach (var ship in ships.Where(s => Transport(s.unitType) && s.IsEmpty() && !assigned.Contains(s)
			&& s.CanAttack() && s.movementPoints.canMove)) {
			if (!await Fire(ship)) {
				await Intercept(ship);
			}
		}
		if (escorts.All(assigned.Contains)) {
			return;
		}

		HashSet<Tile> stations = new();
		HashSet<Tile> priority = new();
		foreach (Tile city in targets) {
			var exits = Approaches(player, city).ToList();
			stations.UnionWith(exits);
			if (city.cityAtTile.id == player.campaign?.Objective || (player.tileKnowledge.isActiveTile(city)
				&& city.cityAtTile.ActiveBuildings().Any(b => b.allowsWaterTrade))) {
				priority.UnionWith(exits);
			}
		}
		// Keep ships already on station. Reserve the destination, even
		// on a multi-turn approach, so the next ship covers a different exit.
		stations.ExceptWith(ships.Where(s => assigned.Contains(s) || !s.movementPoints.canMove).Select(s => s.location));
		priority.IntersectWith(stations);
		foreach (var ship in escorts.Where(s => !assigned.Contains(s)).OrderByDescending(s => stations.Contains(s.location))) {
			if (stations.Remove(ship.location)) {
				priority.Remove(ship.location);
				Assign(ship);
				await Fire(ship);
				continue;
			}
			if (await Fire(ship) || await Intercept(ship)) {
				continue;
			}
			TilePath path = (priority.Count < stations.Count ? Route(ship, priority) : null) ?? Route(ship, stations);
			if (path == null && ship.HasBombardAbility() && ship.unitType.bombardRange > 0) {
				// Guns can still reach inland targets or support a sealed port.
				var range = targets.SelectMany(t => t.GetTilesWithinTileSquare(ship.unitType.bombardRange))
					.Where(t => Tile.IsTileValid(t) && t.IsWater()).ToHashSet();
				path = Route(ship, range);
			}
			if (path != null) {
				stations.Remove(path.destination);
				priority.Remove(path.destination);
				await Sail(ship, path);
				await Fire(ship);
			}
		}
	}

	private async Task<bool> Fire(MapUnit ship, Tile specific = null) {
		if (!ship.movementPoints.canMove || !ship.HasBombardAbility() || !ship.CanAttackThisTurn()) {
			return false;
		}
		var area = specific == null ? ship.location.GetTilesWithinTileSquare(ship.unitType.bombardRange) : [specific];
		foreach (Tile tile in area.Where(t => player.tileKnowledge.isActiveTile(t) && t.unitsOnTile.Count > 0)
			.OrderByDescending(t => landings.Any(l => l.objective == t))
			.ThenByDescending(ThreatPriority).ThenBy(t => ship.location.DistanceTo(t))) {
			if ((tile.HasCity() && !AtWar(player, tile.cityAtTile.owner))
				|| !ship.CanBombardTile(tile, out var kind) || kind != MapUnit.BombardTarget.Unit) {
				continue;
			}
			MapUnit defender = tile.FindTopDefenderForBombard(ship);
			if (defender.owner.isBarbarians || !AtWar(player, defender.owner)) {
				continue;
			}
			Assign(ship);
			ship.Wake();
			await ship.Bombard(tile);
			return true;
		}
		return false;
	}
}
