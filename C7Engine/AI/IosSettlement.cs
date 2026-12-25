using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;

namespace C7Engine.AI;

// Land expansion competes for local escorts. An island with a single town
// must still be able to expand when the mainland has a backlog.
internal static class IosSettlement {
	// Allow a second expedition once the first town has expanded, then
	// another for every three towns. This is a ceiling, not a target.
	private static int Limit(Player player, int continent) =>
		1 + (player.cities.Count(c => c.location.continent == continent) + 1) / 3;

	private static bool Local(MapUnit unit, int continent) => unit.unitType.isSettler && !unit.IsLoaded()
		&& unit.settlementTarget == null && unit.location.continent == continent;

	internal static bool HasCapacity(City city, int openSites) {
		var player = city.owner;
		int continent = city.location.continent;
		int orders = player.cities.Count(c => c != city && c.location.continent == continent
			&& c.itemBeingProduced is UnitPrototype { isSettler: true });

		int committed = orders;
		int unplanned = orders;
		foreach (var unit in player.units) {
			if (!Local(unit, continent)) continue;
			++committed;
			// Reserved destinations have already been removed from openSites.
			// Newly trained settlers and those in a reloaded save have no plan.
			if (unit.currentAI is not SettlerAI plan || !Tile.IsTileValid(plan.data.destination))
				++unplanned;
		}
		return committed < Limit(player, continent) && unplanned < openSites;
	}

	// A continent can be split by rival borders or impassable terrain.
	// Stop at the first viable site when checking a production candidate.
	internal static bool CanExpand(City city, UnitPrototype type, int openSites) {
		if (!HasCapacity(city, openSites)) return false;
		var preview = type.GetInstance(ID.None(type.name), type, city.owner, location: city.location);
		var reserved = SettlerLocationAI.ReservedSites(city.owner.units.FindAll(u => u.unitType.isSettler));
		return Reachable(preview).Any(t => t.IsAllowCities() && !reserved.Contains(t)
			&& !SettlerLocationAI.IsInvalidCityLocation(t));
	}

	// Review old saves before the next production tick. Preserve the most
	// advanced orders, queued projects and the shields already invested.
	internal static void ReviewOrders(Player player) {
		if (player.isHuman || player.isBarbarians) return;
		// Changing build orders cannot change the terrain. Discard these
		// scores at the end of the review, before any city or unit moves.
		SettlerLocationAI.WaitingSettlers sites = null;
		foreach (var city in player.cities.Where(c => c.itemBeingProduced is UnitPrototype { isSettler: true }
				&& c.ProductionQueue.Count == 0).OrderBy(c => c.shieldsStored)) {
			if (HasCapacity(city, int.MaxValue)) continue;
			// Normal scoring still permits a prepared overseas expedition.
			if (ChooseProducible.Choose(city, player, sites ??= new(player)) is { } replacement)
				city.SetItemBeingProduced(replacement);
		}
	}

	// A save restores positions but not escort pairs. A civilian stranded
	// outside town cannot recruit a guard there. Try a short, peaceful walk
	// to a nearby site or back to population capacity before waiting again.
	internal static async Task<bool> TryRecover(MapUnit unit) {
		var player = unit.owner;
		var here = unit.location;
		if (player.isHuman || player.isBarbarians || player.cities.Count == 0 || !unit.movementPoints.canMove
				|| !Local(unit, here.continent) || !here.IsLand()
				|| unit.currentAI != null && (unit.currentAI is not SettlerAI plan || !plan.WaitsForEscort(unit)))
			return false;

		int count = player.units.Count(u => Local(u, here.continent));
		int limit = Limit(player, here.continent);
		bool surplus = count > limit;
		if (!surplus && (here.HasCity() || here.unitsOnTile.Any(u => u.owner == player && u.CanDefendOnLand())))
			return false;

		if (here.cityAtTile?.owner == player && surplus && here.cityAtTile.FoodGrowthPerTurn() >= 0
				&& Colonies.JoinCity(unit))
			return true;
		if (here.HasCity()) return false;

		// Very old games can have hundreds of stranded units. Spread their
		// recovery over three turns without consuming the simulation RNG.
		if (count > 3 * limit && (unit.id.GetN + EngineStorage.gameData.turn) % 3 != 0) {
			unit.movementPoints.onConsumeAll();
			return true;
		}

		Tile step = RecoveryStep(unit, surplus);
		if (step == null) return false;
		if (step == here) {
			// Use the normal founding action, including its final legality check.
			unit.currentAI = new SettlerAI(new() { destination = here });
			return false;
		}
		// Drop the old reservation. Recheck borders, threats and city capacity
		// next turn instead of following a stale unescorted route.
		unit.currentAI = null;
		await unit.Move(here.DirectionTo(step));
		return true;
	}

