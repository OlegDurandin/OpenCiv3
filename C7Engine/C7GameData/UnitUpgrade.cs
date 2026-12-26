using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData.Save;
using Serilog;
using static C7Engine.Translation;

namespace C7GameData;

// Civ3's unit upgrade ([U], and [Shift]-[U] for every unit of the type).
//
// - "You can also upgrade your older units in any city that has a Barracks
//   improvement and is able to build the new unit" (the manual); the
//   Civilopedia adds the Harbor for ships and the Airport for planes, the
//   buildings that make veterans of each (BIQ flags).
// - The new unit is the best one of the unit's upgrade chain that the city
//   can build, so the city needs its strategic resources too.
// - It costs (new shields - old shields) x RULE "Upgrade Cost" gold (3 in
//   Conquests, 2 before; CivFanatics threads 94826, 98637), halved by
//   Leonardo's Workshop (BIQ flag "cheaper upgrades").
// - The unit keeps its damage and orders. Elites revert to veteran. The
//   moves it has left are kept too (our choice: no source says).
public static class UnitUpgrade {
	private static readonly ILogger log = Log.ForContext(typeof(UnitUpgrade));

	// The unit this one would become here, or null.
	public static UnitPrototype Target(GameData gameData, MapUnit unit) {
		if (unit.IsInArmy() || !unit.unitType.actions.Contains(UnitAction.Upgrade)) {
			return null;
		}
		City city = unit.location?.cityAtTile;
		if (city == null || city.owner != unit.owner || !HasUpgradeBuilding(city, unit)) {
			return null;
		}
		HashSet<Resource> resources = gameData.GetTradeNetwork().GetResourcesAvailableToCity(city.owner, city).Keys.ToHashSet();
		return unit.unitType.GetProducibleUpgrade(city, resources);
	}

	// The Barracks for land units, the Harbor for ships, the Airport for
	// planes.
	public static bool HasUpgradeBuilding(City city, MapUnit unit) {
		return city.HasTrainingFacility(unit);
	}

	public static int Cost(Player player, UnitPrototype from, UnitPrototype to) {
		int cost = System.Math.Max(0, to.shieldCost - from.shieldCost) * player.rules.UpgradeCost;
		if (HasLeonardo(player)) {
			cost /= 2;
		}
		return cost;
	}

	private static bool HasLeonardo(Player player) {
		return player.GetActiveWonders().Any(w => w.Item2.building.HasWonderFlag(SaveBuilding.WonderFlag.CheaperUpgrades));
	}

	// Why the unit can't be upgraded now, or null if it can.
	public static string WhyNot(GameData gameData, MapUnit unit) {
		UnitPrototype target = Target(gameData, unit);
		if (target == null) {
			return Tr("This unit can't be upgraded here.");
		}
		int cost = Cost(unit.owner, unit.unitType, target);
		if (unit.owner.gold < cost) {
			return TrFormat("Upgrading to {0} costs {1} gold; we have {2}.", Tr(target.name), cost, unit.owner.gold);
		}
		return null;
	}

	// Upgrades the unit and pays for it. Returns whether it was upgraded.
	public static bool Upgrade(GameData gameData, MapUnit unit) {
		UnitPrototype target = Target(gameData, unit);
		if (target == null) {
			return false;
		}
		int cost = Cost(unit.owner, unit.unitType, target);
		if (unit.owner.gold < cost) {
			return false;
		}
		unit.owner.gold -= cost;

		log.Information($"{unit.owner} upgrades {unit} to {target.name} for {cost} gold");
		int damage = unit.maxHitPoints - unit.hitPointsRemaining;
		// Upgrading an elite (including an elite that generated a leader)
		// gives a veteran that can earn a fresh promotion and leader.
		if (gameData.experienceLevels.Count >= 2 && unit.experienceLevel == gameData.experienceLevels[^1]) {
			unit.experienceLevel = gameData.experienceLevels[^2];
			unit.experienceLevelKey = unit.experienceLevel.key;
			unit.hasProducedLeader = false;
		}
		if (unit.name == unit.unitType.name)
			unit.name = target.name;
		unit.unitType = target;
		unit.hitPointsRemaining = System.Math.Max(1, unit.maxHitPoints - damage);
		return true;
	}

	// The [U] order: upgrades the unit, or tells the player why not.
	public static void Order(GameData gameData, MapUnit unit) {
		string whyNot = WhyNot(gameData, unit);
		if (whyNot != null) {
			new MsgShowTemporaryPopup(unit.owner.id, whyNot, unit.location).send();
			return;
		}
		Upgrade(gameData, unit);
	}

	// The [Shift]-[U] order.
	public static void OrderAllOfType(GameData gameData, MapUnit unit) {
		string name = Tr(unit.unitType.name);
		int upgraded = UpgradeAllOfType(gameData, unit);
		string message = upgraded == 0 ? WhyNot(gameData, unit) ?? Tr("This unit can't be upgraded here.")
			: TrFormat("{0} upgraded: {1}.", name, upgraded);
		new MsgShowTemporaryPopup(unit.owner.id, message, unit.location).send();
	}

	// [Shift]-[U]: "To upgrade all units of a specific type, activate a unit,
	// then press [Shift]-[U]" (the manual). As many as the treasury allows,
	// in the order the units were made. Returns how many were upgraded.
	public static int UpgradeAllOfType(GameData gameData, MapUnit unit) {
		UnitPrototype type = unit.unitType;
		int upgraded = 0;
		foreach (MapUnit u in unit.owner.units.Where(u => u.unitType == type).ToList()) {
			if (Upgrade(gameData, u)) {
				++upgraded;
			}
		}
		return upgraded;
	}
}
