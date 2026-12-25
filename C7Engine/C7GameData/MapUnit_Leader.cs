using System.Linq;
using C7Engine;
using C7GameData.Save;

namespace C7GameData;

// Civ3's military great leaders.
//
// - A leader can be born when an elite unit wins a battle against another
//   civilization: never against barbarians, never from an army, and at most
//   once per unit before an upgrade. The chance is in the rules (1 in 16, or 1 in 12 with a
//   building that increases it, the Heroic Epic).
// - A civilization can only have so many leaders at once (the rules say how
//   many, 1 by default).
// - The leader appears where the winner stands and takes the next name from
//   its civilization's list of great leaders.
// - In one of its owner's cities a leader can create an army, if the
//   civilization has enough cities to support it, or finish the city's current
//   building at once. Like in Conquests, that can't be a great wonder: only a
//   scientific leader can rush those. Either way the leader is used up.
//
// Scientific leaders are the same unit type, marked by isScientificLeader.
//
// - Being the first civilization to research a technology can produce one:
//   3% of the time, 5% for Scientific civilizations (the rules hold both).
//   Military and scientific leaders count separately against their limits.
// - It appears in the capital and takes the next name from its
//   civilization's list of scientific leaders.
// - In any of its owner's cities it can start an Age of Science (more
//   research in every city, for as long as a golden age; starting another
//   one restarts it), or finish the city's building at once, great wonders
//   included. Civ3 says to take it to the capital, but the age covers the
//   whole civilization either way, so any city will do.
public partial class MapUnit {
	// Whether this unit has already produced a leader. A unit only does once.
	public bool hasProducedLeader;

	// Leaders are military leaders unless this is set.
	public bool isScientificLeader;

	public bool IsMilitaryLeader() => unitType.isLeader && !isScientificLeader;
	public bool IsScientificLeader() => unitType.isLeader && isScientificLeader;

	private City OwnCityHere() {
		City city = location?.cityAtTile;
		return (city != null && city != City.NONE && city.owner == owner) ? city : null;
	}

	public bool CanBuildArmy() {
		return !isScientificLeader && unitType.actions.Contains(UnitAction.BuildArmy) && OwnCityHere() != null && ArmyPrototype() != null;
	}

	public bool CanStartScienceAge() {
		return IsScientificLeader() && OwnCityHere() != null;
	}

	// Starts an Age of Science for the leader's civilization and uses it up.
	public bool StartScienceAge() {
		if (!CanStartScienceAge()) {
			return false;
		}
		owner.StartScienceAge();
		RemoveFromPlay();
		return true;
	}

	public bool CanHurryBuilding() {
		if (!unitType.actions.Contains(UnitAction.HurryBuilding)) {
			return false;
		}
		City city = OwnCityHere();
		// Only scientific leaders can rush great wonders.
		if (city == null || city.itemBeingProduced is not Building building || (building.IsGreatWonder() && !isScientificLeader)) {
			return false;
		}
		return city.shieldsStored < owner.ShieldCost(building);
	}

	private UnitPrototype ArmyPrototype() {
		string name = EngineStorage.gameData.rules.BuildArmyUnit;
		return EngineStorage.gameData.unitPrototypes.FirstOrDefault(p => p.name == name);
	}

	// Turns this leader into an empty army in its city. Returns the army, or
	// null if the civilization can't support another one, in which case the
	// leader stays.
	public MapUnit BuildArmy() {
		if (!CanBuildArmy()) {
			return null;
		}
		if (!CanSupportAnotherArmy(owner)) {
			if (owner.isHuman) {
				new MsgShowTemporaryPopup(owner.id, Translation.Tr("We do not have enough cities to support another army."), location).send();
			}
			return null;
		}
		Tile tile = location;
		MapUnit army = EngineStorage.gameData.SpawnUnit(owner, ArmyPrototype(), tile);
		RemoveFromPlay();
		owner.tileKnowledge.AddTileToKnown(tile, recomputeActiveTiles: true);
		return army;
	}

