using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;

namespace C7Engine.AI;

internal sealed partial class NavalWarAI {
	private static bool CanCarry(UnitPrototype ship, UnitPrototype passenger) =>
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
				settler.settlementTarget = site;
				guard.BoardTransport(ship);
				settler.BoardTransport(ship);
				await SailToSite(ship, settler, guard, path);
				break;
			}
		}
	}

	// Only a reserved settler and its escort are expedition cargo. A blocked
	// route or a newly occupied beach sends both home via TransportTroops.
	private async Task<bool> ContinueExpedition(MapUnit ship, MapUnit settler, List<MapUnit> cargo) {
		Tile site = settler.settlementTarget;
		if (cargo.Count != 2 || cargo.FirstOrDefault(u => u != settler && u.CanDefendOnLand()) is not MapUnit guard
			|| !SettlerLocationAI.OpenCoast(player, site) || site.IsImpassableTo(settler.unitType)
			|| site.IsImpassableTo(guard.unitType))
			return false;
		var stations = site.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsWater()).ToHashSet();
		if (Route(ship, stations) is not TilePath path)
			return false;
		assigned.UnionWith(cargo);
		await SailToSite(ship, settler, guard, path);
		return true;
	}

	private async Task SailToSite(MapUnit ship, MapUnit settler, MapUnit guard, TilePath path) {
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
		if (await guard.Move(direction) && guard.location == site && await settler.Move(direction) && settler.location == site)
			guard.Fortify();
	}
}
