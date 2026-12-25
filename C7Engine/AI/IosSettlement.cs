using System.Linq;
using C7GameData;

namespace C7Engine.AI;

// Land expansion competes for local escorts. An island with a single town
// must still be able to expand when the mainland has a backlog.
internal static class IosSettlement {
	internal static bool HasCapacity(City city, int openSites) {
		var player = city.owner;
		int continent = city.location.continent;
		int towns = player.cities.Count(c => c.location.continent == continent);
		int orders = player.cities.Count(c => c != city && c.location.continent == continent
			&& c.itemBeingProduced is UnitPrototype { isSettler: true });

		// Allow a second expedition once the first town has expanded, then
		// another for every three towns. This is a ceiling, not a target.
		int limit = 1 + (towns + 1) / 3;
		int committed = orders;
		int unplanned = orders;
		foreach (var unit in player.units) {
			if (!unit.unitType.isSettler || unit.IsLoaded() || unit.settlementTarget != null
					|| unit.location.continent != continent)
				continue;
			++committed;
			// Reserved destinations have already been removed from openSites.
			// Newly trained settlers and those in a reloaded save have no plan.
			if (unit.currentAI is not SettlerAI plan || !Tile.IsTileValid(plan.data.destination))
				++unplanned;
		}
		return committed < limit && unplanned < openSites;
	}

	// Review old saves before the next production tick. Preserve the most
	// advanced orders, queued projects and the shields already invested.
	internal static void ReviewOrders(Player player) {
		if (player.isHuman || player.isBarbarians) return;
		foreach (var city in player.cities.Where(c => c.itemBeingProduced is UnitPrototype { isSettler: true }
				&& c.ProductionQueue.Count == 0).OrderBy(c => c.shieldsStored)) {
			if (HasCapacity(city, int.MaxValue)) continue;
			// Normal scoring still permits a prepared overseas expedition.
			if (ChooseProducible.Choose(city, player) is { } replacement)
				city.SetItemBeingProduced(replacement);
		}
	}
}
