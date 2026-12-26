using C7GameData;
using C7Engine.Pathing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

// A fleet is the owner's ships on one tile. Orders capture the actual ships
// and passengers, never just a tile or a count that could change by release.
internal static class TouchFleet {
	internal record Seat(MapUnit Unit, Tile Origin, MapUnit Ship);

	internal static bool Ship(Player owner, MapUnit unit) =>
		TouchRoster.Listed(owner, unit) && unit.IsWaterUnit() && !unit.IsLoaded();

	internal static bool Transport(MapUnit ship) => ship.IsWaterUnit() && ship.CanTransport()
		&& !ship.unitType.canCarryAircraft && !ship.unitType.canCarryTacticalMissiles;

	internal static MapUnit[] Ships(Player owner, Tile tile) =>
		tile.unitsOnTile.Where(u => Ship(owner, u)).ToArray();

	internal static bool ReadyToSail(GameData data, Player owner, int turn, Tile tile, MapUnit[] ships) =>
		data.turn == turn && ships.Length > 0 && ships.Distinct().Count() == ships.Length
		&& ships.All(s => Here(owner, s, tile) && Ship(owner, s) && GroupMove.Eligible(s));

	internal static bool Stop(GameData data, Player owner, int turn, Tile tile, Guid id, MapUnit[] ships) {
		if (data.turn != turn || ships.Length == 0 || ships.Any(s => !Here(owner, s, tile) || !Ship(owner, s))) return false;
		var current = owner.units.Where(s => s.path?.GroupId == id && s.path.PathLength() > 0);
		if (!current.ToHashSet().SetEquals(ships)) return false;
		GroupMove.Cancel(owner, id);
		return true;
	}

	internal static IEnumerable<MapUnit> Cargo(MapUnit ship) =>
		ship.location.unitsOnTile.Where(u => u.IsLoadedIn(ship));

	private static bool Here(Player owner, MapUnit unit, Tile tile) =>
		unit.owner == owner && unit.location == tile && unit.hitPointsRemaining > 0
		&& tile.unitsOnTile.Contains(unit) && owner.units.Contains(unit);

	private static bool Passenger(MapUnit unit) => unit.IsLandUnit() && !unit.unitType.immobile
		&& unit.IsLoadable() && (!unit.CanTransport() || unit.IsArmy()) && !unit.unitType.tacticalMissile;

	internal static bool CanBoard(Player owner, Tile tile, MapUnit unit) {
		if (unit.owner != owner || unit.hitPointsRemaining <= 0 || !Passenger(unit) || !TouchForces.Available(unit))
			return false;
		if (tile.IsLand()) return unit.location == tile && tile.cityAtTile?.owner == owner;
		return unit.location.IsLand() && tile.neighbors.ContainsValue(unit.location)
			&& owner.HasExploredTile(tile) && unit.CanEnterPeacefully(tile, out var intent) && intent == MapUnit.Intent.Load;
	}

