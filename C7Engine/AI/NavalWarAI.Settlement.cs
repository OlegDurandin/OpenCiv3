using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;

namespace C7Engine.AI;

internal sealed partial class NavalWarAI {
	internal static bool CanCarry(UnitPrototype ship, UnitPrototype passenger) =>
		Transport(ship) && !ship.immobile && ship.capacity >= 2 && passenger.IsLandUnit()
		&& passenger.actions.Contains(UnitAction.Load) && !passenger.immobile
		&& (!ship.canCarryFootUnitsOnly || passenger.footSoldier);

	private static bool Guard(UnitPrototype type) => type.defense > 0 && !type.isKing && !type.isLeader
		&& !type.isWorker && !type.isSettler && !type.isArmy && type.IsLandUnit();

	// Leave at least one defender in the city, even if the ship is already in port.
	private MapUnit SpareGuard(Tile port, UnitPrototype ship) {
		var guards = port.unitsOnTile.Where(u => u.owner == player && !u.IsLoaded() && u.CanDefendOnLand()).ToList();
		return guards.Count < 2 ? null : guards.Where(u => !assigned.Contains(u) && LandWarAI.CanMobilize(u)
			&& !u.IsArmy() && CanCarry(ship, u.unitType)).MaxBy(u => u.unitType.defense);
	}

