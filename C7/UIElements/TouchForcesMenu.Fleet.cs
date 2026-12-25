using C7Engine;
using C7GameData;
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static Localization;
using static TouchFleet;

public partial class TouchForcesMenu {
	internal static void OpenFleet(Game game, TouchRoster.Filter filter, int offset, Tile tile = null) {
		if (!TouchUI.Enabled || !game.CanInspectMap) return;
		var menu = new TouchForcesMenu(game, filter, offset);
		if (tile == null) menu.Fleets();
		else menu.Manifest(tile, 0);
	}

	private void Fleets(int offset = 0) {
		rows.Clear();
		foreach (var fleet in owner.units.Where(u => Ship(owner, u)).GroupBy(u => u.location)
				.OrderByDescending(g => g.Any(Transport)).ThenBy(g => Where(g.First()))) {
			var ships = fleet.ToArray();
			var first = ships.FirstOrDefault(Transport) ?? ships[0];
			string summary = FleetSummary(ships);
			rows.Add(new(Where(first) + "   ›\n" + summary, () => Manifest(fleet.Key, Offset), Unit: first));
		}
		Page(Tr("Convoys") + "   ·   " + rows.Count, roster, offset: offset);
	}

	private static string FleetSummary(MapUnit[] ships) {
		int capacity = ships.Where(Transport).Sum(s => s.Capacity());
		int free = ships.Where(Transport).Sum(s => s.FreeCapacity());
		return TrFormat("Ships: {0} · Troops: {1}/{2}", ships.Length, capacity - free, capacity);
	}

	private void Manifest(Tile tile, int offset, MapUnit focus = null) {
		game.CenterTouchFleet(tile);
		var ships = Ships(owner, tile);
		if (ships.Length == 0) { roster(); return; }
		var visible = focus == null ? ships : [focus];
		var seats = visible.Where(Transport).SelectMany(s => Cargo(s).Select(u => new Seat(u, tile, s))).ToArray();
		string ShipName(MapUnit ship) => $"#{Array.IndexOf(ships, ship) + 1}  {ship.GetDisplayName()}";
		void Return() => Manifest(tile, offset, focus);
		rows.Clear();
		int free = visible.Where(Transport).Sum(s => s.FreeCapacity());
		if (free > 0 && (focus == null || tile.IsLand())) {
			rows.Add(new(TrFormat("Embark · {0} free places", free) + "   ›",
				() => Embark(tile, focus, ShipName, Return), Heading: true));
		}
		if (seats.Length > 0) {
			rows.Add(new(TrFormat("Disembark · {0} aboard", seats.Length) + "   ›",
				() => Disembark(tile, seats, ShipName, Return), Heading: true));
		}
		foreach (var ship in visible) {
			var aboard = Cargo(ship).ToArray();
			string status = ship.IsBusy() || ship.IsOnSentry ? StandingOrder(ship).status :
				TrFormat("Moves {0}/{1}", ship.movementPoints.getMixedNumber(), ship.MaxMovementPoints());
			string cargo = ship.CanTransport() ? $"   ·   {aboard.Length}/{ship.Capacity()}" : "";
			string hp = TrFormat("HP {0}/{1}", ship.hitPointsRemaining, ship.maxHitPoints);
			rows.Add(new(ShipName(ship) + cargo + "   ›\n" + status + "   ·   " + hp, () => {
				if (focus == null && Transport(ship)) Manifest(tile, offset, ship);
				else Locate(ship, tile);
			}, Unit: ship));
			foreach (var unit in aboard)
				rows.Add(new("↳  " + Detail(unit), Unit: unit));
		}
		string titleText = focus == null ? FleetSummary(ships) : ShipName(focus);
		Page(Where(ships[0]) + "\n" + titleText, () => {
			if (focus == null) Fleets(offset);
			else Manifest(tile, offset);
		}, Tr("On map"), () => Locate(focus ?? ships[0], tile));
	}

