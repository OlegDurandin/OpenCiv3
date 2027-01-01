using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;

namespace C7Engine;

public class BarbarianInteractions {
	// The rules below were read from Civ3Conquests.exe (addresses in comments).
	// They count the living civilizations, barbarians excluded, and scale with
	// the activity: sedentary 0, roaming 1, restless 2, raging 3.
	private const int MinimumCampLand = 75;
	private const int LargeWaterBody = 20;
	private const int SpawnOdds = 8;

	private static int Level(GameData gameData) => (int)gameData.barbarianInfo.barbarianActivity;

	private static int LivingCivs(GameData gameData) => gameData.players.Count(p => !p.isBarbarians && !p.defeated);

	// The barbarians' turn (0x560460). Sedentary barbarians get neither camps
	// nor units; they only come out of goody huts. Nothing happens until there
	// are two cities per civilization, and beyond four per civilization the
	// camps send advanced units and ships.
	public static void SpawnBarbarians(GameData gameData) {
		Player barbarians = gameData.players.Find(player => player.isBarbarians);
		int level = Level(gameData), civs = LivingCivs(gameData);
		int cities = gameData.players.Sum(p => p.cities.Count);
		if (barbarians == null || level <= 0 || cities < 2 * civs)
			return;

		BarbarianInfo info = gameData.barbarianInfo;
		bool late = cities > 4 * civs;
		UnitPrototype landUnit = late ? info.advancedBarbarian ?? info.basicBarbarian : info.basicBarbarian;
		foreach (Tile camp in gameData.map.barbarianCamps.ToList()) {
			if (landUnit != null && barbarians.units.Count(u => u.IsLandUnit()) < 2 * civs * level
					&& GameData.rng.Next(SpawnOdds) == 0)
				Spawn(gameData, barbarians, landUnit, camp, camp);

			if (late && barbarians.units.Count(u => u.IsWaterUnit()) < civs * level / 2
					&& GameData.rng.Next(SpawnOdds) == 0)
				SpawnShip(gameData, barbarians, camp);
		}

		if (gameData.map.barbarianCamps.Count < civs)
			CreateCamp(gameData, barbarians);
	}

	// The camp's units belong to its tribe (0x560603).
	private static void Spawn(GameData gameData, Player barbarians, UnitPrototype type, Tile camp, Tile tile) =>
		gameData.SpawnUnit(barbarians, type, tile).barbarianTribe = camp.barbarianTribe;

	private static void SpawnShip(GameData gameData, Player barbarians, Tile camp) {
		if (gameData.barbarianInfo.barbarianSeaUnitProto is UnitPrototype ship && ShipTile(barbarians, camp) is Tile water)
			Spawn(gameData, barbarians, ship, camp, water);
	}

	// The adjacent water tile of the largest water body that nobody else
	// occupies (0x5d8450). Small lakes get no ships.
	internal static Tile ShipTile(Player barbarians, Tile camp) {
		Tile best = Enumerable.Range(1, 8).Select(camp.GetTileAtNeighborIndex)
			.Where(t => t != Tile.NONE && t.IsWater() && t.unitsOnTile.TrueForAll(u => u.owner == barbarians))
			.MaxBy(t => BodySize(camp.map, t));
		return best != null && BodySize(camp.map, best) > LargeWaterBody ? best : null;
	}

	private static int BodySize(GameMap map, Tile tile) => map.tiles.Count(t => t.continent == tile.continent);

	// Tries a sixteenth of the map's tiles at random and settles the first
	// suitable one with two basic units (0x55f9a0).
	internal static bool CreateCamp(GameData gameData, Player barbarians) {
		GameMap map = gameData.map;
		// The land masses that are large enough and have a city.
		HashSet<int> settled = gameData.players.SelectMany(p => p.cities).Select(c => c.location.continent).ToHashSet();
		HashSet<int> lands = map.tiles.Where(t => settled.Contains(t.continent)).GroupBy(t => t.continent)
			.Where(g => g.Count() >= MinimumCampLand).Select(g => g.Key).ToHashSet();
		if (lands.Count == 0) return false;

		for (int attempt = map.tiles.Count / 16; attempt > 0; attempt--) {
			Tile tile = map.tiles[GameData.rng.Next(map.tiles.Count)];
			if (!lands.Contains(tile.continent) || !IsCampSite(map, tile)) continue;

			tile.barbarianTribe = BarbarianTribes.ForCamp(gameData, tile);
			tile.overlays.Add(gameData.terrainImprovements.First(t => t.layer == TerrainImprovement.Layer.BarbarianCamp));
			map.barbarianCamps.Add(tile);
			for (int i = 0; i < 2 && gameData.barbarianInfo.basicBarbarian != null; i++)
				Spawn(gameData, barbarians, gameData.barbarianInfo.basicBarbarian, tile, tile);
			return true;
		}
		return false;
	}