	// Keep the nearest safe crossing unless one extra turn of sailing
	// buys a substantially stronger site. Never use an uncharted shortcut.
	private (Tile site, TilePath path) Crossing(Tile port, UnitPrototype ship, UnitPrototype settler,
		UnitPrototype guard, Dictionary<Tile, float> sites) {
		var stations = new Dictionary<Tile, Tile>();
		foreach (var site in sites.OrderByDescending(pair => pair.Value).Select(pair => pair.Key)) {
			if (site.IsImpassableTo(settler) || site.IsImpassableTo(guard))
				continue;
			foreach (var water in site.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsWater()))
				stations.TryAdd(water, site);
		}
		var preview = ship.GetInstance(ID.None(ship.name), ship, player, location: port);
		var path = Route(preview, stations.Keys.ToHashSet());
		if (path == null) return (null, null);
		var near = stations[path.destination];
		var better = stations.Where(pair => sites[pair.Value] > sites[near] * 1.25f)
			.Select(pair => pair.Key).ToHashSet();
		if (better.Count > 0 && Route(preview, better) is { } alternate
				&& alternate.PathLength() <= path.PathLength() + ship.movement)
			return (stations[alternate.destination], alternate);
		return (near, path);
	}

	// For ports with limited room to expand locally, build the
	// transport and its escort before spending population on a settler.
	internal static UnitPrototype ExpeditionOrder(City city, IEnumerable<UnitPrototype> options) {
		var owner = city.owner;
		var port = city.location;
		if (owner.isHuman || owner.isBarbarians || owner.campaign != null || !port.NeighborsOcean()
			|| PlayerRelationship.IsInAnyWar(owner, EngineStorage.gameData.players)
			|| !port.unitsOnTile.Any(u => u.owner == owner && !u.IsLoaded() && u.CanDefendOnLand())
			|| owner.units.Any(u => u.unitType.isSettler && (u.settlementTarget != null || u.location == port))
			|| owner.cities.Any(c => c != city && c.location.continent == port.continent
				&& c.itemBeingProduced is UnitPrototype u && (Transport(u) || u.isSettler)))
			return null;

		var settler = options.FirstOrDefault(t => t.isSettler && t.actions.Contains(UnitAction.Load));
		if (settler == null)
			return null;
		var ships = owner.units.Where(u => CanCarry(u.unitType, settler) && u.IsEmpty() && !u.IsLoaded())
			.OrderBy(u => u.location.DistanceTo(port)).ToList();
		var transports = options.Where(t => CanCarry(t, settler)).OrderBy(city.TurnsToProduce).ToList();
		if (ships.Count == 0 && transports.Count == 0)
			return null;
		var sites = SettlerLocationAI.OverseasSites(port, owner);
		if (sites.Count == 0)
			return null;

		var plan = new NavalWarAI(owner, new());
		foreach (var ship in ships) {
			var spare = plan.SpareGuard(port, ship.unitType);
			var guard = spare?.unitType ?? options.Where(t => Guard(t) && CanCarry(ship.unitType, t)).MaxBy(t => t.defense);
			if (guard != null && plan.Route(ship, [port]) != null &&
				plan.Crossing(port, ship.unitType, settler, guard, sites).path != null)
				return spare == null ? guard : settler;
		}
		foreach (var type in transports) {
			var guard = options.FirstOrDefault(t => Guard(t) && CanCarry(type, t));
			if (guard != null && plan.Crossing(port, type, settler, guard, sites).path != null)
				return type;
		}
		return null;
	}

	private static int BestHarvest(City city, int workers, Building extra = null) =>
		city.location.FoodWithBuilding(city, extra) + city.GetWorkableTiles()
			.Where(t => t.personWorkingTile == null || t.personWorkingTile.city == city)
			.Select(t => t.FoodWithBuilding(city, extra)).OrderDescending().Take(workers).Sum();

	// Growth is resolved before construction. If the very next harvest
	// is lost, evaluate the citizens who will still be there afterwards.
	internal static bool ExpediteHarbor(City city, GameData game, int reserve) {
		var owner = city.owner;
		if (city.itemBeingProduced is not Building harbor || !harbor.allowsWaterTrade || harbor.tileModifier == null
				|| owner.isHuman || owner.isBarbarians || owner.government.transitionType
				|| owner.government.hurryingType != Government.HurryProductionType.PaidLabor
				|| !city.RecentlyConquered(game) || city.Governor != GovernorFocus.Manual
				|| city.isInCivilDisorder || city.ResisterCount() != 0 || city.ProductionQueue.Count != 0)
			return false;
		int deficit = -city.FoodGrowthPerTurn();
		if (deficit <= 0 || city.TurnsUntilProductionFinished() <= System.Math.Max(1, city.foodStored / deficit))
			return false;
		int count = city.residents.Count - (city.foodStored < deficit ? 1 : 0);
		if (count < 2) return false;
		int need = count * city.FoodPerCitizen;
		var fields = city.residents.Take(count).Where(r => r.tileWorked != Tile.NONE).Select(r => r.tileWorked).ToList();
		// Require enough food on the actual assignments. If existing
		// fields could already feed the town, keep the gold.
		if (city.location.FoodWithBuilding(city, harbor) + fields.Sum(t => t.FoodWithBuilding(city, harbor)) < need
				|| BestHarvest(city, fields.Count) >= need
				|| !harbor.CanProduce(city, city.GetAccessibleResources(game))) return false;
		var offer = city.GetHurryProductionDetails();
		if (offer.goldCost <= 0) return false;
		// Protect the transition fund, payroll and ten turns of deficit
		// including the new upkeep. Spend at most half the remainder.
		var budget = owner.AggregateFlows();
		long spare = (long)owner.gold - reserve - budget.unitSupport
			- 10L * System.Math.Max(0L, (long)harbor.maintenanceCost - budget.Netflows());
		return 2L * offer.goldCost <= spare && city.TryHurryProduction(offer);
	}

	// Trade can be shared by road, but only a local harbor feeds the town.
	// Compare the best harvests possible with the same labor force.
	internal static int HarborFoodBonus(City city, Building harbor) {
		if (harbor.tileModifier == null || city.isInCivilDisorder || city.owner.government.transitionType)
			return 0;
		int workers = city.residents.Count(r => !r.isResisting && r.tileWorked != Tile.NONE);
		int required = city.FoodConsumedPerTurn();
		int deficit = required - city.CurrentFoodYield();
		// The harvest precedes construction. After starvation the labor force
		// and the town's food requirement will both have changed.
		if (workers == 0 || deficit <= 0 || city.TurnsToProduce(harbor) > city.foodStored / deficit)
			return 0;
		int before = BestHarvest(city, workers);
		if (before >= required) return 0;
		int relief = System.Math.Min(required, BestHarvest(city, workers, harbor)) - before;
		return System.Math.Clamp(30 * relief, 0, 75);
	}

	// Score both ends of a potential supply line. Only use charted
	// water, unlocked trading depths and blockades the player can see.
	internal static int HarborBonus(City city, Building harbor, GameData game) {
		var owner = city.owner;
		if (owner.cities.Count < 2 || !city.location.NeighborsOcean()
				|| city.ActiveBuildings().Any(b => b.allowsWaterTrade)) return 0;
		var network = game.GetTradeNetwork();
		bool home = network.ConnectedToCapital(owner, city);
		var partners = owner.cities.Where(c => c.location.continent != city.location.continent
			&& network.ConnectedToCapital(owner, c) != home && c.location.NeighborsOcean()).ToList();
		if (partners.Count == 0) return 0;

		bool sea = game.techs.Any(t => t.EnablesTradeOverSea && owner.HasTech(t.id));
		bool ocean = game.techs.Any(t => t.EnablesTradeOverOcean && owner.HasTech(t.id));
		var goals = new Dictionary<Tile, int>();
		int maximum = 0;
		foreach (var partner in partners) {
			int value = partner.ActiveBuildings().Any(b => b.allowsWaterTrade) ? 75
				: partner.itemBeingProduced is Building { allowsWaterTrade: true } ? 60
				: harbor.CanProduce(partner, partner.GetAccessibleResources(game)) ? 42 : 0;
			if (value == 0) continue;
			maximum = System.Math.Max(maximum, value);
			foreach (var neighbor in partner.location.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsWater()))
				goals[neighbor] = System.Math.Max(value, goals.GetValueOrDefault(neighbor));
		}
		if (maximum == 0) return 0;
		// A road-connected neighbor can serve the same waters. Check
		// each basin separately for towns on an isthmus.
		var covered = owner.cities.Where(c => c != city && c.location.continent == city.location.continent
				&& network.ConnectedToCity(city, c.location)
				&& (c.itemBeingProduced is Building { allowsWaterTrade: true }
					|| c.ActiveBuildings().Any(b => b.allowsWaterTrade)))
			.SelectMany(c => c.location.neighbors.Values).ToHashSet();
		var seen = new HashSet<Tile>();
		bool Reachable(Tile tile) {
			if (!Tile.IsTileValid(tile) || !owner.HasExploredTile(tile) || !seen.Add(tile)
					|| !(tile.IsCoast() || (sea && tile.IsSea()) || (ocean && tile.IsOcean()))) return false;
			if (!owner.tileKnowledge.isActiveTile(tile)) return true;
			bool Hostile(Player other) => other != null && other != owner && PlayerRelationship.AtWar(owner, other);
			return !Hostile(tile.OwningPlayer()) && !tile.UnitsVisibleTo(owner).Any(u => Hostile(u.owner));
		}

		int bonus = 0;
		var open = new Queue<Tile>();
		foreach (var start in city.location.neighbors.Values) {
			if (!Reachable(start)) continue;
			int basin = 0;
			bool served = false;
			open.Enqueue(start);
			while (open.TryDequeue(out var here)) {
				served |= covered.Contains(here);
				basin = System.Math.Max(basin, goals.GetValueOrDefault(here));
				if (covered.Count == 0 && basin == maximum) return maximum;
				foreach (var tile in here.neighbors.Values)
					if (Reachable(tile)) open.Enqueue(tile);
			}
			if (!served) bonus = System.Math.Max(bonus, basin);
		}
		return bonus;
	}

	private MapUnit SpareWorker(Tile port, MapUnit ship, Tile site) {
		if (ship.FreeCapacity() < 3) return null;
		var worker = port.unitsOnTile.FirstOrDefault(u => u.owner == player && u.unitType.isWorker
			&& !u.unitType.isSettler && !u.IsLoaded() && !assigned.Contains(u) && u.WorkerJob == null
			&& u.currentAI is null or WorkerAI { HasNoPlan: true } && u.movementPoints.canMove
			&& !site.IsImpassableTo(u.unitType) && u.GetTransportsToBoard(port).Contains(ship));
		if (worker == null) return null;
		int local = player.units.Count(u => u.unitType.isWorker && !u.IsLoaded() && u.location.continent == port.continent);
		return local > player.cities.Count(c => c.location.continent == port.continent) ? worker : null;
	}

	private async Task DispatchSettlers(List<MapUnit> ships) {
		foreach (var settler in player.units.Where(u => u.unitType.isSettler && !u.IsLoaded()
			&& u.currentAI == null && !assigned.Contains(u) && u.location.cityAtTile?.owner == player
			&& u.location.NeighborsOcean()).ToList()) {
			Tile port = settler.location;
			if (!ChooseProducible.ConsiderExpedition(port.cityAtTile))
				continue;
			var sites = SettlerLocationAI.OverseasSites(port, player);
			if (sites.Count == 0)
				continue;
			foreach (var ship in ships.Where(s => !assigned.Contains(s) && s.IsEmpty() && CanCarry(s.unitType, settler.unitType))
				.OrderBy(s => s.location.DistanceTo(port))) {
				var guard = SpareGuard(port, ship.unitType);
				if (guard == null || Route(ship, [port]) is not TilePath pickup)
					continue;
				var (site, path) = Crossing(port, ship.unitType, settler.unitType, guard.unitType, sites);
				if (path == null)
					continue;
				Assign(settler);
				Assign(guard);
				await Sail(ship, pickup);
				if (ship.location != port || !settler.movementPoints.canMove || !guard.movementPoints.canMove
					|| !settler.GetTransportsToBoard(port).Contains(ship) || !guard.GetTransportsToBoard(port).Contains(ship))
					break;
				var worker = SpareWorker(port, ship, site);
				settler.settlementTarget = site;
				guard.BoardTransport(ship);
				settler.BoardTransport(ship);
				if (worker != null) {
					Assign(worker);
					worker.BoardTransport(ship);
				}
				await SailToSite(ship, settler, guard, path, worker);
				break;
			}
		}
	}

	// The reserved settler may also have a spare worker aboard. A blocked
	// route or a newly occupied beach sends both home via TransportTroops.
	private async Task<bool> ContinueExpedition(MapUnit ship, MapUnit settler, List<MapUnit> cargo) {
		Tile site = settler.settlementTarget;
		var worker = cargo.FirstOrDefault(u => u != settler && u.unitType.isWorker && !u.unitType.isSettler);
		if (cargo.Count != (worker == null ? 2 : 3)
			|| cargo.FirstOrDefault(u => u != settler && u != worker && u.CanDefendOnLand()) is not MapUnit guard
			|| !SettlerLocationAI.OpenCoast(player, site) || site.IsImpassableTo(settler.unitType)
			|| site.IsImpassableTo(guard.unitType))
			return false;
		var stations = site.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsWater()).ToHashSet();
		if (Route(ship, stations) is not TilePath path)
			return false;
		assigned.UnionWith(cargo);
		await SailToSite(ship, settler, guard, path, worker);
		return true;
	}

	private async Task SailToSite(MapUnit ship, MapUnit settler, MapUnit guard, TilePath path, MapUnit worker) {
		await Sail(ship, path);
		Tile site = settler.settlementTarget;
		if (ship.location != path.destination || !player.tileKnowledge.isActiveTile(site)
			|| !guard.movementPoints.canMove || !settler.movementPoints.canMove)
			return;
		if (!SettlerLocationAI.OpenCoast(player, site)
			|| !guard.CanEnterPeacefully(site, out var intent) || intent != MapUnit.Intent.MoveFreely
			|| !settler.CanEnterPeacefully(site, out intent) || intent != MapUnit.Intent.MoveFreely) {
			// A newly discovered obstruction must not leave the ship waiting forever.
			settler.settlementTarget = null;
			return;
		}
		var direction = ship.location.DirectionTo(site);
		if (await guard.Move(direction) && guard.location == site && await settler.Move(direction) && settler.location == site) {
			guard.Fortify();
			if (worker != null && worker.movementPoints.canMove
					&& worker.CanEnterPeacefully(site, out intent) && intent == MapUnit.Intent.MoveFreely)
				await worker.Move(direction);
		}
	}
}