	private void Embark(Tile tile, MapUnit focus, Func<MapUnit, string> shipName, Action back) {
		var units = Candidates(owner, tile).Where(u => focus == null || u.GetTransportsToBoard(tile).Contains(focus)).ToArray();
		var selected = new HashSet<MapUnit>();
		void Show(int scroll) {
			var plan = Allocate(owner, tile, units.Where(selected.Contains), focus);
			var assigned = plan.ToDictionary(s => s.Unit, s => s.Ship);
			rows.Clear();
			foreach (var unit in units) {
				bool marked = assigned.TryGetValue(unit, out var ship);
				string label = (marked ? "✓  " : "○  ") + Detail(unit);
				if (marked) label += "\n→  " + shipName(ship);
				rows.Add(new(label, () => {
					if (!selected.Remove(unit)) {
						selected.Add(unit);
						if (Allocate(owner, tile, units.Where(selected.Contains), focus).Length != selected.Count) {
							selected.Remove(unit);
							title.Text = Tr("No suitable berth. Deselect another unit.");
							return;
						}
					}
					Show(Offset);
				}, marked, Unit: unit));
			}
			if (units.Length == 0) rows.Add(new(Tr("No available passengers here.")));
			Page(TrFormat("Embark · Selected: {0}/{1}", plan.Length, units.Length), back, Tr("Review"), plan.Length == 0 ? null : () => {
				int saved = Offset;
				rows.Clear();
				foreach (var seat in plan) rows.Add(new(Detail(seat.Unit) + "\n→  " + shipName(seat.Ship), Unit: seat.Unit));
				string titleText = TrFormat("Embark: {0}", plan.Length);
				if (tile.IsLand() && !tile.unitsOnTile.Any(u => u.owner == owner && !u.IsLoaded() && u.CanDefendOnLand() && !assigned.ContainsKey(u)))
					titleText += "\n" + Tr("This city will have no defenders.");
				var player = owner;
				int start = turn;
				Page(titleText, () => Show(saved), Tr("Load"), () => Transfer(tile, plan.Length,
					data => Board(data, player, start, tile, plan, focus)));
			}, selected.Count == 0 ? Tr("Fill ships") : Tr("Clear selection"), units.Length == 0 ? null : () => {
				if (selected.Count > 0) selected.Clear();
				else selected.UnionWith(Allocate(owner, tile, units, focus).Select(s => s.Unit));
				Show(Offset);
			}, scroll);
		}
		Show(0);
	}

	private void Disembark(Tile tile, Seat[] seats, Func<MapUnit, string> shipName, Action back) {
		var selected = new HashSet<Seat>();
		bool atSea = tile.IsWater();
		var eligible = seats.Where(s => Aboard(owner, tile, s)
			&& (!atSea || Beaches(tile, [s]).Length > 0)).ToHashSet();
		void Show(int scroll) {
			rows.Clear();
			foreach (var seat in seats) {
				bool marked = selected.Contains(seat);
				string note = eligible.Contains(seat) ? "" : "   ·   " +
					(!seat.Unit.movementPoints.canMove ? Tr("No moves left") : Tr("No safe landing"));
				rows.Add(new((marked ? "✓  " : "○  ") + Detail(seat.Unit) + "\n" + shipName(seat.Ship) + note,
					!eligible.Contains(seat) ? null : () => {
						if (!selected.Add(seat)) selected.Remove(seat);
						Show(Offset);
					}, marked, Unit: seat.Unit));
			}
			var group = seats.Where(selected.Contains).ToArray();
			Tile[] targets = atSea ? Beaches(tile, group) : [tile];
			string text = TrFormat("Disembark · Selected: {0}/{1}", group.Length, seats.Length);
			if (group.Length > 0 && targets.Length == 0) text += "\n" + Tr("No shared landing site. Select fewer units.");
			Page(text, back, atSea ? Tr("Choose shore") : Tr("Review"), group.Length == 0 || targets.Length == 0 ? null : () => {
				int saved = Offset;
				var player = owner;
				int start = turn;
				if (atSea) {
					ShowLanding(tile, targets, group.Length, () => Show(saved), beach =>
						Transfer(beach, group.Length, data => Land(data, player, start, tile, group, beach)));
					return;
				}
				rows.Clear();
				foreach (var s in group) rows.Add(new(Detail(s.Unit), Unit: s.Unit));
				Page(TrFormat("Disembark in {0}", tile.cityAtTile.name), () => Show(saved), Tr("Unload"),
					() => Transfer(tile, group.Length, data => Task.FromResult(Unload(data, player, start, tile, group))));
			}, selected.Count == eligible.Count ? Tr("Clear selection") : Tr("Select all"), eligible.Count == 0 ? null : () => {
				if (selected.Count == eligible.Count) selected.Clear();
				else selected.UnionWith(eligible);
				Show(Offset);
			}, scroll);
		}
		Show(0);
	}

	private TouchFleetLanding landing;

	private void ShowLanding(Tile tile, Tile[] targets, int count, Action back, Action<Tile> land) {
		fixedActions.Hide();
		landing = new TouchFleetLanding(game.TouchMap, tile, targets, count, () => {
			landing.QueueFree();
			landing = null;
			fixedActions.Show();
			back();
		}, land);
		fixedActions.AddSibling(landing);
	}

	public override void _Input(InputEvent input) {
		if (landing == null) base._Input(input);
		else if (input is InputEventKey { Pressed: true, Keycode: Key.Escape }) {
			GetViewport().SetInputAsHandled();
			CloseAndDelete();
		}
	}

	public override void _ExitTree() {
		if (IsInstanceValid(landing)) landing.QueueFree();
	}

	private void Transfer(Tile location, int count, Func<GameData, Task<int>> execute) {
		CloseAndDelete();
		var id = owner.id;
		string message = Tr("Passengers moved: {0}/{1}");
		new ActionToEngineMsg(async () => {
			int moved = await execute(EngineStorage.gameData);
			new MsgShowTemporaryPopup(id, string.Format(message, moved, count), location).send();
		}).send();
	}
}
