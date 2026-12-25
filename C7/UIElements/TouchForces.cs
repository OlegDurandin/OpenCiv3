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
}