	// 0x5f2d20, and in 0x55f9a0 the map edge and the nearby troops.
	internal static bool IsCampSite(GameMap map, Tile tile) {
		if (tile.YCoordinate <= 0 || tile.YCoordinate >= map.numTilesTall - 1 || !tile.IsLand() || tile.HasCity()
				|| tile.HasColony || tile.HasGoodyHut() || tile.HasBarbarianCamp() || tile.unitsOnTile.Count > 0
				|| map.startingLocations.Contains(tile))
			return false;

		int size = (map.numTilesWide + map.numTilesTall) / 2;
		return Around(tile, Math.Min(4, size / 100) + 1).All(t => t.OwningPlayer() == null)
			&& Around(tile, 2).All(t => t.unitsOnTile.TrueForAll(u =>
				u.owner.isBarbarians || u.unitType.attack <= 0 && u.unitType.defense <= 0))
			&& Around(tile, Math.Min(4, size / 25) + 2).All(t => !t.HasBarbarianCamp());
	}

	private static IEnumerable<Tile> Around(Tile tile, int rank) => tile.GetTilesWithinTileSquare(rank).Where(t => t != Tile.NONE);

	// A massive uprising (0x55fcb0): when a civilization enters an era and is
	// the second one there, the camps are first brought up to one per
	// civilization, then hordes of advanced units gather at each of them.
	//
	// Ours: a player hears of the city nearest to a camp.
	public static bool CheckForUprising(GameData gameData, Player advanced) {
		Player barbarians = gameData.players.Find(p => p.isBarbarians);
		int size = UprisingSize(gameData.barbarianInfo.barbarianActivity);
		if (gameData.turn <= 0 || size == 0 || barbarians == null || advanced.isBarbarians
				|| gameData.players.Count(p => !p.isBarbarians && !p.defeated && p.EraIndex() == advanced.EraIndex()) != 2)
			return false;

		for (int missing = LivingCivs(gameData) - gameData.map.barbarianCamps.Count; missing > 0; missing--)
			CreateCamp(gameData, barbarians);

		UnitPrototype horseman = gameData.barbarianInfo.advancedBarbarian ?? gameData.barbarianInfo.basicBarbarian;
		List<Tile> camps = gameData.map.barbarianCamps.ToList();
		if (horseman == null || camps.Count == 0) return false;
		foreach (Tile camp in camps) {
			for (int i = 0; i < size; i++)
				Spawn(gameData, barbarians, horseman, camp, camp);
			SpawnShip(gameData, barbarians, camp);
		}
		foreach (Player player in gameData.players.Where(p => p.isHuman && p.cities.Count > 0)) {
			City city = player.cities.MinBy(c => camps.Min(camp => camp.DistanceTo(c.location)));
			new MsgShowTemporaryPopup(player.id,
				Translation.TrFormat("A barbarian uprising has broken out near {0}!", city.name), city.location).send();
		}
		return true;
	}

	internal static int UprisingSize(BarbarianActivity activity) => 8 * Math.Max(0, (int)activity);

	// What a barbarian unit does to the city it enters (0x5633c0). The order is
	// fixed: a town's fortifications, then a large stock of shields, then a
	// citizen of the owner's nationality, then gold. Fortifications that only
	// a wonder provides can't be destroyed, but still save the town.
	public enum Loss { Gold, Production, Population, Walls, Nothing }

	internal static Loss ChooseLoss(City city) {
		if (city.SizeLevel() == 1 && city.ActiveBuildings().Any(b => b.bombardDefense > 0))
			return Fortification(city) == null ? Loss.Nothing : Loss.Walls;
		if (city.shieldsStored <= 10) {
			if (city.residents.Count(r => IsCompatriot(city, r)) > 1) return Loss.Population;
			if (city.owner.gold > 0) return Loss.Gold;
		}
		return Loss.Production;
	}

	private static bool IsCompatriot(City city, CityResident resident) =>
		resident.nationality == null || resident.nationality == city.owner.civilization;

	private static CityBuilding Fortification(City city) => city.constructed_buildings
		.Where(cb => cb.building.bombardDefense > 0 && city.IsBuildingActive(cb.building))
		.MaxBy(cb => cb.building.bombardDefense);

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
				CityResident[] compatriots = city.residents.Where(r => IsCompatriot(city, r)).ToArray();
				city.RemoveCitizen(compatriots[GameData.rng.Next(compatriots.Length)]);
				break;
			case Loss.Walls:
				CityBuilding walls = Fortification(city);
				lost = walls.building.name;
				city.RemoveBuilding(walls);
				break;
		}
		if (city.owner.isHuman && loss != Loss.Nothing) {
			new MsgCityRansacked(city.owner.id, city, BarbarianTribes.Name(EngineStorage.gameData, unit.barbarianTribe), gold) { loss = loss, lost = lost }.send();
		}
	}
}
