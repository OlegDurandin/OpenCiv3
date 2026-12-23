using System.Linq;
using C7Engine;
using Serilog;

namespace C7GameData;

// Civ3's colonies and joining a city.
//
// Colonies (the manual, "Build Colony"; Civilopedia GCON_Colony and
// TFRM_Build_Colony): a worker can found one on a square with a trade
// resource, a strategic resource or a luxury, outside our territory; the
// worker is used up. Any city connected to the colony by road gets the
// resource. Once our borders reach the colony it is no longer needed and
// goes away. The terrain must allow colonies (the editor's "Allows
// Colonies": all land in Conquests but marsh and volcanoes).
//
// Ours: only on squares outside everyone's territory, so a colony also goes
// when another civ's borders reach it (the resource is theirs then); it goes
// when its owner is destroyed; it can be pillaged, by its owner or an enemy.
//
// Joining a city (the manual, "Founding and Adding to Cities"; the editor's
// "Join City"): a unit with the order, in one of our cities, is absorbed and
// adds its population cost to the city, a worker one citizen and a settler
// two. Ours: the city must have room for them (aqueduct, hospital), and they
// keep the unit's nationality, so a captured worker joins as a foreigner.
public static class Colonies {
	private static readonly ILogger log = Log.ForContext(typeof(Colonies));

	public static bool CanBuildColony(MapUnit unit) {
		if (!unit.unitType.actions.Contains(UnitAction.BuildColony) || !unit.movementPoints.canMove) {
			return false;
		}
		return CanHaveColony(unit.owner, unit.location);
	}

	public static bool CanHaveColony(Player player, Tile tile) {
		if (tile == null || tile == Tile.NONE || !tile.IsLand() || tile.cityAtTile != null) {
			return false;
		}
		if (!tile.overlayTerrainType.allowColonies || tile.OwningPlayer() != null) {
			return false;
		}
		if (tile.overlays.ImprovementAtLayer(TerrainImprovement.Layer.Holdings) != null) {
			return false;
		}
		Resource resource = tile.Resource;
		return resource != null && resource != Resource.NONE
			&& resource.Category is ResourceCategory.LUXURY or ResourceCategory.STRATEGIC
			&& player.KnowsAboutResource(resource);
	}

	public static bool BuildColony(MapUnit unit) {
		if (!CanBuildColony(unit)) {
			return false;
		}
		GameData gameData = EngineStorage.gameData;
		Tile tile = unit.location;
		TerrainImprovement colony = gameData.terrainImprovements.FirstOrDefault(i => i.key == Tile.TileOverlays.COLONY);
		if (colony == null) {
			return false;
		}
		tile.overlays.Add(colony);
		tile.colonyOwner = unit.owner.id;
		log.Information($"{unit} founds a colony at {tile}");
		unit.RemoveFromPlay();
		Changed(gameData, tile);
		return true;
	}

	// Colonies go away inside anyone's borders, and with their owner.
	public static void DoTurn(GameData gameData) {
		foreach (Tile tile in gameData.map.tiles.Where(t => t.HasColony)) {
			Player owner = gameData.players.FirstOrDefault(p => p.id == tile.colonyOwner);
			if (tile.OwningPlayer() != null || owner == null || owner.defeated) {
				log.Information($"The colony at {tile} is no longer needed");
				Remove(gameData, tile);
			}
		}
	}

	// A destroyed or reborn civilization loses its colonies.
	public static void RemoveAllOf(GameData gameData, Player player) {
		foreach (Tile tile in gameData.map.tiles.Where(t => t.HasColony && t.colonyOwner == player.id)) {
			Remove(gameData, tile);
		}
	}

	public static void Remove(GameData gameData, Tile tile) {
		TerrainImprovement colony = gameData.terrainImprovements.FirstOrDefault(i => i.key == Tile.TileOverlays.COLONY);
		if (colony != null) {
			tile.overlays.Remove(colony);
		}
		tile.colonyOwner = null;
		Changed(gameData, tile);
	}

	private static void Changed(GameData gameData, Tile tile) {
		gameData.InvalidateCachedTradeNetwork();
		foreach (Player player in gameData.players.Where(p => p.tileKnowledge.activeTiles.Contains(tile))) {
			player.tileKnowledge.TileSeen(tile);
		}
	}

	public static bool CanJoinCity(MapUnit unit) {
		if (!unit.unitType.actions.Contains(UnitAction.JoinCity) || unit.unitType.populationCost <= 0) {
			return false;
		}
		City city = unit.location?.cityAtTile;
		if (city == null || city.owner != unit.owner || !unit.movementPoints.canMove) {
			return false;
		}
		return city.CanGrowPopulationBy(unit.unitType.populationCost, EngineStorage.gameData);
	}

	public static bool JoinCity(MapUnit unit) {
		if (!CanJoinCity(unit)) {
			return false;
		}
		GameData gameData = EngineStorage.gameData;
		City city = unit.location.cityAtTile;
		Civilization nationality = unit.nationality ?? unit.owner.civilization;
		for (int i = 0; i < unit.unitType.populationCost; i++) {
			city.AddDefaultCitizen(gameData, nationality);
		}
		log.Information($"{unit} joins {city.name}, now size {city.residents.Count}");
		unit.RemoveFromPlay();
		city.RecalculateCitizenMoods(gameData);
		return true;
	}
}
