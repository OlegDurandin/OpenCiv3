using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using static C7Engine.Translation;

namespace C7GameData;

// Pollution from cities. What Civ3 does:
//
// - A city pollutes when it is very big or has polluting buildings, not
//   because of the shields it makes (manual p.88; players: "Raw production
//   (shields) doesn't affect pollution", CivFanatics thread 55200).
// - Each citizen above the second size limit (12; the editor's Maximum Level
//   2 City Size) adds a point; each building adds the points the editor gives
//   it (Factory 2, Iron Works 4, Research Lab 1...) (CivFanatics 55200,
//   alt.games.civ3 "Civ 3 Pollution Reduction", conquests.biq).
// - Mass Transit leaves one point of the citizens' part and a Recycling Center
//   one point of the buildings' part, so a city with both shows two triangles
//   at most (CivFanatics 30007 and 55200; the editor's help says Mass Transit
//   eliminates the citizens' part, players see one left).
// - Each point is a 1% chance a turn that a square around the city becomes
//   polluted (manual p.88: the triangles are that chance; players: 1% each).
// - The pollution of all cities warms the world, see GlobalWarming.
//
// Ours: a city celebrating We Love the King Day pollutes half as much (the
// Civilopedia only says less), and only land squares are polluted.
public static class CityPollution {
	public const int PercentPerPoint = 1;

	public static int PopulationPoints(City city, Rules rules, IEnumerable<Building> buildings) {
		int over = city.residents.Count - rules.MaximumLevel2CitySize;
		if (over <= 0) {
			return 0;
		}
		return buildings.Any(b => b.removesPopulationPollution) ? 1 : over;
	}

	public static int BuildingPoints(IEnumerable<Building> buildings) {
		int points = buildings.Sum(b => Math.Max(0, b.pollution));
		return buildings.Any(b => b.reducesBuildingPollution) ? Math.Min(points, 1) : points;
	}

	// The city's pollution triangles.
	public static int Points(City city, Rules rules) {
		return Points(city, rules, city.ActiveBuildings());
	}

	// The city's pollution triangles if it had these buildings.
	public static int Points(City city, Rules rules, IEnumerable<Building> buildings) {
		List<Building> list = buildings.ToList();
		int points = PopulationPoints(city, rules, list) + BuildingPoints(list);
		return city.celebratingWeLoveTheKingDay ? points / 2 : points;
	}

	// Compare the actual inventories, including displaced power plants,
	// recycling, population limits and the current celebration.
	internal static int PointsSavedBy(City city, Building project) =>
		Points(city, city.owner.rules) - Points(city, city.owner.rules, city.ActiveBuildings(additional: project));

	// The chance in percent that the city pollutes a square this turn.
	public static int Chance(City city, Rules rules) {
		return Math.Min(100, Points(city, rules) * PercentPerPoint);
	}

	// The pollution of all the cities in the world.
	public static int WorldPoints(GameData gameData) {
		return gameData.players.SelectMany(p => p.cities).Sum(c => Points(c, gameData.rules));
	}

	public static void DoTurn(GameData gameData, Random random) {
		foreach (City city in gameData.players.SelectMany(p => p.cities).ToList()) {
			int chance = Chance(city, gameData.rules);
			if (chance <= 0 || random.Next(100) >= chance) {
				continue;
			}
			List<Tile> candidates = city.location.GetTilesWithinRankDistance(gameData.rules.MaxRankOfWorkableTiles)
				.Where(t => Tile.IsTileValid(t) && t.CanReceivePollution())
				.ToList();
			if (candidates.Count == 0) {
				continue;
			}
			Tile tile = candidates[random.Next(candidates.Count)];
			tile.Pollute();
			if (city.owner.isHuman) {
				new MsgShowTemporaryPopup(city.owner.id, TrFormat("Pollution has appeared near {0}!", city.name), tile).send();
			}
		}
	}
}
