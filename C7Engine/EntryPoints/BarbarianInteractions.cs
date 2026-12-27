using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using C7GameData;

namespace C7Engine;

public class BarbarianInteractions {
	public static int SpawnBarbarians(GameData gameData) {
		Player barbPlayer = gameData.players.Find(player => player.isBarbarians);
		var activity = gameData.barbarianInfo.barbarianActivity;

		if (activity == BarbarianActivity.None)
			return 0;

		// A random number of camps will spawn a unit each turn.
		var spawnRate = DetermineSpawnRate(activity);
		var spawnMeasure = spawnRate * GameData.rng.Next(gameData.map.barbarianCamps.Count);
		int barbariansToSpawn = (int)Math.Ceiling(spawnMeasure);

		// Make the spawn locations random by shuffling a list of camp indexes
		List<int> tileIndicies = Enumerable.Range(0, gameData.map.barbarianCamps.Count).ToList();
		GameData.rng.Shuffle<int>(CollectionsMarshal.AsSpan(tileIndicies));

		// Sample barbarian camps
		var spawningCamps = tileIndicies
			.Select(i => gameData.map.barbarianCamps[i])
			.Take(barbariansToSpawn);

		// Spawn a unit
		foreach (Tile camp in spawningCamps) {
			UnitPrototype unitType = SelectBarbarianUnitType(gameData.barbarianInfo, camp);
			Tile tile = SelectSpawnTile(barbPlayer, camp, unitType);
			if (tile != null) {
				gameData.SpawnUnit(barbPlayer, unitType, tile);
			}
		}

		return barbariansToSpawn;
	}

	/// <summary>
	/// Apply barbarian activity level to barbarian unit spawn rate. Currently NOT based on Civ3 values.
	/// TODO: Make configurable
	/// TODO: Determine what these values are in Civ3 (could be a constant across all) 
	/// </summary>
	private static float DetermineSpawnRate(BarbarianActivity activity) {
		switch (activity) {
			case BarbarianActivity.None:
				return 0;
			case BarbarianActivity.Sedentary:
				return 0.03f;
			case BarbarianActivity.Roaming:
				return 0.05f;
			case BarbarianActivity.Restless:
				return 0.08f;
			case BarbarianActivity.Raging:
				return 0.12f;
			default:
				throw new ArgumentOutOfRangeException(nameof(activity), activity, null);
		}

	}

	// A massive uprising: when the second civilization enters an era, hordes
	// of horsemen gather at the camps (script.txt
	// SUMMARY_BARBARIAN_EXPLOSION_CITY: "near the city of $CITY0"; CivFanatics
	// posts give the second civilization as the trigger and 8 to 24 horsemen by
	// barbarian activity as the size).
	//
	// Ours: every camp rises; sedentary barbarians, who by the manual keep to
	// their camps, don't; a player hears of the camp nearest to its cities.
	public static bool CheckForUprising(GameData gameData) {
		int era = gameData.players.Where(p => !p.isBarbarians).Select(p => p.EraIndex())
			.OrderByDescending(e => e).Skip(1).FirstOrDefault();
		int? last = gameData.uprisingEra;
		// A scenario or an older save may start in a later era; that is no news.
		if (last == null || era > last) {
			gameData.uprisingEra = era;
		}
		return last != null && era > last && Uprise(gameData);
	}

	internal static int UprisingSize(BarbarianActivity activity) => activity switch {
		BarbarianActivity.Roaming => 8,
		BarbarianActivity.Restless => 16,
		BarbarianActivity.Raging => 24,
		_ => 0,
	};

