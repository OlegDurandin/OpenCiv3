using C7Engine;
using C7GameData;
using Godot;
using System.Linq;
using static Localization;

public partial class TouchForcesMenu {
	internal static void OpenAtlas(Game game) {
		if (!TouchUI.Enabled || !game.CanInspectMap || game.Atlas == null) return;
		var menu = new TouchForcesMenu(game, TouchRoster.Filter.All, 0);
		menu.AtlasPages(game.Atlas);
	}

	internal static void OpenDefense(Game game, City city, bool fromAtlas = false) {
		if (!TouchUI.Enabled || !game.CanInspectMap || city?.owner != game.controller
				|| city.location.cityAtTile != city) return;
		var menu = new TouchForcesMenu(game, TouchRoster.Filter.All, 0);
		menu.Defense(city, () => {
			menu.CloseAndDelete();
			if (fromAtlas) OpenAtlas(game);
			else if (city.location.cityAtTile == city && city.owner == game.controller) {
				var units = city.location.unitsOnTile.Where(u => TouchRoster.Listed(game.controller, u) && !u.IsLoaded()).ToList();
				if (units.Count > 0) new TouchUnitMenu(game, city.location, units).Open(new Vector2(16, 100));
			}
		});
	}

	private void Defense(City city, System.Action back, int offset = 0) {
		rows.Clear();
		var tile = city.location;
		var guards = TouchAtlas.Guards(owner, tile).ToArray();
		var available = guards.Select(u => TouchSquad.Plan(owner, u, UnitAction.Fortify)).Where(o => o != null).ToArray();
		var reserves = TouchAtlas.Reserves(owner, city);
		string heading = city.name + "   ·   " + Tr("City defense");
		string summary = guards.Length == 0 ? Tr("No defenders") : TrFormat("Defenders: {0}", guards.Length);
		void Return() => Defense(city, back, offset);
		if (available.Length > 0) rows.Add(new(TrFormat("Fortify defenders ({0})", available.Length) + "   ›",
			() => ChooseUnits(city.name + "   ·   " + Tr("Fortify"), available, Return), Heading: true));
		foreach (var guard in guards) {
			string status = guard.IsBusy() || guard.IsOnSentry ? StandingOrder(guard).status
				: guard.movementPoints.canMove ? Tr("Ready") : Tr("No moves left");
			rows.Add(new(Detail(guard) + "\n" + status, Unit: guard));
		}
		rows.Add(new(TrFormat("Nearby reserves: {0}", reserves.Length)));
		foreach (var order in reserves) {
			var unit = order.Unit;
			var defender = unit.Combatant(MapUnit.NONE, CombatRole.Defense);
			string detail = Detail(unit) + "\n" + TrFormat("Defense: {0}", defender.unitType.defense) + "   →   " + city.name;
			rows.Add(new(detail, () => {
				int saved = Offset;
				rows.Clear();
				rows.Add(new(detail, Unit: unit));
				rows.Add(new(Tr("Moving may draw zone of control fire.")));
				Page(heading + "\n" + summary, () => Defense(city, back, saved), Tr("Send help"), () => {
					var player = owner;
					int start = turn;
					string success = TrFormat("Reinforcements arrived in {0}.", city.name);
					string failed = Tr("Reinforcements did not arrive.");
					CloseAndDelete();
					new ActionToEngineMsg(async () => {
						bool arrived = await TouchAtlas.SendReserve(EngineStorage.gameData, player, start, order);
						new MsgShowTemporaryPopup(player.id, arrived ? success : failed, tile).send();
					}).send();
				});
			}, Unit: unit));
		}
		Page(heading + "\n" + summary, back, offset: offset);
	}

