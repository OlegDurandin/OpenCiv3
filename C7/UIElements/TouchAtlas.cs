using C7GameData;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Keep the interface's camera history out of the simulation and save format.
internal sealed class TouchAtlas {
	internal record Entry(int Turn, string Message, Tile Tile);
	internal record Front(Tile Tile, Player Enemy, int Count);
	internal readonly List<Entry> Events = [];
	internal readonly List<Tile> Pins = [];
	internal Tile Previous;
	internal int Tab;
	private string file;

	internal void Record(int turn, string message, Tile tile) {
		if (!Tile.IsTileValid(tile) || string.IsNullOrWhiteSpace(message)) return;
		var entry = new Entry(turn, message, tile);
		if (Events.Count > 0 && Events[0] == entry) return;
		Events.Insert(0, entry);
		if (Events.Count > 64) Events.RemoveAt(64);
	}

	internal void Load(string campaign, GameMap map, Player owner) {
		file = Path.Combine(campaign, "ipad-pins.txt");
		Pins.Clear();
		try {
			if (!File.Exists(file)) return;
			foreach (var line in File.ReadLines(file).Take(64)) {
				var xy = line.Split(',');
				if (xy.Length != 2 || !int.TryParse(xy[0], out int x) || !int.TryParse(xy[1], out int y)
						|| x < 0 || y < 0 || x >= map.numTilesWide || y >= map.numTilesTall || !map.isTileAt(x, y)) continue;
				var tile = map.tileAt(x, y);
				if (Tile.IsTileValid(tile) && owner.HasExploredTile(tile) && !Pins.Contains(tile)) Pins.Add(tile);
			}
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			// A missing or unreadable sidecar must never prevent loading a save.
		}
	}

	internal bool Toggle(Tile tile, Player owner) {
		if (!Tile.IsTileValid(tile) || !owner.HasExploredTile(tile)) return false;
		if (!Pins.Remove(tile)) {
			if (Pins.Count >= 64) return false;
			Pins.Insert(0, tile);
		}
		try {
			if (file == null) return false;
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			File.WriteAllLines(file + ".tmp", Pins.Select(t => $"{t.XCoordinate},{t.YCoordinate}"));
			File.Move(file + ".tmp", file, true);
			return true;
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			return false;
		}
	}

	// Merge adjacent stacks belonging to the same enemy, including across
	// the map seam. Jump to the largest visible stack in each cluster.
	internal static IEnumerable<Front> Fronts(Player owner) {
		var stacks = new Dictionary<(Player, Tile), int>();
		foreach (var tile in owner.tileKnowledge.activeTiles) {
			if (!Tile.IsTileValid(tile) || !owner.HasExploredTile(tile) || tile.unitsOnTile.Count == 0) continue;
			foreach (var unit in tile.UnitsVisibleTo(owner)) {
				if (unit.owner == owner || owner.IsAtPeaceWith(unit.owner) || unit.IsLoaded()) continue;
				var key = (unit.owner, tile);
				stacks[key] = stacks.GetValueOrDefault(key) + 1;
			}
		}
		var queue = new Queue<Tile>();
		foreach (var key in stacks.Keys.ToArray()) {
			if (!stacks.Remove(key, out int total)) continue;
			var (enemy, focus) = key;
			int largest = total;
			queue.Enqueue(focus);
			while (queue.TryDequeue(out var tile)) {
				foreach (var neighbor in tile.neighbors.Values) {
					if (!stacks.Remove((enemy, neighbor), out int size)) continue;
					total += size;
					if (size > largest) {
						focus = neighbor;
						largest = size;
					}
					queue.Enqueue(neighbor);
				}
			}
			yield return new(focus, enemy, total);
		}
	}
}
