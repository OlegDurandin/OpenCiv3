using System.Collections.Generic;
using System.Linq;
using C7Engine;
using Serilog;
using static C7GameData.Tile.TileOverlays;

namespace C7GameData;

// Civ3's victory point scoring, a game mode of Conquests ("Victory Point
// Scoring" at game setup, a scenario property in the editor). Points are
// scored, as the editor's "Victory Point Limits" page sets them (see
// Rules), for:
// - completing a great wonder: so much per tenth of its shields;
// - defeating an opposing unit in battle, barbarians too: so much per tenth
//   of its shields;
// - gaining an advance by research, trade or a goody hut: so much per unit
//   of its cost;
// - capturing an enemy city: so much per citizen;
// - holding a victory location: so much each turn one of your units able to
//   defend stands on it when the turn ends (manual: "To control a victory,
//   one of your military units must occupy the square at the end of all
//   players' turns").
// Whoever reaches the scenario's limit wins at once (Mesopotamia "ends when
// a side amasses 5,500 Victory Points"), and when the game ends otherwise,
// at the time limit or with the last wonder, the most points win: "At the
// end of a game using the victory points game mode, the player with the
// most points wins" (the editor's help). A coalition's points are summed.
//
// In a random game each civilization's starting square is a victory location
// (manual p. 177); a scenario places its own.
// ScenarioFlags handles the separate reward for delivering a flag.
public static class VictoryPoints {
	private static readonly ILogger log = Log.ForContext(typeof(VictoryPoints));

	public static bool On(GameData gameData) {
		return gameData?.victoryConditions?.VictoryLocations == true;
	}

	public static void OnWonderBuilt(GameData gameData, Player builder, Building wonder) {
		if (On(gameData)) {
			Award(gameData, builder, gameData.rules.WonderVictoryPoints * wonder.shieldCost / 10, $"building {wonder.name}");
		}
	}

	public static void OnUnitDefeated(GameData gameData, Player victor, MapUnit defeated) {
		if (On(gameData) && victor != defeated.owner) {
			Award(gameData, victor, gameData.rules.UnitKillVictoryPoints * defeated.unitType.shieldCost / 10, $"defeating {defeated}");
		}
	}

	public static void OnAdvance(GameData gameData, Player player, Tech tech) {
		if (On(gameData)) {
			Award(gameData, player, gameData.rules.AdvanceVictoryPoints * tech.Cost, $"learning {tech.Name}");
		}
	}

	public static void OnCityCaptured(GameData gameData, Player conqueror, City city) {
		if (On(gameData)) {
			Award(gameData, conqueror, gameData.rules.CityConquestVictoryPoints * city.residents.Count, $"capturing {city.name}");
		}
	}

	public static IEnumerable<Tile> Locations(GameData gameData) {
		return gameData.map.tiles.Where(IsLocation);
	}

	public static bool IsLocation(Tile tile) {
		return tile.overlays.GetImprovements().Any(i => i.key == VICTORY_LOCATION);
	}

	// Whose unit able to defend holds the victory location, if anyone's.
	public static Player Holder(Tile location) {
		return location.unitsOnTile.FirstOrDefault(u => !u.owner.isBarbarians && !u.IsLoaded() && u.CanDefendOnLand())?.owner;
	}

	// At the end of the turn, the victory locations held score.
	public static void DoTurn(GameData gameData) {
		if (!On(gameData)) {
			return;
		}
		foreach (Tile location in Locations(gameData)) {
			if (Holder(location) is Player holder) {
				Award(gameData, holder, gameData.rules.VictoryLocationPoints, $"holding the victory location at {location}");
			}
		}
	}

	// The points of a civilization's side: its own, or its coalition's.
	public static int OfSide(GameData gameData, Player player) {
		return Coalition.Members(gameData, player).Sum(p => p.victoryPoints);
	}

	internal static void Award(GameData gameData, Player player, int points, string reason) {
		if (player == null || player.isBarbarians || points <= 0) {
			return;
		}
		player.victoryPoints += points;
		log.Information("{Player} scores {Points} victory points for {Reason}, now {Total}", player, points, reason, player.victoryPoints);

		// Reaching the limit wins at once.
		if (gameData.victories.Any(v => v is VictoryPointsVictory) && OfSide(gameData, player) >= gameData.rules.VictoryPointLimit) {
			TurnHandling.CheckVictory(gameData);
		}
	}
}