	private void AtlasPages(TouchAtlas atlas) {
		var map = game.TouchMap;
		var center = map.tileOnScreenAt(EngineStorage.gameData.map, map.getVisibleAreaSize() / 2);
		bool known = Tile.IsTileValid(center) && owner.HasExploredTile(center);
		var fronts = TouchAtlas.Fronts(owner).OrderByDescending(f => f.Count).ToArray();
		var threats = TouchAtlas.Threats(owner);
		var tabs = NewBar(0);
		Button pins = null, enemies = null, events = null, alerts = null;
		pins = Command(tabs, "", () => ShowPage(0));
		enemies = Command(tabs, $"{Tr("Fronts")} · {fronts.Length}", () => ShowPage(1));
		events = Command(tabs, $"{Tr("Events")} · {atlas.Events.Count}", () => ShowPage(2));
		alerts = Command(tabs, TrFormat("Threats · {0}", threats.Length), () => ShowPage(3));
		backButton.Disabled = !Tile.IsTileValid(atlas.Previous);

		string Place(Tile tile) {
			if (!owner.HasExploredTile(tile)) return $"({tile.XCoordinate}, {tile.YCoordinate})";
			string name = owner.tileKnowledge.isActiveTile(tile) && tile.HasCity()
				? tile.cityAtTile.name : TrName(tile.overlayTerrainType.DisplayName);
			return $"{name} ({tile.XCoordinate}, {tile.YCoordinate})";
		}
		void Jump(Tile tile) {
			if (!game.CanInspectMap || !Tile.IsTileValid(tile)) return;
			CloseAndDelete();
			if (known && center != tile) atlas.Previous = center;
			map.centerCameraOnTile(tile);
		}
		void Toggle(Tile tile) {
			if (!game.CanInspectMap) return;
			bool saved = atlas.Toggle(tile, owner);
			ShowPage(0);
			if (!saved) title.Text = Tr("Bookmarks could not be saved.");
		}
		void ShowPage(int tab, bool removing = false) {
			atlas.Tab = tab;
			pins.Text = $"{Tr("Bookmarks")} · {atlas.Pins.Count}";
			int index = 0;
			foreach (var button in new[] { pins, enemies, events, alerts }) {
				button.AddThemeColorOverride("font_color", new Color(index++ == tab ? "075fa1" : "594a34"));
			}
			rows.Clear();
			string heading;
			switch (tab) {
				case 3:
					heading = Tr("Visible enemies within two tiles");
					foreach (var risk in threats) {
						var city = risk.City;
						string guards = risk.Defenders == 0 ? Tr("No defenders") : TrFormat("Defenders: {0}", risk.Defenders);
						rows.Add(new($"{city.name}   ·   {guards}   ›\n{Tr("Garrison")}", () => {
							if (city.owner != owner || city.location.cityAtTile != city) return;
							var units = city.location.unitsOnTile.Where(u => u.owner == owner && !u.IsLoaded() && u.hitPointsRemaining > 0).ToList();
							Jump(city.location);
							if (units.Count > 0) new TouchUnitMenu(game, city.location, units)
								.Open(new Vector2(16, GetViewportRect().Size.Y));
						}, Heading: true));
						rows.Add(new(Tr("City defense") + "   ›", () => {
							if (city.owner != owner || city.location.cityAtTile != city) return;
							Jump(city.location);
							OpenDefense(game, city, fromAtlas: true);
						}));
						string closest = TrFormat("Nearest: {0} · Distance: {1}", TrName(risk.Enemy.civilization.name), risk.Distance);
						rows.Add(new($"{TrFormat("Enemies nearby: {0}", risk.Count)}   ›\n{closest}", () => Jump(risk.Tile)));
					}
					if (rows.Count == 0) rows.Add(new(Tr("No visible threats near your cities.")));
					break;
				case 1:
					heading = Tr("Visible enemy forces");
					foreach (var front in fronts) {
						var tile = front.Tile;
						string name = TrName(front.Enemy.civilization.name);
						rows.Add(new($"{name}   ·   {TrFormat("Units: {0}", front.Count)}\n{Place(tile)}   ›", () => Jump(tile)));
					}
					if (rows.Count == 0) rows.Add(new(Tr("No enemy units in sight.")));
					break;
				case 2:
					heading = Tr("Recent messages · tap to locate");
					foreach (var entry in atlas.Events) {
						string text = entry.Message.ReplaceLineEndings(" ");
						rows.Add(new($"{TrFormat("Turn {0}", entry.Turn)}   ·   {Place(entry.Tile)}   ›\n{text}", () => Jump(entry.Tile)));
					}
					if (rows.Count == 0) rows.Add(new(Tr("No messages yet.")));
					break;
				default:
					heading = removing ? Tr("Tap a bookmark to remove it")
						: known ? TrFormat("Map center · {0}", Place(center)) : Tr("Center on explored land to bookmark it.");
					foreach (var tile in atlas.Pins) {
						rows.Add(removing ? new("−   " + Place(tile), () => Toggle(tile))
							: new(Place(tile) + "   ›", () => Jump(tile), center == tile));
					}
					if (rows.Count == 0) rows.Add(new(Tr("Bookmark the center to return here later.")));
					break;
			}
			bool canAdd = known && !atlas.Pins.Contains(center) && atlas.Pins.Count < 64;
			Page(heading, () => Jump(atlas.Previous),
				removing ? Tr("Done") : Tr("Pin center"), removing ? () => ShowPage(0) : canAdd ? () => Toggle(center) : null,
				Tr("Remove"), !removing && tab == 0 && atlas.Pins.Count > 0 ? () => ShowPage(0, true) : null);
		}
		ShowPage(atlas.Tab);
	}
}
