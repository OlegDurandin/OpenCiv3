using System.Collections.Generic;
using System.Linq;
using C7GameData.Save;

namespace C7GameData;

public enum ReplayKind { CityFounded, CityTaken, CityDestroyed, WonderBuilt, CivilizationDestroyed, Borders, GoldenAge }

public class ReplayEvent {
	public int Turn { get; set; }
	public ReplayKind Kind { get; set; }
	public int X { get; set; }
	public int Y { get; set; }
	// The city, or the wonder built. For Borders the squares that changed
	// hands, see Replay.BorderEvent.
	public string Name { get; set; }
	// The founder, the new owner, the builder or the nation destroyed.
	public ID Player { get; set; }
}

// The world of the replay after some of its events.
public class ReplayWorld {
	public readonly Dictionary<(int X, int Y), ID> Cities = [];
	public readonly Dictionary<(int X, int Y), ID> Borders = [];

	public ReplayWorld() { }

	public ReplayWorld(IEnumerable<ReplayEvent> events, int turn) {
		foreach (ReplayEvent e in events.Where(e => e.Turn <= turn)) Apply(e);
	}

	public void Apply(ReplayEvent e) {
		switch (e.Kind) {
			case ReplayKind.CityFounded:
			case ReplayKind.CityTaken:
				Cities[(e.X, e.Y)] = e.Player;
				break;
			case ReplayKind.CityDestroyed:
				Cities.Remove((e.X, e.Y));
				break;
			case ReplayKind.Borders:
				foreach (var square in Replay.SquaresOf(e)) {
					if (e.Player == Replay.Nobody) {
						Borders.Remove(square);
					} else {
						Borders[square] = e.Player;
					}
				}
				break;
		}
	}
}

// What a finished game's replay shows, like Civ3's: the events that changed
// the world and the squares that changed hands, in order.
public static class Replay {
	internal static void Record(GameData gameData, ReplayKind kind, Player player, Tile where, string name) {
		gameData.replay.Add(new ReplayEvent {
			Turn = gameData.turn, Kind = kind, Player = player.id, Name = name,
			X = where?.XCoordinate ?? 0, Y = where?.YCoordinate ?? 0,
		});
	}

	// Games started before we kept a record know when
	// the cities and wonders that still stand were built, so add those.
	public static List<ReplayEvent> Events(GameData gameData) {
		List<ReplayEvent> events = [.. gameData.replay];
		var known = new ReplayWorld(events, int.MaxValue).Cities;
		var wonders = events.Where(e => e.Kind == ReplayKind.WonderBuilt).Select(e => e.Name).ToHashSet();
		Dictionary<int, int> turnOfYear = [];
		for (int turn = 0; turn <= gameData.turn; turn++) {
			turnOfYear.TryAdd(gameData.timeOptions.GetRawNumber(turn), turn);
		}

		foreach (City city in gameData.cities) {
			Tile tile = city.location;
			int turn = city.foundedTurn ?? 0;
			if (!known.ContainsKey((tile.XCoordinate, tile.YCoordinate))) {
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

	// Owns the squares that no longer belong to anyone.
	public static readonly ID Nobody = ID.None("nobody");

	// Kept as "x,y x,y": a list of objects would dwarf the rest of the save.
	internal static ReplayEvent BorderEvent(int turn, ID player, IEnumerable<(int x, int y)> squares) => new() {
		Turn = turn, Kind = ReplayKind.Borders, Player = player,
		Name = string.Join(' ', squares.Select(s => $"{s.x},{s.y}")),
	};

	internal static IEnumerable<(int, int)> SquaresOf(ReplayEvent e) =>
		(e.Name ?? "").Split(' ', System.StringSplitOptions.RemoveEmptyEntries).Select(square => {
			int comma = square.IndexOf(',');
			return (int.Parse(square[..comma]), int.Parse(square[(comma + 1)..]));
		});

	// Called once a turn, when everyone has moved.
	internal static void RecordBorders(GameData gameData) {
		if (gameData.gameOver) return;
		var before = gameData.replayBorders ??= new ReplayWorld(gameData.replay, int.MaxValue).Borders;
		Dictionary<ID, List<(int, int)>> changes = [];
		foreach (Tile tile in gameData.map.tiles) {
			var square = (tile.XCoordinate, tile.YCoordinate);
			ID now = tile.OwningPlayer()?.id;
			if (now == before.GetValueOrDefault(square)) continue;
			if (now == null) {
				before.Remove(square);
			} else {
				before[square] = now;
			}
			ID key = now ?? Nobody;
			if (!changes.TryGetValue(key, out var squares)) changes[key] = squares = [];
			squares.Add(square);
		}
		foreach (var (player, squares) in changes) {
			gameData.replay.Add(BorderEvent(gameData.turn, player, squares));
		}
	}
}