	// Fills the city's current building with shields, so that it is finished
	// at the end of the turn, and uses up the leader.
	public bool HurryBuilding() {
		if (!CanHurryBuilding()) {
			return false;
		}
		City city = OwnCityHere();
		city.SetStoredShields(owner.ShieldCost(city.itemBeingProduced));
		RemoveFromPlay();
		return true;
	}

	// Called when this unit has just beaten the opponent, before its
	// promotion roll: only units that were already elite can produce a leader.
	internal void RollForLeader(MapUnit opponent, bool defending) {
		GameData gameData = EngineStorage.gameData;
		Rules rules = gameData.rules;
		if (owner.isBarbarians || opponent.owner.isBarbarians || owner == opponent.owner) {
			return;
		}
		if (IsArmy() || IsInArmy() || hasProducedLeader || experienceLevel == null || experienceLevel != gameData.experienceLevels.LastOrDefault()) {
			return;
		}
		UnitPrototype leaderType = gameData.unitPrototypes.FirstOrDefault(p => p.name == rules.BattleCreatedUnit);
		// A waiting scientific leader also occupies a military leader slot.
		if (leaderType == null || owner.units.Count(u => u.unitType.isLeader) >= rules.MaxMilitaryLeaders) {
			return;
		}

		bool increasedChance = owner.OwnsBuilding(b => b.HasWonderFlag(SaveBuilding.WonderFlag.IncreasesLeaderChance));
		double chance = increasedChance ? rules.IncreasedLeaderChance : rules.LeaderChance;
		// CivFanatics, Creating and Using Leaders: 1/32 or 1/24 on defense.
		if (defending)
			chance /= 2;
		if (GameData.rng.NextDouble() >= chance) {
			return;
		}

		hasProducedLeader = true;
		MapUnit leader = gameData.SpawnUnit(owner, leaderType, location);
		leader.name = NextGreatLeaderName(owner, leaderType);
		owner.greatLeadersCreated += 1;
		if (owner.isHuman) {
			new MsgGreatLeaderAppeared(owner.id, leader.name, location).send();
		}
	}

	// The civilization's great leader names are used in order, then the unit
	// type's name.
	private static string NextGreatLeaderName(Player player, UnitPrototype leaderType) {
		var names = player.civilization.greatLeaderNames;
		if (player.greatLeadersCreated < names.Count) {
			return Translation.Tr(names[player.greatLeadersCreated]);
		}
		return Translation.Tr(leaderType.name);
	}

	// Called when the player is the first civilization to research a technology.
	internal static void RollForScientificLeader(Player player) {
		GameData gameData = EngineStorage.gameData;
		Rules rules = gameData.rules;
		City capital = player.cities.FirstOrDefault(c => c.IsCapital());
		if (!rules.AllowScientificLeaders || player.isBarbarians || capital == null) {
			return;
		}
		UnitPrototype leaderType = gameData.unitPrototypes.FirstOrDefault(p => p.name == rules.BattleCreatedUnit);
		if (leaderType == null || player.units.Count(u => u.IsScientificLeader()) >= rules.MaxScientificLeaders) {
			return;
		}
		double chance = player.IsScientific() ? rules.ScientificLeaderChanceForScientificCivs : rules.ScientificLeaderChance;
		if (GameData.rng.NextDouble() >= chance) {
			return;
		}

		MapUnit leader = gameData.SpawnUnit(player, leaderType, capital.location);
		leader.isScientificLeader = true;
		var names = player.civilization.scientificLeaderNames;
		leader.name = Translation.Tr(player.scientificLeadersCreated < names.Count ? names[player.scientificLeadersCreated] : "Scientific Leader");
		player.scientificLeadersCreated += 1;
		if (player.isHuman) {
			new MsgGreatLeaderAppeared(player.id, leader.name, capital.location, scientific: true).send();
		}
	}
}
