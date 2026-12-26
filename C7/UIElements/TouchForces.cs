using C7GameData;
using System.Collections.Generic;
using System.Linq;

// Snapshot what the player approved. Revalidate the whole order on the
// engine thread before spending gold or committing units to an army.
internal static class TouchForces {
	internal enum Block { None, Passenger, City, Training, Technology }
	internal record Quote(MapUnit Unit, Tile Origin, UnitPrototype From, UnitPrototype To, int Cost, Block Reason);

	internal static Quote Offer(GameData data, MapUnit unit) {
		var city = unit.location.cityAtTile;
		var target = unit.IsLoaded() ? null : UnitUpgrade.Target(data, unit);
		var reason = target != null ? Block.None
			: unit.IsLoaded() ? Block.Passenger
			: city?.owner != unit.owner ? Block.City
			: !UnitUpgrade.HasUpgradeBuilding(city, unit) ? Block.Training : Block.Technology;
		int cost = target == null ? 0 : UnitUpgrade.Cost(unit.owner, unit.unitType, target);
		return new(unit, unit.location, unit.unitType, target, cost, reason);
	}

	internal static IEnumerable<Quote> Affordable(IEnumerable<Quote> offers, long remaining) {
		foreach (var offer in offers) {
			if (offer.Reason != Block.None || offer.Cost > remaining) continue;
			remaining -= offer.Cost;
			yield return offer;
		}
	}

	private static bool Present(Player owner, MapUnit unit, Tile origin) =>
		TouchRoster.Listed(owner, unit) && unit.location == origin && owner.units.Contains(unit)
		&& origin.unitsOnTile.Contains(unit) && !unit.IsLoaded();

	internal static bool Upgrade(GameData data, Player owner, int turn, Quote[] orders) {
		if (data.turn != turn || orders.Length == 0 || orders.Select(q => q.Unit).Distinct().Count() != orders.Length
				|| orders.Sum(q => (long)q.Cost) > owner.gold) return false;
		foreach (var q in orders) {
			if (q.Reason != Block.None || !Present(owner, q.Unit, q.Origin) || Offer(data, q.Unit) != q)
				return false;
		}
		// A unit upgrade only changes that unit and the treasury.
		return orders.All(q => UnitUpgrade.Upgrade(data, q.Unit));
	}

	// A fortified defender can enlist. Never silently interrupt a route,
	// worker job, patrol or automation to make a unit available.
	internal static bool Available(MapUnit unit) =>
		unit.movementPoints.canMove && !unit.IsLoaded() && !unit.IsOnSentry && !unit.onAirSuperiority
		&& !unit.isAutomated && unit.WorkerJob == null && !(unit.path?.PathLength() > 0);

	internal static bool CanForm(MapUnit leader) =>
		leader.IsMilitaryLeader() && Available(leader) && leader.CanBuildArmy()
		&& MapUnit.CanSupportAnotherArmy(leader.owner);

	internal static bool Form(GameData data, Player owner, int turn, MapUnit leader, Tile origin) =>
		data.turn == turn && Present(owner, leader, origin) && CanForm(leader) && leader.BuildArmy() != null;

	internal static bool CanAdd(MapUnit army, MapUnit unit) =>
		army.IsArmy() && !army.IsLoaded() && unit.location == army.location
		&& unit.owner == army.owner && unit.hitPointsRemaining > 0 && unit.CanJoinArmy()
		&& Available(unit) && unit.GetTransportsToBoard(army.location).Contains(army);

	internal enum Priority { Attack, Defense, Speed }

	// Preserve manual picks. Only suggest occupants for the remaining places.
	internal static MapUnit[] Suggest(MapUnit army, IEnumerable<MapUnit> candidates, HashSet<MapUnit> chosen, Priority priority) {
		int places = army.FreeCapacity() - chosen.Count;
		if (places <= 0) return [];
		return candidates.Distinct().Where(u => !chosen.Contains(u) && CanAdd(army, u))
			.OrderByDescending(u => priority switch {
				Priority.Attack => u.unitType.attack,
				Priority.Defense => u.unitType.defense,
				_ => u.MaxMovementPoints()
			})
			.ThenByDescending(u => u.MaxMovementPoints())
			.ThenByDescending(u => u.hitPointsRemaining)
			.ThenByDescending(u => u.unitType.attack)
			.ThenByDescending(u => u.unitType.defense)
			.Take(places).ToArray();
	}

	internal record Recruit(MapUnit Unit, UnitPrototype Type);

	internal static bool Reinforce(GameData data, Player owner, int turn, MapUnit army, Tile origin,
			MapUnit[] members, Recruit[] recruits) {
		if (data.turn != turn || !Present(owner, army, origin) || !army.IsArmy()
				|| !army.ArmyMembers().SequenceEqual(members) || recruits.Length == 0
				|| recruits.Length > army.FreeCapacity() || recruits.Select(r => r.Unit).Distinct().Count() != recruits.Length
				|| recruits.Any(r => !Present(owner, r.Unit, origin) || r.Unit.unitType != r.Type || !CanAdd(army, r.Unit)))
			return false;
		foreach (var recruit in recruits) recruit.Unit.BoardTransport(army);
		return true;
	}
}
