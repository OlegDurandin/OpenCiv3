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
	private readonly Tile objectiveCity;
	private readonly Tile beachhead;
	private readonly Tile muster;
	private readonly List<(MapUnit ship, TilePath path, Tile beach, Tile objective)> crossings = new();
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
		if (preview == null && player.campaign is { Launched: true, Overseas: true } plan
			&& targets.Find(t => t.cityAtTile.id == plan.Objective && t.cityAtTile.owner.id == plan.Enemy) is Tile objective) {
			objectiveCity = objective;
			muster = ports.Find(t => t.cityAtTile.id == plan.Muster);
			beachhead = ports.Find(t => t.cityAtTile.id == plan.Beachhead);
		}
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

	// Owning a ship on a different sea is not a way to reach this port.
	// Use the same charted route and cargo restrictions as GatherTransport.
	internal static bool CanStageExpedition(City port, Tile target, GameData game, int turns) {
		if (HasLift(port, target, turns, emptyOnly: true)) return true;
		if (port.ProductionQueue.Count > 0 || port.itemBeingProduced is Building b && (b.IsGreatWonder() || b.isSmallWonder))
			return false;
		return port.ListProductionOptions(game).OfType<UnitPrototype>().Any(t =>
			Transport(t) && port.TurnsToProduce(t) <= turns && CanInvade(port, target, t));
	}

	internal static bool HasLift(City port, Tile target, int turns, bool emptyOnly = false) {
		var fleet = new NavalWarAI(port.owner, new());
		foreach (var ship in port.owner.units.Where(u => Transport(u.unitType) && !u.unitType.immobile
				&& !u.IsLoaded() && (u.IsEmpty() || !emptyOnly && u.location.unitsOnTile.Any(t =>
					t.IsLoadedIn(u) && t.flagOrigin == null && LandingTroop(t)))).OrderBy(u => u.location.DistanceTo(port.location))) {
			if (fleet.Route(ship, [port.location]) is TilePath path
					&& path.PathLength() <= (long)turns * ship.MaxMovementPoints()
					&& CanInvade(port, target, ship.unitType)) return true;
		}
		return false;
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
		if (player.isHuman || player.isBarbarians) return;
		var ships = player.units.Where(u => u.IsWaterUnit() && !u.IsLoaded() && !u.unitType.immobile
			&& (Transport(u.unitType) || Warship(u.unitType) || u.unitType.canCarryAircraft)).ToList();
		var launching = player.cities.Find(c => c.itemBeingProduced is UnitPrototype { canCarryAircraft: true }
			&& !c.isInCivilDisorder && c.TurnsUntilProductionFinished() <= 1);
		if (ships.Count == 0 && launching == null) return;
		bool war = IsInAnyWar(player, EngineStorage.gameData.players);
		var plan = new NavalWarAI(player, assigned);
		if (ScenarioFlags.Enabled(EngineStorage.gameData))
			await plan.DeliverTreasure(ships, EngineStorage.gameData);
		if (!war && player.campaign == null) {
			await plan.DispatchSettlers(ships);
		}
		// When all known fronts are on the home coast, a spare ferry
		// can also return troops during a defensive war.
		if (player.campaign == null && (!war || plan.targets.All(t => plan.ports.All(p => p.continent == t.continent))))
			await plan.EvacuateTroops(ships);
		// Empty ships at sea can cover a convoy before returning for more troops.
		foreach (var ship in ships.Where(s => Transport(s.unitType) && !assigned.Contains(s)
				&& (!s.IsEmpty() || (war && s.location.cityAtTile?.owner == player)))
				.OrderByDescending(s => s.unitType.canCarryFootUnitsOnly)) {
			await plan.TransportTroops(ship);
		}
		await plan.SailConvoys();
		await plan.StageReserves(ships);
		if (launching != null && plan.targets.Count > 0)
			await plan.StageCarrierGroup(launching);
		foreach (var carrier in ships.Where(s => s.unitType.canCarryAircraft && !assigned.Contains(s))) {
			await plan.DeployCarrier(carrier);
		}
		if (war) {
			await plan.DeployFleet(ships);
			// Escorts fire first. Remaining bombers can then support the
			// landing before we assess the surviving defenders as one wave.
			await AirAI.SupportAssaults(player, assigned, plan.landings.Select(l => l.objective));
			foreach (var wave in plan.landings.GroupBy(l => (l.beach, l.objective), l => l.ship)) {
				await plan.Disembark(wave.Key.beach, wave, wave.Key.objective);
			}
		}
	}

	private void Assign(MapUnit unit) => PlayerAI.AssignForTurn(unit, assigned);

	private bool MayEnter(Tile tile) => tile.OwningPlayer() is not Player owner || owner == prospectiveEnemy || !Trespass.WouldTrespass(player, owner);

	// A single breadth-first search finds the nearest reachable member of a set
	// of ports, landing stations or enemy ships. A loaded ship's Unload intent
	// on land must never be treated as permission to sail across the land.
	private TilePath Route(MapUnit ship, HashSet<Tile> goals, bool attack = false, bool detour = false,
			HashSet<ID> avoid = null, HashSet<ID> probeTraffic = null) {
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
					|| avoid?.Contains(next.Id) == true
					|| (!next.IsWater() && next.cityAtTile?.owner != player)
					|| !player.tileKnowledge.isTileKnown(next) || !MayEnter(next)
					|| GameMap.IsLandStrip(here, next)
					|| (ship.RisksSinkingAt(next) && (!detour || goals.Contains(next) || !player.tileKnowledge.isActiveTile(next)))) {
					continue;
				}
				// CanEnterPeacefully also sees hidden submarines. Only use
				// observed obstacles for planning and check real collisions in Sail.
				if (next.IsImpassableTo(ship.unitType) || (player.tileKnowledge.isActiveTile(next)
					&& probeTraffic?.Contains(next.Id) != true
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

	// Remember an observed obstruction while rounding it. Otherwise a
	// transport backs away, loses sight of it and immediately doubles back.
	// Seeing the square again or having no other course overrides the report.
	private TilePath ConvoyRoute(MapUnit ship, HashSet<Tile> stops) {
		var plan = player.campaign;
		int turn = EngineStorage.gameData.turn;
		var sightings = ship.location.GetTilesWithinTileSquare(2).Where(t =>
			Tile.IsTileValid(t) && t.IsWater() && player.tileKnowledge.isActiveTile(t)
			&& t.UnitsVisibleTo(player).Any(u => u.owner != player && u.IsWaterUnit())).ToList();
		if (sightings.Count == 0 && plan.Blockades == null) return Route(ship, stops);
		// Keep separate reports for both ends of a strait and for different
		// convoys. A new sighting must not erase a still relevant detour.
		var reports = plan.Blockades?.Where(b => turn - b.Turn is >= 0 and <= 10
			&& !player.tileKnowledge.activeTiles.Any(t => t.Id == b.Tile)).ToList() ?? [];
		reports.AddRange(sightings.Select(t => new SeaObstruction(t.Id, turn)));
		player.campaign = plan with { Blockades = reports.Count > 0 ? reports : null };
		var avoid = reports.Select(b => b.Tile).ToHashSet();
		var coastal = Route(ship, stops, avoid: avoid);
		if (sightings.Count > 0 && (coastal == null || coastal.PathLength() > ship.location.DistanceTo(objectiveCity) + Steps(ship))
				&& Route(ship, stops, detour: true, avoid: avoid) is TilePath bypass
				&& (coastal == null || bypass.PathLength() < coastal.PathLength())
				&& CanClearDetour(ship, bypass.path.Take(Steps(ship)))) return bypass;
		return coastal ?? (reports.Count == sightings.Count ? null : Route(ship, stops));
	}

	// A blockade can cut the only coastal lane. A loaded convoy may skirt
	// it through visible deep water only if it can regain safe water now.
	// Validate the entire crossing before leaving shelter, including terrain
	// costs and actual entry permissions. Never end a shortened escort leg at sea.
	private bool CanClearDetour(MapUnit ship, IEnumerable<Tile> steps) {
		var moves = ship.movementPoints;
		Tile from = ship.location;
		foreach (Tile step in steps) {
			if (!moves.canMove || !player.tileKnowledge.isActiveTile(step)
					|| !ship.CanEnterPeacefully(step)) return false;
			moves.onUnitMove(TilePath.GetMovementCost(ship, from, from.DirectionTo(step), step, entering: true));
			if (!ship.RisksSinkingAt(step)) return true;
			from = step;
		}
		return false;
	}

	private async Task Sail(MapUnit ship, TilePath path, bool attack = false, int maxSteps = int.MaxValue) {
		Assign(ship);
		int moved = 0;
		foreach (Tile step in path.path.Take(maxSteps)) {
			if (!ship.movementPoints.canMove || (ship.RisksSinkingAt(step)
					&& !CanClearDetour(ship, path.path.Take(maxSteps).Skip(moved)))) {
				break;
			}
			moved++;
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
		&& tile.IsLand() && !tile.HasCity() && !tile.HasBarbarianCamp() && !tile.IsHeldByOther(player) && MayEnter(tile)
		&& (!player.tileKnowledge.isActiveTile(tile) || !tile.UnitsVisibleTo(player).Any(u => u.owner != player));

	// Trace back from the city through known ground traversable by the
	// whole party. Try close beaches before committing to a longer march.
	private (TilePath path, Tile beach) ReliefRoute(MapUnit ship, List<MapUnit> cargo, int radius) {
		var stops = new Dictionary<Tile, Tile>();
		foreach (var (beach, _, _) in LandWarAI.ReliefApproaches(player, objectiveCity, cargo, radius)) {
			foreach (var water in beach.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsWater()))
				stops.TryAdd(water, beach);
		}
		var path = ConvoyRoute(ship, stops.Keys.ToHashSet());
		return path == null ? (null, null) : (path, stops[path.destination]);
	}

	// This hypothetical route is never sailed. Check whether the lane
	// would reopen if observed ships moved, keeping all other restrictions.
	private bool BlockedByTraffic(MapUnit ship, HashSet<Tile> stops) {
		var game = EngineStorage.gameData;
		var traffic = player.campaign.Blockades?.Where(b => b.Turn == game.turn).Select(b => b.Tile).ToHashSet();
		if (traffic == null || traffic.Count == 0 || Route(ship, stops, probeTraffic: traffic) is not TilePath route)
			return false;
		var blocked = route.path.Where(t => traffic.Contains(t.Id)).ToList();
		if (blocked.Count == 0) return false;
		game.scenarioTrace?.Invoke(player, $"sea-traffic/{objectiveCity.cityAtTile.name}/{ship.id}/"
			+ string.Join(";", blocked.Select(t => $"{t.XCoordinate},{t.YCoordinate}")));
		return true;
	}

	private (TilePath path, Tile beach, Tile objective) Landing(MapUnit ship, List<MapUnit> cargo) {
		// Once a port is secured, ship replacements directly to its docks
		// even if the army's next objective has no coast.
		if (beachhead != null && (ship.location.IsWater() || ship.location.continent != beachhead.continent)
			&& Route(ship, [beachhead]) is TilePath supply) {
			return (supply, beachhead, objectiveCity);
		}
		var stations = new Dictionary<Tile, (Tile beach, Tile objective)>();
		var assaults = new Dictionary<Tile, Tile>();
		bool marines = cargo.Count == 0
			? player.units.Any(u => u.unitType.amphibious && !assigned.Contains(u) && LandWarAI.CanMobilize(u))
			: cargo.All(u => u.unitType.amphibious);
		foreach (Tile city in targets.OrderByDescending(t => t.cityAtTile.id == player.campaign?.Objective)
			.ThenByDescending(t => ScenarioAI.RelicObjective(player, t))
			.ThenByDescending(ScenarioAI.ScoresForHolding)
			.ThenBy(t => ship.location.DistanceTo(t))) {
			bool local = ship.location.IsLand() ? city.continent == ship.location.continent
				: ports.Count > 0 && ports.All(p => p.continent == city.continent);
			bool previewCrossing = prospectiveEnemy != null
				&& (ScenarioAI.RelicObjective(player, city) || ScenarioAI.ScoresForHolding(city));
			if (local && city != objectiveCity && !previewCrossing) {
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
			if (city.cityAtTile.id == player.campaign?.Objective || ScenarioAI.RelicObjective(player, city)
					|| ScenarioAI.ScoresForHolding(city)) {
				var stops = stations.Keys.ToHashSet();
				var priority = city == objectiveCity && cargo.Count > 0 && ship.location.IsWater()
					? ConvoyRoute(ship, stops) : Route(ship, stops);
				if (priority != null) {
					var landing = stations[priority.destination];
					return (priority, landing.beach, landing.objective);
				}
				if (Route(ship, assaults.Keys.ToHashSet()) is TilePath assault) {
					return (assault, assaults[assault.destination], assaults[assault.destination]);
				}
				if (city == objectiveCity && ship.location.IsWater() && player.campaign.FirstLandingTurn != null
						&& ScenarioAI.RelicObjective(player, city) && cargo.Any(LandingTroop)) {
					var relief = ReliefRoute(ship, cargo, 4);
					if (relief.path == null && cargo.Count(u => u.flagOrigin == null && LandingTroop(u)) >= 3
							&& BlockedByTraffic(ship, stops)) {
						var game = EngineStorage.gameData;
						if (player.campaign.LastRelicConvoyMove == game.turn - 1 && !ship.RisksSinkingAt(ship.location)
								&& !ship.location.neighbors.Values.Any(t => Tile.IsTileValid(t) && EnemyShip(t))) {
							// One turn at anchor, without claiming a new movement.
							return (null, null, city);
						}
						relief = ReliefRoute(ship, cargo, LandWarAI.OffensiveRadius);
					}
					if (relief.path != null) {
						EngineStorage.gameData.scenarioTrace?.Invoke(player,
							$"alternate-beach/{city.cityAtTile.name}/{relief.beach.XCoordinate},{relief.beach.YCoordinate}");
						return (relief.path, relief.beach, city);
					}
					EngineStorage.gameData.scenarioTrace?.Invoke(player,
						$"landing-unavailable/{city.cityAtTile.name}/{ship.id}/{(stops.Count == 0 ? "no-beach" : "no-sea-route")}");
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

	internal static bool LandingTroop(MapUnit unit) => unit.CanAttack() && unit.CanDefendOnLand()
		&& !unit.IsArmy() && !unit.unitType.immobile && !unit.unitType.isKing && !unit.unitType.isLeader
		&& !unit.unitType.isSettler && !unit.unitType.isWorker && !unit.IsMissile();

	private bool SiegeLanding(Tile beach, Tile objective) => objective != null && objective == objectiveCity
		&& beach != null && !beach.HasCity() && ScenarioAI.RelicObjective(player, objective);

	// Wait for a reserved seat only while its recruit is making progress.
	private async Task<bool> Embark(MapUnit ship, Tile port, Tile beach, List<MapUnit> cargo, TilePath course, Tile objective) {
		bool waiting = false;
		int places = ship.FreeCapacity();
		var recruits = player.units.Where(u => !assigned.Contains(u) && LandWarAI.CanMobilize(u)
			&& LandingTroop(u)
			&& u.movementPoints.canMove && !beach.IsImpassableTo(u.unitType)
			&& (!beach.HasCity() || beach == beachhead || u.unitType.amphibious)
			&& u.location.continent == port.continent && u.location.DistanceTo(port) <= 5
			&& u.GetTransportsToBoard(port).Contains(ship))
			.OrderBy(u => u.location.DistanceTo(port)).ThenByDescending(LandWarAI.Attack).ToList();
		// If a second voyage would miss the scenario deadline, take the
		// guarded relic along only when the remaining wave is viable.
		if (ship.location == muster && objective == objectiveCity && cargo.Count == 0 && places >= 4
				&& ScenarioAI.RelicObjective(player, objective)
				&& EngineStorage.gameData.timeOptions.turnLimit - EngineStorage.gameData.turn
					<= 2 * System.Math.Ceiling((double)course.PathLength() / System.Math.Max(1, ship.MaxMovementPoints()))) {
			var wave = recruits.Where(u => u.location == port).Take(places - 1).ToList();
			var carrier = port.unitsOnTile.FirstOrDefault(u => u.owner == player && u.flagOrigin != null
				&& !u.unitType.isFlag && !assigned.Contains(u) && !u.IsLoaded() && u.movementPoints.canMove
				&& u.GetTransportsToBoard(port).Contains(ship));
			if (carrier != null && wave.Count >= 3 && LandWarAI.CanPressAttack(player, objective, null,
					wave.Count, wave.Sum(LandWarAI.Attack))) {
				carrier.BoardTransport(ship);
				Assign(carrier);
				cargo.Add(carrier);
				places--;
				EngineStorage.gameData.scenarioTrace?.Invoke(player, $"relic-embarked/{objective.cityAtTile.name}");
			}
		}
		// Don't sacrifice a full second lift just to gain an escort.
		if (cargo.Count == 0 && recruits.Count < places && KeepForCover(ship, course, objective)) return false;
		// A distant shrine may have no friendly docks until after the siege.
		// Reserve the last seat only once three soldiers are actually aboard.
		bool siege = SiegeLanding(beach, objective);
		var gun = port == muster && (beach == beachhead || siege)
				&& !cargo.Any(u => LandWarAI.IsArtillery(u.unitType) || u.flagOrigin != null)
			? port.unitsOnTile.Where(u => u.owner == player && !assigned.Contains(u)
					&& LandWarAI.IsArtillery(u.unitType) && LandWarAI.CanMobilize(u) && !u.unitType.immobile
					&& u.movementPoints.canMove && !beach.IsImpassableTo(u.unitType)
					&& u.GetTransportsToBoard(port).Contains(ship))
				.MaxBy(u => u.unitType.bombard)
			: null;
		foreach (MapUnit soldier in recruits) {
			if (places == 0 || (places == 1 && siege && gun != null && !waiting && cargo.Count(LandingTroop) >= 3)) {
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
		if (!waiting && places > 0 && gun != null && cargo.Count(LandingTroop) >= (siege ? 3 : 1)) {
			gun.BoardTransport(ship);
			Assign(gun);
			cargo.Add(gun);
			EngineStorage.gameData.scenarioTrace?.Invoke(player, $"battery-embarked/{objective?.cityAtTile?.name}");
		}
		return waiting;
	}

	// After peace the landing force may have no friendly base on its
	// continent. Rebuild the rendezvous from the map on each turn, so it
	// also survives a reload. Settlers and scenario cargo have first call.
	private async Task EvacuateTroops(List<MapUnit> ships) {
		if (ports.Count == 0) return;
		var ferries = ships.Where(s => !assigned.Contains(s) && Transport(s.unitType)
			&& s.IsEmpty() && s.movementPoints.canMove).ToList();
		if (ferries.Count == 0) return;

		var home = player.cities.Select(c => c.location.continent).ToHashSet();
		var waiting = player.units.Where(u => !assigned.Contains(u) && u.IsLandUnit() && !u.IsLoaded() && u.location.IsLand()
				&& !home.Contains(u.location.continent) && u.location.NeighborsOcean()
				&& u.movementPoints.canMove && u.IsLoadable() && !u.unitType.immobile && !u.IsArmy()
				&& u.currentAI is not ExplorerAI && !(u.path?.PathLength() > 0) && !u.hasAttackedThisTurn
				&& !u.unitType.isFlag && u.settlementTarget == null && LandWarAI.CanMobilize(u)
				&& (u.CanDefendOnLand() || LandWarAI.IsArtillery(u.unitType)))
			.GroupBy(u => u.location)
			.Where(g => !g.Key.HasCity() && !g.Key.HasFortress && !ScenarioAI.ScoresForHolding(g.Key)
				&& !g.Key.unitsOnTile.Any(u => u.owner == player && (u.unitType.isSettler || u.flagOrigin != null))
				&& !g.Key.GetTilesWithinRankDistance(2).Any(t => Tile.IsTileValid(t)
					&& player.tileKnowledge.isActiveTile(t) && MapUnit.HasHostileUnits(t, player)))
			.ToList();
		if (waiting.Count == 0) return;
		var docks = ports.ToHashSet();
		foreach (var ship in ferries) {
			var stops = new Dictionary<Tile, IGrouping<Tile, MapUnit>>();
			foreach (var group in waiting.OrderByDescending(g => g.Count())) {
				if (!group.Any(u => !assigned.Contains(u) && u.GetTransportsToBoard(ship.location).Contains(ship))) continue;
				foreach (var sea in group.Key.neighbors.Values)
					if (Tile.IsTileValid(sea) && sea.IsWater() && player.tileKnowledge.isTileKnown(sea)
							&& !ship.RisksSinkingAt(sea) && MayEnter(sea))
						stops.TryAdd(sea, group);
			}
			if (Route(ship, stops.Keys.ToHashSet()) is not TilePath pickup || Route(ship, docks) == null) continue;
			var party = stops[pickup.destination];
			await Sail(ship, pickup);
			foreach (var unit in party.OrderByDescending(u => u.unitType.defense)) {
				if (assigned.Contains(unit)) continue;
				var options = unit.GetTransportsToBoard(ship.location);
				if (!options.Contains(ship)) continue;
				// Reserve the soldiers while the ship approaches. Board via
				// normal movement so the chosen ship, capacity and cost agree.
				if (ship.location != pickup.destination) {
					Assign(unit);
					continue;
				}
				if (options[0] != ship
						|| !unit.CanEnterPeacefully(ship.location)) continue;
				await unit.Move(party.Key.DirectionTo(ship.location));
				if (unit.IsLoadedIn(ship)) {
					Assign(unit);
					EngineStorage.gameData.scenarioTrace?.Invoke(player, $"evacuation-board/{unit.id}");
				}
			}
			if (!ship.IsEmpty()) await TransportTroops(ship);
		}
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
		var embarkation = ports.Where(p => p == muster || targets.Any(t => t.continent != p.continent)).ToHashSet();
		if (cargo.Count == 0 && ship.location == beachhead && muster != null && Route(ship, [muster]) is TilePath shuttle) {
			await Sail(ship, shuttle);
			return;
		}
		if (cargo.Count == 0 && !embarkation.Contains(ship.location)) {
			if (Route(ship, embarkation) is TilePath home) {
				await Sail(ship, home);
			}
			return;
		}

		// Recheck the destination and escort after each leg or reload.
		bool battery = cargo.Any(u => LandWarAI.IsArtillery(u.unitType));
		bool military = cargo.All(u => LandingTroop(u) || u.flagOrigin != null || LandWarAI.IsArtillery(u.unitType));
		var (path, beach, objective) = military ? Landing(ship, cargo) : (null, null, null);
		if (path == null && objective != null) {
			Assign(ship);
			player.campaign = player.campaign with { WaitingTransport = ship.id };
			EngineStorage.gameData.scenarioTrace?.Invoke(player, $"wait-channel/{objective.cityAtTile.name}/{ship.id}");
			return;
		}
		if (battery && ((beach != beachhead && !SiegeLanding(beach, objective))
				|| !cargo.Any(u => u.flagOrigin == null && LandingTroop(u))))
			path = null;
		if (EngineStorage.gameData.scenarioTrace != null && cargo.Count > 0 && objectiveCity != null
				&& ScenarioAI.RelicObjective(player, objectiveCity)) {
			EngineStorage.gameData.scenarioTrace(player,
				$"transport/{ship.id}/{ship.location.XCoordinate},{ship.location.YCoordinate}/{cargo.Count}/{objective?.cityAtTile?.name ?? "no-route"}/{path?.PathLength()}");
		}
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
					EngineStorage.gameData.scenarioTrace?.Invoke(player, $"return-port/{passenger.id}");
				}
			}
			return;
		}

		if (inPort && await Embark(ship, ship.location, beach, cargo, path, objective)) {
			return;
		}
		if (cargo.Count == 0) {
			return;
		}
		Assign(ship);
		crossings.Add((ship, path, beach, objective));
	}

	private async Task Disembark(Tile beach, IEnumerable<MapUnit> ships, Tile objective) {
		if (!player.tileKnowledge.isActiveTile(beach)) {
			return;
		}
		var troops = ships.Where(s => s.location.DistanceTo(beach) == 1)
			.SelectMany(s => s.location.unitsOnTile.Where(u => u.IsLoadedIn(s) && u.flagOrigin == null && u.movementPoints.canMove))
			.OrderBy(u => LandWarAI.IsArtillery(u.unitType)).ThenByDescending(LandWarAI.Attack).ToList();
		if (beach.HasCity()) {
			troops.RemoveAll(u => !u.unitType.amphibious);
			await LandWarAI.Assault(player, beach, troops);
		} else if (OpenBeach(beach)) {
			foreach (var soldier in troops) {
				bool gun = LandWarAI.IsArtillery(soldier.unitType);
				if (gun && !beach.unitsOnTile.Any(u => u.owner == player && !u.IsLoaded()
						&& u.CanDefendOnLand() && u.CombatHitPoints() > 0)) continue;
				if (soldier.CanEnterPeacefully(beach, out var intent) && intent == MapUnit.Intent.MoveFreely) {
					if (await soldier.Move(soldier.location.DirectionTo(beach)) && soldier.location == beach
							&& objective == objectiveCity && objective != null && player.campaign is { } plan
							&& (ScenarioAI.RelicObjective(player, objective) || ScenarioAI.ScoresForHolding(objective))) {
						var game = EngineStorage.gameData;
						if (plan.FirstLandingTurn == null)
							player.campaign = plan with { FirstLandingTurn = game.turn };
						string action = gun ? "battery-landed" : "landed";
						game.scenarioTrace?.Invoke(player, $"{action}/{objective.cityAtTile?.name}");
					}
				}
			}
			// Hand the actual landing party to land command. A ship already
			// alongside a fallback beach may have sailed zero tiles this turn.
			var turn = EngineStorage.gameData.turn;
			if (objective != null && objective == objectiveCity && player.campaign is { FirstLandingTurn: int first } active
					&& first < turn && ScenarioAI.RelicObjective(player, objective)) {
				var arrived = troops.Where(u => u.location == beach && !u.IsLoaded() && LandingTroop(u)).Select(u => u.id).ToList();
				if (arrived.Count >= 2) {
					var gun = troops.Find(u => u.location == beach && !u.IsLoaded() && LandWarAI.IsArtillery(u.unitType));
					player.campaign = active with { WaitingTransport = null, Relief = new(turn, beach.DistanceTo(objective), arrived, gun?.id) };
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
		var escort = FindEscort(ships, destination, immediate: false);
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
			if (screens.TryGetValue(convoy.Key, out var escort)) {
				await Fire(escort);
			} else {
				await SendEscort(ships, convoy.Key, preparing: false);
			}
		}
		await DefendCoast(escorts);
		// Return unneeded transports for the next wave. Prefer the
		// original staging port when it still serves the active campaign.
		var pickups = ports.Where(p => p == muster || targets.Any(t => t.continent != p.continent)).ToHashSet();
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
			if (city.cityAtTile.id == player.campaign?.Objective || ScenarioAI.ScoresForHolding(city)
					|| (player.tileKnowledge.isActiveTile(city)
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