	internal static Tile RecoveryStep(MapUnit unit, bool surplus) {
		var player = unit.owner;
		var here = unit.location;
		var otherSettlers = player.units.FindAll(u => u != unit && u.unitType.isSettler);
		var reserved = SettlerLocationAI.ReservedSites(otherSettlers);
		var seen = new HashSet<Tile> { here };
		Queue<(Tile tile, Tile first, int distance)> frontier = new();
		frontier.Enqueue((here, here, 0));
		Tile home = null;
		while (frontier.TryDequeue(out var next)) {
			var (tile, first, distance) = next;
			if (distance <= 3 && !reserved.Contains(tile) && tile.IsAllowCities()
					&& (tile.OwningPlayer() == null || tile.OwningPlayer() == player)
					&& !SettlerLocationAI.IsInvalidCityLocation(tile) && !Threatened(player, tile))
				return first;
			if (home == null && tile.cityAtTile is City city && city.owner == player
					&& (!surplus || city.CanGrowPopulationBy(unit.unitType.populationCost, EngineStorage.gameData)
						&& city.FoodGrowthPerTurn() >= 0))
				home = first;
			if (distance >= 8 || home != null && distance >= 3) continue;
			foreach (var neighbor in tile.neighbors.Values) {
				if (!Tile.IsTileValid(neighbor) || !seen.Add(neighbor) || !Passable(unit, neighbor)
						|| distance == 0 && Threatened(player, neighbor))
					continue;
				frontier.Enqueue((neighbor, distance == 0 ? neighbor : first, distance + 1));
			}
		}
		return home;
	}

	private static bool Passable(MapUnit unit, Tile tile) =>
		unit.owner.HasExploredTile(tile) && tile.IsLand()
		&& (tile.OwningPlayer() is not Player owner || owner == unit.owner)
		&& unit.CanEnterPeacefully(tile, out var intent) && intent == MapUnit.Intent.MoveFreely;

	// If the preferred site is cut off, find the whole reachable component
	// once, instead of retrying an A* search for each lower-ranked site.
	internal static IEnumerable<Tile> Reachable(MapUnit unit) {
		var seen = new HashSet<Tile> { unit.location };
		Queue<Tile> frontier = new();
		frontier.Enqueue(unit.location);
		while (frontier.TryDequeue(out var tile)) {
			yield return tile;
			foreach (var neighbor in tile.neighbors.Values) {
				if (Tile.IsTileValid(neighbor) && seen.Add(neighbor) && Passable(unit, neighbor))
					frontier.Enqueue(neighbor);
			}
		}
	}

	private static bool Threatened(Player player, Tile tile) =>
		tile.neighbors.Values.Any(t => Tile.IsTileValid(t) && t.unitsOnTile.Count > 0
			&& player.tileKnowledge.isActiveTile(t) && t.UnitsVisibleTo(player).Any(u =>
				u.owner != player && (u.owner.isBarbarians || PlayerRelationship.AtWar(player, u.owner))
				&& !u.IsLoaded() && u.IsLandUnit() && u.CanAttack()));
}
