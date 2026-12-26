using C7GameData;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Keep the interface's camera history out of the simulation and save format.
internal sealed class TouchAtlas {
	internal record Entry(int Turn, string Message, Tile Tile);
	internal record Front(Tile Tile, Player Enemy, int Count);
	internal record Threat(City City, Tile Tile, Player Enemy, int Distance, int Count, int Defenders);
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

	// Use the same visibility rules as the Pencil. Don't query a concealed
	// flag via diplomacy, list passengers, or count a whole foreign garrison.
	private static IEnumerable<MapUnit> Enemies(Player owner) {
		foreach (var tile in owner.tileKnowledge.activeTiles) {
			if (!Tile.IsTileValid(tile) || tile.unitsOnTile.Count == 0 || !tile.unitsOnTile.Any(u => u.owner != owner)) continue;
			foreach (var unit in TouchIntel.Visible(owner, tile)) {
				if (unit.owner != owner && unit.NationalityVisibleTo(owner) && PlayerRelationship.AtWar(owner, unit.owner))
					yield return unit;
			}
		}
	}

	internal record Reserve(MapUnit Unit, Tile Origin, UnitPrototype Type, int Health, City City);

	internal static IEnumerable<MapUnit> Guards(Player owner, Tile tile) =>
		tile.unitsOnTile.Where(u => TouchRoster.Listed(owner, u) && !u.IsLoaded() && u.CanDefendOnLand());

	// Only one ordinary move. Don't pull troops from another town or
	// cancel an existing assignment to reinforce this one.
	private static bool CanRelieve(Player owner, City city, MapUnit unit) =>
		city.owner == owner && city.location.cityAtTile == city && !unit.location.HasCity()
		&& unit.location.neighbors.ContainsValue(city.location)
		&& C7Engine.Pathing.GroupMove.Eligible(unit) && !unit.unitType.isWorker
		&& unit.CanEnterPeacefully(city.location, out var intent) && intent == MapUnit.Intent.MoveFreely;

	internal static Reserve[] Reserves(Player owner, City city) =>
		city.location.neighbors.Values.Where(Tile.IsTileValid).Distinct()
			.SelectMany(tile => Guards(owner, tile)).Where(u => CanRelieve(owner, city, u))
			.OrderByDescending(u => u.DefensiveValue(MapUnit.NONE))
			.Select(u => new Reserve(u, u.location, u.unitType, u.CombatHitPoints(), city)).ToArray();

	internal static async System.Threading.Tasks.Task<bool> SendReserve(GameData data, Player owner, int turn, Reserve order) {
		var u = order.Unit;
		if (data.turn != turn || !owner.units.Contains(u) || !owner.cities.Contains(order.City)
				|| u.location != order.Origin || u.unitType != order.Type || u.CombatHitPoints() != order.Health
				|| !Guards(owner, order.Origin).Contains(u) || !CanRelieve(owner, order.City, u)) return false;
		await u.Move(order.Origin.DirectionTo(order.City.location));
		return u.location == order.City.location && owner.units.Contains(u);
	}

	// Proximity, not a path or a promise of an attack this turn. Scan around
	// visible threats only, regardless of the total number of friendly cities.
	internal static Threat[] Threats(Player owner) {
		if (owner.cities.Count == 0) return [];
		var result = new Dictionary<City, Threat>();
		foreach (var stack in Enemies(owner).Where(u => !u.IsAirUnit() &&
				((u.IsLandUnit() && u.CanAttack()) || (u.unitType.bombard > 0 && u.unitType.bombardRange > 0)))
				.GroupBy(u => u.location)) {
			var tile = stack.Key;
			foreach (var location in tile.GetTilesWithinTileSquare(2).Distinct()) {
				if (!Tile.IsTileValid(location) || location.cityAtTile is not City city || city.owner != owner) continue;
				int distance = tile.DistanceTo(location);
				if (distance is < 1 or > 2) continue;
				foreach (var unit in stack) {
					if (!(unit.IsLandUnit() && unit.CanAttack()) && unit.unitType.bombardRange < distance) continue;
					if (!result.TryGetValue(city, out var risk)) {
						int guards = Guards(owner, location).Count();
						risk = new(city, tile, unit.owner, distance, 0, guards);
					}
					if (distance < risk.Distance) risk = risk with { Tile = tile, Enemy = unit.owner, Distance = distance };
					result[city] = risk with { Count = risk.Count + 1 };
				}
			}
		}
		return result.Values.OrderBy(r => r.Defenders != 0).ThenBy(r => r.Distance)
			.ThenByDescending(r => r.Count).ThenBy(r => r.City.name).ToArray();
	}

	// Merge adjacent stacks belonging to the same enemy, including across
	// the map seam. Jump to the largest visible stack in each cluster.
	internal static IEnumerable<Front> Fronts(Player owner) {
		var stacks = new Dictionary<(Player, Tile), int>();
		foreach (var unit in Enemies(owner)) {
			var key = (unit.owner, unit.location);
			stacks[key] = stacks.GetValueOrDefault(key) + 1;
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