	internal static IEnumerable<MapUnit> Candidates(Player owner, Tile tile) {
		IEnumerable<Tile> sources = tile.IsLand() ? [tile] : tile.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsLand()).Distinct();
		return sources.SelectMany(t => t.unitsOnTile).Where(u => CanBoard(owner, tile, u)
			&& u.GetTransportsToBoard(tile).Any(Transport));
	}

	// Simulate GetTransportsToBoard as berths fill. At sea Move chooses
	// the ship automatically, so preserve the engine's tie order. Allocate
	// non-foot units first to leave foot-only decks available to infantry.
	internal static Seat[] Allocate(Player owner, Tile tile, IEnumerable<MapUnit> passengers, MapUnit preferred = null) {
		var ships = Ships(owner, tile).Where(Transport).ToDictionary(s => s, s => s.FreeCapacity());
		var result = new List<Seat>();
		var candidates = passengers.Distinct();
		if (ships.Keys.Any(s => s.unitType.canCarryFootUnitsOnly))
			candidates = candidates.OrderBy(u => u.unitType.footSoldier);
		foreach (var unit in candidates) {
			if (!CanBoard(owner, tile, unit)) continue;
			var ship = unit.GetTransportsToBoard(tile)
				.Where(s => ships.TryGetValue(s, out int left) && left >= unit.TransportSlots() && (preferred == null || preferred == s))
				.OrderBy(s => ships[s] == s.Capacity()).ThenByDescending(s => s.Capacity())
				.ThenBy(s => ships[s] - s.Capacity()).FirstOrDefault();
			if (ship == null) continue;
			result.Add(new(unit, unit.location, ship));
			ships[ship] -= unit.TransportSlots();
		}
		return result.ToArray();
	}

	internal static async Task<int> Board(GameData data, Player owner, int turn, Tile tile, Seat[] seats, MapUnit preferred = null) {
		if (turn != data.turn || seats.Length == 0 || (preferred != null && !tile.IsLand())
				|| seats.Any(s => !Here(owner, s.Ship, tile) || !Here(owner, s.Unit, s.Origin))
				|| !Allocate(owner, tile, seats.Select(s => s.Unit), preferred).SequenceEqual(seats)) return 0;
		int moved = 0;
		foreach (var seat in seats) {
			if (tile == seat.Origin) seat.Unit.BoardTransport(seat.Ship);
			else {
				if (seat.Unit.GetTransportsToBoard(tile).FirstOrDefault() != seat.Ship
						|| !await seat.Unit.Move(seat.Origin.DirectionTo(tile))) break;
			}
			if (!seat.Unit.IsLoadedIn(seat.Ship)) break;
			moved++;
		}
		return moved;
	}

	internal static bool Aboard(Player owner, Tile tile, Seat seat) =>
		seat.Origin == tile && Here(owner, seat.Ship, tile) && Ship(owner, seat.Ship) && Transport(seat.Ship)
		&& Here(owner, seat.Unit, tile) && seat.Unit.IsLoadedIn(seat.Ship) && Passenger(seat.Unit);

	internal static bool CanLeave(Player owner, Tile tile, Seat[] seats) =>
		seats.Length > 0 && seats.Select(s => s.Unit).Distinct().Count() == seats.Length
		&& seats.All(s => Aboard(owner, tile, s));

	internal static int Unload(GameData data, Player owner, int turn, Tile port, Seat[] seats) {
		if (data.turn != turn || port.cityAtTile?.owner != owner || !CanLeave(owner, port, seats)) return 0;
		foreach (var seat in seats) seat.Unit.UnboardTransport(seat.Ship);
		return seats.Length;
	}

	internal static bool CanLand(Seat seat, Tile target) {
		var unit = seat.Unit;
		var owner = unit.owner;
		if (!seat.Origin.IsWater() || !Tile.IsTileValid(target) || !target.IsLand()
				|| !seat.Origin.neighbors.ContainsValue(target) || !owner.HasExploredTile(target)
				|| !owner.tileKnowledge.isActiveTile(target) || !unit.movementPoints.canMove
				|| (target.cityAtTile != null && target.cityAtTile.owner != owner)
				|| target.HasBarbarianCamp() || target.unitsOnTile.Any(u => u.owner != owner))
			return false;
		// In a friendly port ResolveIntent may report Load when another
		// ship is present. EnterTile deliberately skips auto-boarding there.
		return unit.CanEnterPeacefully(target, out var intent) &&
			(intent == MapUnit.Intent.MoveFreely || (intent == MapUnit.Intent.Load && target.HasCity()));
	}

	internal static Tile[] Beaches(Tile tile, Seat[] seats) =>
		tile.neighbors.Values.Where(t => seats.Length > 0 && seats.All(s => CanLand(s, t))).Distinct().ToArray();

	internal static async Task<int> Land(GameData data, Player owner, int turn, Tile tile, Seat[] seats, Tile beach) {
		if (data.turn != turn || !CanLeave(owner, tile, seats) || seats.Any(s => !CanLand(s, beach))) return 0;
		int landed = 0;
		foreach (var seat in seats) {
			// Normal movement handles the cost, visibility, disembarking
			// and any zone of control fire. Never teleport a passenger.
			if (!Aboard(owner, tile, seat) || !CanLand(seat, beach)
					|| !await seat.Unit.Move(tile.DirectionTo(beach)) || seat.Unit.location != beach
					|| seat.Unit.IsLoaded()) break;
			landed++;
		}
		return landed;
	}
}
