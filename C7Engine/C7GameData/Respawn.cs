using System.Linq;
using C7Engine;
using Serilog;

namespace C7GameData;

// Civ3's "Respawn AI players" option: "computer-controlled civilizations that
// are eliminated early in the game are 'reborn'" (the manual). Firaxis's
// rules, as Mike Breitkreutz gave them
// (https://forums.civfanatics.com/threads/51338/, post 12):
//
// - a civilization is reborn once, and never a human one;
// - on an unclaimed, unoccupied square that allows cities, on the continent
//   where it was destroyed, with no other civilization's territory or units
//   within five squares;
// - it loses all its units, embassies and colonies, and gets a city, three
//   defensive units, an offensive unit, a settler and a worker (the start
//   units), the difficulty level's extra units, and ten times the starting
//   treasury; its culture, wars and advances are unchanged.
//
// There's no rebirth when no square fits, and none under regicide,
// mass regicide or elimination, where losing the kings or a city is meant
// to be the end.
public static class Respawn {
	private static readonly ILogger log = Log.ForContext(typeof(Respawn));

	// How far from the new city other civilizations must be.
	public const int ClearRadius = 5;

	public const int DefensiveUnits = 3;
	public const int OffensiveUnits = 1;
	public const int TreasuryMultiplier = 10;

	public static bool CanRespawn(GameData gameData, Player player) {
		return gameData.victoryConditions is { RespawnAI: true, Regicide: false, MassRegicide: false, CityElimination: false }
			&& !player.isHuman && !player.isBarbarians && !player.defeated && !player.hasRespawned;
	}

	// Brings back `player`, about to be destroyed near `where`. Returns
	// whether it was reborn.
	public static bool TryRespawn(GameData gameData, Player player, Tile where) {
		if (!CanRespawn(gameData, player) || where == null || where == Tile.NONE) {
			return false;
		}
		Tile site = FindSite(gameData, player, where);
		if (site == null) {
			log.Information($"{player} has nowhere to be reborn near {where}");
			return false;
		}

		player.hasRespawned = true;
		Colonies.RemoveAllOf(gameData, player);
		Installations.RemoveAllOf(gameData, player);
		City city = CityInteractions.BuildCity(site, player, player.GetNextCityName());

		// The old units are gone. The new city keeps the civilization in
		// the game while they go.
		foreach (MapUnit unit in player.units.ToList()) {
			gameData.RemoveUnit(unit);
		}

		Player.SpawnBest(gameData, city, u => u.defense, DefensiveUnits);
		Player.SpawnBest(gameData, city, u => u.attack, OffensiveUnits);
		AddUnit(gameData, city, gameData.rules.StartUnitType1);
		AddUnit(gameData, city, gameData.rules.StartUnitType2);
		Player.SpawnBonusUnits(gameData, city);

		player.gold += gameData.rules.StartingTreasury * TreasuryMultiplier;
		player.tileKnowledge.RecomputeActiveTiles();

		log.Information($"{player} is reborn at {site}");
		new MsgCivilizationReborn(EngineStorage.uiControllerID, player.civilization, site).send();
		return true;
	}

	private static void AddUnit(GameData gameData, City city, string type) {
		UnitPrototype proto = gameData.unitPrototypes.Find(u => u.name == type);
		if (proto != null) {
			city.AddUnit(proto, gameData);
		}
	}

	// The nearest square on the same continent as `where` that a rebirth
	// can use.
	public static Tile FindSite(GameData gameData, Player player, Tile where) {
		if (!where.IsLand()) {
			return null;
		}
		return gameData.map.tiles
			.Where(t => t.continent == where.continent && Fits(t, player))
			.OrderBy(t => t.DistanceTo(where))
			.FirstOrDefault(t => Clear(t, player));
	}

	private static bool Fits(Tile tile, Player player) {
		return tile.IsLand() && tile.IsAllowCities() && tile.cityAtTile == null
			&& tile.OwningPlayer() == null
			&& !tile.unitsOnTile.Any(u => u.owner != player);
	}

	// No other civilization's territory or units around.
	private static bool Clear(Tile tile, Player player) {
		foreach (Tile t in tile.GetTilesWithinRankDistance(ClearRadius)) {
			if (t == null || t == Tile.NONE) {
				continue;
			}
			Player owner = t.OwningPlayer();
			if (owner != null && owner != player) {
				return false;
			}
			if (t.unitsOnTile.Any(u => u.owner != player)) {
				return false;
			}
		}
		return true;
	}
}