	private static bool Uprise(GameData gameData) {
		int size = UprisingSize(gameData.barbarianInfo.barbarianActivity);
		Player barbarians = gameData.players.Find(p => p.isBarbarians);
		UnitPrototype horseman = gameData.barbarianInfo.advancedBarbarian ?? gameData.barbarianInfo.basicBarbarian;
		List<Tile> camps = gameData.map.barbarianCamps.ToList();
		if (size == 0 || barbarians == null || horseman == null || camps.Count == 0) {
			return false;
		}
		foreach (Tile camp in camps) {
			for (int i = 0; i < size; i++) {
				gameData.SpawnUnit(barbarians, horseman, camp);
			}
		}
		foreach (Player player in gameData.players.Where(p => p.isHuman && p.cities.Count > 0)) {
			City city = player.cities.MinBy(c => camps.Min(camp => camp.DistanceTo(c.location)));
			new MsgShowTemporaryPopup(player.id,
				Translation.TrFormat("A barbarian uprising has broken out near {0}!", city.name), city.location).send();
		}
		return true;
	}

	// What a barbarian unit does to the city it enters. Civ3 has four outcomes
	// (script.txt BARBARIAN_CAPTURE_CITY_GOLD, _PRODUCTION, _POPULATION and
	// BARBARIAN_DESTROY_WALLS) but doesn't say how it chooses.
	//
	// Ours: one at random of those that can happen; the last citizen always
	// survives, and a quarter of the people die, as a quarter of the gold goes.
	public enum Loss { Gold, Production, Population, Walls }

	internal static List<Loss> PossibleLosses(City city) {
		List<Loss> losses = [];
		if (city.owner.gold > 0) losses.Add(Loss.Gold);
		if (city.shieldsStored > 0) losses.Add(Loss.Production);
		if (city.residents.Count > 1) losses.Add(Loss.Population);
		if (city.constructed_buildings.Any(cb => IsWall(cb.building))) losses.Add(Loss.Walls);
		if (losses.Count == 0) losses.Add(Loss.Gold);
		return losses;
	}

	private static bool IsWall(Building building) => building.providesWalls && !building.IsGreatWonder() && !building.isSmallWonder;

	internal static void Ransack(MapUnit unit, City city, Loss loss, Func<int> ransackGold) {
		int gold = 0;
		string lost = null;
		switch (loss) {
			case Loss.Gold:
				gold = ransackGold();
				city.owner.gold -= gold;
				break;
			case Loss.Production:
				lost = city.itemBeingProduced?.name;
				city.SetStoredShields(0);
				break;
			case Loss.Population:
				for (int dead = Math.Max(1, city.residents.Count / 4); dead > 0; dead--) {
					city.RemoveRandomCitizen();
				}
				break;
			case Loss.Walls:
				CityBuilding walls = city.constructed_buildings.First(cb => IsWall(cb.building));
				lost = walls.building.name;
				city.RemoveBuilding(walls);
				break;
		}
		if (city.owner.isHuman) {
			new MsgCityRansacked(city.owner.id, city, unit.owner.civilization.adjective, gold) { loss = loss, lost = lost }.send();
		}
	}

	public static UnitPrototype SelectBarbarianUnitType(BarbarianInfo barbInfo, Tile tile) {
		// Coastal camps have a 20% chance of spawning a sea unit
		if (tile.NeighborsWater() && GameData.rng.Next(100) < 20) {
			return barbInfo.barbarianSeaUnitProto;
		}

		// Land units are generated in a 3:1 ratio, three advanced units for every basic barbarian
		return GameData.rng.Next(100) < 25 ? barbInfo.advancedBarbarian : barbInfo.basicBarbarian;
	}

	public static Tile SelectSpawnTile(Player player, Tile camp, UnitPrototype unitType) {
		// Spawn land units at the camp
		if (unitType.IsLandUnit())
			return camp;

		// Spawn sea units on a coast tile, but not in a lake or on a tile occupied by another player
		bool CanSpawnSeaUnits(Tile t) =>
			t.IsCoast() && !t.isFreshWater && t.unitsOnTile.TrueForAll(u => u.owner == player);

		if (unitType.IsSeaUnit()) {
			// Check first two ranks around camp for a suitable tile, or bail with a null 
			return camp.FindInRing(1, CanSpawnSeaUnits)
				?? camp.FindInRing(2, CanSpawnSeaUnits);
		}

		// Default to camp 
		return camp;
	}
}
