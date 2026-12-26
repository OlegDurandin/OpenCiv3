using System.Collections.Generic;
using System.Linq;
using C7GameData.Save;

namespace C7GameData;

public enum ReplayKind { CityFounded, CityTaken, CityDestroyed, WonderBuilt, CivilizationDestroyed }

public class ReplayEvent {
	public int Turn { get; set; }
	public ReplayKind Kind { get; set; }
	public int X { get; set; }
	public int Y { get; set; }
	// The city, or the wonder built.
	public string Name { get; set; }
	// The founder, the new owner, the builder or the nation destroyed.
	public ID Player { get; set; }
}

// What a finished game's replay shows: the events that changed the world, in
// order. Civ3's own replay also redraws the borders of every turn; ours marks
// only the cities.
public static class Replay {
	internal static void Record(GameData gameData, ReplayKind kind, Player player, Tile where, string name) {
		gameData.replay.Add(new ReplayEvent {
			Turn = gameData.turn, Kind = kind, Player = player.id, Name = name,
			X = where?.XCoordinate ?? 0, Y = where?.YCoordinate ?? 0,
		});
	}

	// Games imported from Civ3 or started before we kept a record know when
	// the cities and wonders that still stand were built, so add those.
	public static List<ReplayEvent> Events(GameData gameData) {
		List<ReplayEvent> events = [.. gameData.replay];
		var founded = events.Where(e => e.Kind == ReplayKind.CityFounded).Select(e => (e.X, e.Y, e.Turn)).ToHashSet();
		var wonders = events.Where(e => e.Kind == ReplayKind.WonderBuilt).Select(e => e.Name).ToHashSet();
		Dictionary<int, int> turnOfYear = [];
		for (int turn = 0; turn <= gameData.turn; turn++) {
			turnOfYear.TryAdd(gameData.timeOptions.GetRawNumber(turn), turn);
		}

		foreach (City city in gameData.cities) {
			Tile tile = city.location;
			int turn = city.foundedTurn ?? 0;
			if (!founded.Contains((tile.XCoordinate, tile.YCoordinate, turn))) {
				events.Add(new ReplayEvent {
					Turn = turn, Kind = ReplayKind.CityFounded, Player = city.owner.id, Name = city.name,
					X = tile.XCoordinate, Y = tile.YCoordinate,
				});
			}
			foreach (CityBuilding wonder in city.constructed_buildings.Where(b => b.building.IsGreatWonder())) {
				if (!wonders.Contains(wonder.building.name) && turnOfYear.TryGetValue(wonder.year, out int built)) {
					events.Add(new ReplayEvent {
						Turn = built, Kind = ReplayKind.WonderBuilt, Player = (wonder.builtByPlayer ?? city.owner).id,
						Name = wonder.building.name, X = tile.XCoordinate, Y = tile.YCoordinate,
					});
				}
			}
		}
		// OrderBy keeps the order within a turn.
		return events.OrderBy(e => e.Turn).ToList();
	}

	// The owner of each city square after the events of a turn.
	public static Dictionary<(int X, int Y), ID> CitiesAfter(IEnumerable<ReplayEvent> events, int turn) {
		Dictionary<(int X, int Y), ID> cities = [];
		foreach (ReplayEvent e in events.Where(e => e.Turn <= turn)) {
			if (e.Kind is ReplayKind.CityFounded or ReplayKind.CityTaken) {
				cities[(e.X, e.Y)] = e.Player;
			} else if (e.Kind == ReplayKind.CityDestroyed) {
				cities.Remove((e.X, e.Y));
			}
		}
		return cities;
	}
}
