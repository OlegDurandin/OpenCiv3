using System;
using System.Linq;
using C7Engine;
using Serilog;
using static C7Engine.Translation;

namespace C7GameData;

// What a power loses when its treasury can't meet the bills
// (Civ3Conquests.exe 0x560460, 0x55df80, 0x560230, 0x4c1620, 0x4457b0).
//
// Army pay and building upkeep are two separate bills. Three times out of
// four the buildings come first. Each bill that isn't met empties the
// treasury and costs at most one unit or one building a turn. A building is
// sold, not destroyed, so its price can still go towards the army.
internal static class Insolvency {
	private static readonly ILogger log = Log.ForContext(typeof(Insolvency));

	internal static void PayBills(GameData game, Player player, int support, int maintenance) {
		// The order only matters, and only takes a roll, when money is short.
		bool armyFirst = player.gold < (long)support + maintenance && GameData.rng.Next(4) == 0;
		if (armyFirst) PayArmy(game, player, support);
		if (!Pay(player, maintenance) && player.PaysForDeficits(game)) SellSomething(game, player);
		if (!armyFirst) PayArmy(game, player, support);
	}

	private static bool Pay(Player player, int bill) {
		bool met = bill <= player.gold;
		player.gold = met ? player.gold - bill : 0;
		return met;
	}

	private static void PayArmy(GameData game, Player player, int support) {
		if (Pay(player, support) || !player.PaysForDeficits(game)) return;
		MapUnit unit = UnitToDisband(game, player);
		if (unit == null) return;
		log.Information("{Player} cannot pay for {Unit}, disbanding it", player, unit);
		if (player.isHuman)
			new MsgShowTemporaryPopup(player.id, TrFormat("Our treasury is empty. We had to disband {0}.", Tr(unit.name)), unit.location).send();
		game.RemoveUnit(unit);
	}

	// Starts from a random city and a random building, and takes the first
	// one that costs upkeep.
	private static void SellSomething(GameData game, Player player) {
		if (game.cities.Count == 0 || game.Buildings.Count == 0) return;
		int firstCity = GameData.rng.Next(game.cities.Count);
		for (int i = 0; i < game.cities.Count; i++) {
			City city = game.cities[(firstCity + i) % game.cities.Count];
			if (city.owner != player) continue;
			int firstBuilding = GameData.rng.Next(game.Buildings.Count);
			for (int j = 0; j < game.Buildings.Count; j++) {
				Building building = game.Buildings[(firstBuilding + j) % game.Buildings.Count];
				if (!BuildingSales.IsSaleable(building) || city.MaintenanceOf(building) <= 0
						|| !city.constructed_buildings.Any(cb => cb.building == building)) continue;
				var (gold, _) = BuildingSales.Liquidate(game, city, building);
				log.Information("{Player} sold {Building} in {City} for {Gold} to cover a deficit", player, building.name, city, gold);
				if (player.isHuman)
					new MsgShowTemporaryPopup(player.id, TrFormat("Our treasury is empty. We sold {0} in {1}.", Tr(building.name), city.name), city.location).send();
				return;
			}
		}
	}

	internal static MapUnit UnitToDisband(GameData game, Player player) {
		MapUnit best = null;
		int highest = 0;
		foreach (MapUnit unit in player.units) {
			if (unit.unitType.isKing || unit.unitType.isFlag || unit.IsCaptive() || unit.IsInArmy()
					|| (unit.IsLoaded() && unit.location.cityAtTile == null)
					|| unit.location.unitsOnTile.Any(cargo => cargo.IsLoadedIn(unit))) continue;
			int score = Expendability(game, player, unit);
			if (score <= highest) continue;
			(best, highest) = (unit, score);
		}
		return best;
	}

	// The original divides 10,000 by what the unit's AI strategy is worth.
	// Ours: the import doesn't keep AI strategies, so the role comes from the
	// unit's abilities; the AI's own list of continents to fight on and the
	// defender it wants for each city don't count.
	internal static int Expendability(GameData game, Player player, MapUnit unit) {
		UnitPrototype type = unit.unitType;
		Tile tile = unit.location;
		int score = 10000;
		if (type.isLeader) score /= 256;
		else if (type.isArmy) score /= 128;
		else if (type.isSettler) score /= player.units.Count(u => u.unitType.isSettler) switch { < 2 => 64, < 4 => 32, < 8 => 16, _ => 8 };
		else if (type.isWorker) score /= WorkerValue(player.units.Count(u => u.unitType.isWorker), player.cities.Count);
		else if (type.nuclearWeapon) score /= 64;
		else if (type.IsAirUnit()) score /= type.bombard > 0 ? 4 : type.attack > 0 || type.defense > 0 ? 8 : 2;
		else if (type.IsSeaUnit()) {
			if (type.canCarryAircraft) score /= 32;
			else if (type.canCarryTacticalMissiles || type.capacity == 0) score /= 16;
			else score /= player.units.Count(u => IsTransport(u.unitType)) switch { > 2 => 8, 2 => 16, _ => 32 };
		} else if (type.attack == 0 && type.defense == 0) score /= type.bombard > 0 ? 2 : 1;
		else if (!IsDefender(type)) score = 625;
		else if (tile.cityAtTile is not { } city) score /= 16;
		else {
			if (city.IsCapital()) score /= 2;
			int defenders = tile.unitsOnTile.Count(u => u.owner == player && IsDefender(u.unitType));
			score /= defenders <= 1 ? 256 : defenders == 2 || EnemyNearby(player, tile) ? 64
				: defenders switch { 3 => 16, 4 => 8, 5 => 4, 6 => 2, _ => 1 };
		}

		bool fights = type.attack > 0 || type.defense > 0;
		if (fights) {
			int rank = game.experienceLevels.IndexOf(unit.experienceLevel);
			score = rank switch { 0 => score * 2, 2 => score / 2, 3 => score / 4, _ => score };
		}
		score /= type.populationCost + 1;
		if (unit.name != type.name) score /= 16;

		// A unit far from home goes before one that guards it.
		int distance = player.cities.Count == 0 ? 0 : player.cities.Min(c => c.location.DistanceTo(tile));
		if (fights && !tile.IsLand()) distance /= 4;
		score += distance + 1;
		if (!type.isLeader) score += 500 / Math.Max(1, player.ShieldCost(type));
		if (tile.IsLand() && !type.isSettler && !player.cities.Any(c => c.location.continent == tile.continent)) score *= 2;
		return score;
	}

	private static bool IsDefender(UnitPrototype type) =>
		type.IsLandUnit() && type.defense > 0 && type.defense >= type.attack && !type.isArmy;

	private static bool IsTransport(UnitPrototype type) =>
		type.IsSeaUnit() && type.capacity > 0 && !type.canCarryAircraft && !type.canCarryTacticalMissiles;

	// Spare workers go first, and the last one per six cities almost never.
	private static int WorkerValue(int workers, int cities) {
		for (int sixths = 6, value = 1; sixths > 0; sixths--, value *= 2)
			if (workers > sixths * cities / 6 + 1) return value;
		return 64;
	}

	private static bool EnemyNearby(Player player, Tile tile) =>
		tile.GetTilesWithinRankDistance(3).Any(t => Tile.IsTileValid(t) && t.continent == tile.continent
			&& t.unitsOnTile.Any(u => u.owner != player && u.IsVisibleTo(player) && PlayerRelationship.AtWar(player, u.owner)));
}
