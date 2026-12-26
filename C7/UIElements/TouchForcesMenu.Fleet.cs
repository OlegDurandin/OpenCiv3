using C7Engine;
using C7Engine.Pathing;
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

	// The unit panel acts on one ship, even when several share the port.
	internal static bool ChoosePassengers(Game game, MapUnit ship) {
		if (!TouchUI.Enabled || !Transport(ship) || !ship.CanUnloadHere()) return false;
		var tile = ship.location;
		var seats = Cargo(ship).Select(u => new Seat(u, tile, ship)).ToArray();
		if (seats.Length < 2 || !CanLeave(game.controller, tile, seats)) return false;
		var menu = new TouchForcesMenu(game, TouchRoster.Filter.Fleet, 0);
		menu.Disembark(tile, seats, s => s.GetDisplayName(), menu.CloseAndDelete);
		return true;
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
		foreach (var route in ships.Where(s => s.path?.GroupId != null && s.path.PathLength() > 0)
				.GroupBy(s => s.path.GroupId.Value)) {
			var members = route.ToArray();
			if (focus != null && !members.Contains(focus)) continue;
			var destination = members[0].path.destination;
			string stop = TrFormat("Cancel group route ({0})", members.Length);
			rows.Add(new($"{stop}  ·  {destination.XCoordinate}, {destination.YCoordinate}   ›", () => {
				var player = owner;
				int start = turn;
				var id = route.Key;
				rows.Clear();
				foreach (var member in members) rows.Add(new(Detail(member), Unit: member));
				Page(stop, Return, Tr("Cancel route"), () => Submit(tile, Tr("Orders cancelled"),
					data => Stop(data, player, start, tile, id, members)));
			}, Heading: true));
		}
		var wave = visible.Concat(seats.Select(s => s.Unit)).ToArray();
		if (TouchBattle.Targets(owner, tile, wave).Any())
			rows.Add(new(Tr("Battle orders") + "   ›", () => Battles(tile, wave, Return), Heading: true));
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
			string cargo = ship.CanTransport() ? $"   ·   {ship.Capacity() - ship.FreeCapacity()}/{ship.Capacity()}" : "";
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
		}, Tr("Plot course"), ships.Any(GroupMove.Eligible) ? () => Sail(tile, ships, focus, Return) : null,
			Tr("On map"), () => Locate(focus ?? ships[0], tile));
	}

	private void Sail(Tile tile, MapUnit[] ships, MapUnit focus, Action back) {
		var ready = ships.Where(GroupMove.Eligible).ToArray();
		var selected = focus == null ? ready.ToHashSet() : ready.Where(s => s == focus).ToHashSet();
		void Show(int scroll) {
			rows.Clear();
			void Preset(string label, MapUnit[] subset) {
				if (subset.Length == 0 || subset.Length == ready.Length) return;
				rows.Add(new($"{label} · {subset.Length}", () => {
					selected = subset.ToHashSet();
					Show(Offset);
				}, selected.SetEquals(subset)));
			}
			Preset(Tr("Loaded transports"), ready.Where(s => Transport(s) && Cargo(s).Any()).ToArray());
			Preset(Tr("Escorts"), ready.Where(s => !Transport(s) && s.IsCombatUnit()).ToArray());
			int presetCount = rows.Count;
			foreach (var ship in ships) {
				bool available = GroupMove.Eligible(ship);
				bool marked = selected.Contains(ship);
				string status = available ? TrFormat("Moves {0}/{1}", ship.movementPoints.getMixedNumber(), ship.MaxMovementPoints())
					: ship.IsBusy() || ship.IsOnSentry ? StandingOrder(ship).status : Tr("No moves left");
				string role = Transport(ship) ? TrFormat("Aboard: {0}/{1}", ship.Capacity() - ship.FreeCapacity(), ship.Capacity())
					: TrFormat("Defense: {0}", ship.unitType.defense);
				string mark = !available ? "–" : marked ? "✓" : "○";
				rows.Add(new($"{mark}  #{rows.Count - presetCount + 1}  {Detail(ship)}\n{role}   ·   {status}", available ? () => {
					if (!selected.Add(ship)) selected.Remove(ship);
					Show(Offset);
				} : null, marked, Unit: ship));
			}
			var members = ships.Where(selected.Contains).ToArray();
			string text = FleetSummary(members);
			if (members.Length > 0)
				text += "\n" + TrFormat("Convoy speed: {0}", members.Min(u => u.MaxMovementPoints()));
			Page(text, back, Tr("Plot course"), members.Length == 0 ? null : () => {
				if (!ReadyToSail(EngineStorage.gameData, owner, turn, tile, members)) {
					back();
					return;
				}
				CloseAndDelete();
				game.CenterTouchFleet(tile);
				if (members.Length > 1) game.BeginGroupMove(members);
				else {
					game.SelectUnit(members[0]);
					game.StartTouchMove(members[0]);
				}
			}, selected.Count == ready.Length ? Tr("Clear selection") : Tr("Select all"), () => {
				if (selected.Count == ready.Length) selected.Clear();
				else selected.UnionWith(ready);
				Show(Offset);
			}, scroll);
		}
		Show(0);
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
				if (unit.IsArmy()) label += "  ·  " + TrFormat("Berths: {0}", unit.TransportSlots());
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
					data => Board(data, player, start, tile, plan, focus), back));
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
					() => Transfer(tile, group.Length, data => Task.FromResult(Unload(data, player, start, tile, group)), back));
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

	private void Transfer(Tile location, int count, Func<GameData, Task<int>> execute, Action refresh = null) {
		if (refresh == null) CloseAndDelete();
		else {
			// A second tap must not dispatch the same passengers again.
			next.Disabled = true;
			proceed = null;
			previous = CloseAndDelete;
		}
		var id = owner.id;
		string message = Tr("Passengers moved: {0}/{1}");
		new ActionToEngineMsg(async () => {
			int moved = await execute(EngineStorage.gameData);
			string result = string.Format(message, moved, count);
			if (refresh == null) new MsgShowTemporaryPopup(id, result, location).send();
			else Callable.From(() => {
				if (!IsInstanceValid(this) || !IsInsideTree() || fixedActions.IsQueuedForDeletion()) return;
				if (!game.CanInspectMap || game.controller != owner || turn != EngineStorage.gameData.turn) {
					CloseAndDelete();
					return;
				}
				refresh();
				title.Text = result + "   ·   " + title.Text;
			}).CallDeferred();
		}).send();
	}
}
