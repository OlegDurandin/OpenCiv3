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

	private void AtlasPages(TouchAtlas atlas) {
		var map = game.TouchMap;
		var center = map.tileOnScreenAt(EngineStorage.gameData.map, map.getVisibleAreaSize() / 2);
		bool known = Tile.IsTileValid(center) && owner.HasExploredTile(center);
		var fronts = TouchAtlas.Fronts(owner).OrderByDescending(f => f.Count).ToArray();
		var tabs = NewBar(0);
		Button pins = null, enemies = null, events = null;
		pins = Command(tabs, "", () => ShowPage(0));
		enemies = Command(tabs, $"{Tr("Fronts")} · {fronts.Length}", () => ShowPage(1));
		events = Command(tabs, $"{Tr("Events")} · {atlas.Events.Count}", () => ShowPage(2));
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
			foreach (var button in new[] { pins, enemies, events }) {
				button.AddThemeColorOverride("font_color", new Color(index++ == tab ? "075fa1" : "594a34"));
			}
			rows.Clear();
			string heading;
			switch (tab) {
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
