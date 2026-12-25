using System;
using System.Collections.Generic;
using C7Engine;
using C7GameData;
using Godot;

// Camera and selection shortcuts above the lower-right status panel.
public partial class MapNavigation : Control {
	private readonly MapView map;
	private Game Game => map.game;
	private City city;
	private readonly List<Button> cityButtons = [];
	private readonly List<Button> stackButtons = [];
	private Button centerUnit;

	public MapNavigation(MapView map) {
		this.map = map;
		Name = "MapNavigation";
		Position = new Vector2(51, -24);
		Size = new Vector2(220, 28);
		MouseFilter = MouseFilterEnum.Ignore;
	}

	public override void _Ready() {
		cityButtons.Add(Add(0, "Previous city", () => VisitCity(-1), -1));
		cityButtons.Add(Add(21, "Open city screen", () => VisitCity(0), icon: DrawCity));
		cityButtons.Add(Add(49, "Next city", () => VisitCity(1), 1));

		stackButtons.Add(Add(78, "Previous unit on this tile", () => CycleUnit(-1, true),
			icon: (b, c) => DrawStack(b, c, -1)));
		stackButtons.Add(Add(107, "Next unit on this tile", () => CycleUnit(1, true),
			icon: (b, c) => DrawStack(b, c, 1)));

		var previousUnit = Add(143, "Previous available unit", () => CycleUnit(-1, false), -1);
		centerUnit = Add(164, "Center on active unit", map.OnCenterCameraOnUnit, icon: DrawSwords);
		Add(192, "Next available unit", () => CycleUnit(1, false), 1);
		if (TouchUI.Enabled) {
			// Give each arrow its own full hit area and clear the end-turn button.
			const int side = 44;
			Size = new Vector2(GetChildCount() * side + 16, side);
			Position = new Vector2(280 - Size.X, -56);
			int x = 0;
			foreach (Button button in GetChildren()) {
				if (button == stackButtons[0] || button == previousUnit) x += 8;
				button.Position = new Vector2(x, 0);
				button.Size = new Vector2(side, side);
				x += side;
			}
		}
	}

	public override void _Process(double delta) {
		var player = Game.controller;
		if (player == null || Game.unitSelector == null) return;
		bool hasUnit = MapUnit.IsMapUnitValid(Game.CurrentlySelectedUnit);
		bool stack = false;
		if (hasUnit) {
			foreach (var other in Game.CurrentlySelectedUnit.location.unitsOnTile) {
				if (other != Game.CurrentlySelectedUnit && CanSelect(other)) {
					stack = true;
					break;
				}
			}
		}
		foreach (var button in cityButtons) button.Disabled = player.cities.Count == 0;
		foreach (var button in stackButtons) button.Disabled = !stack;
		centerUnit.Disabled = !hasUnit;
	}

	private void VisitCity(int direction) {
		var cities = Game.controller.cities;
		if (cities.Count == 0) return;
		int index = cities.IndexOf(city ?? map.lastInspectedCity);
		if (index < 0 && MapUnit.IsMapUnitValid(Game.CurrentlySelectedUnit)) {
			index = cities.IndexOf(Game.CurrentlySelectedUnit.location.cityAtTile);
		}
		if (index < 0) index = direction < 0 ? cities.Count - 1 : 0;
		else index = Mathf.PosMod(index + direction, cities.Count);
		city = cities[index];
		map.centerCameraOnTile(city.location);
		if (direction == 0) {
			Game.ShowCityScreenForCity(EngineStorage.gameData, city);
			city = null;
		}
	}

	// Cycling must never cancel an order or wake a sentry.
	private bool CanSelect(MapUnit unit) => unit.owner == Game.controller && unit.CanBeActive()
		&& !unit.IsOnSentry && !unit.IsLoaded();

	private void CycleUnit(int direction, bool onTile) {
		var current = Game.CurrentlySelectedUnit;
		if (onTile && !MapUnit.IsMapUnitValid(current)) return;
		var units = onTile ? current.location.unitsOnTile : Game.controller.units;
		int index = units.IndexOf(current);
		if (index < 0 && direction < 0) index = 0;
		for (int step = 1; step <= units.Count; step++) {
			var next = units[Mathf.PosMod(index + direction * step, units.Count)];
			if (!CanSelect(next)) continue;
			Game.SelectUnit(next);
			map.OnCenterCameraOnUnit();
			city = null;
			return;
		}
	}

	private Button Add(int x, string tooltip, Action action, int arrow = 0, Action<Button, Color> icon = null) {
		var button = new Button {
			Position = new Vector2(x, 0), Size = new Vector2(arrow == 0 ? 28 : 21, 28),
			TooltipText = Tr(tooltip), FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand,
		};
		foreach (string state in new[] { "normal", "hover", "pressed", "disabled" })
			button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
		button.Pressed += () => {
			if (Game.CurrentState == Game.GameState.PlayerTurn && !Game.HasVisibleModal() && Game.gotoInfo == null && Game.bombardInfo == null)
				action();
		};
		button.Draw += () => {
			if (TouchUI.Enabled)
				button.DrawSetTransform(new Vector2(arrow == 0 ? 4 : 9, 4), 0, Vector2.One * 1.28f);
			var light = new Color("fff3bf");
			var shadow = new Color("655234");
			var fill = new Color(button.IsHovered() && !button.Disabled ? "ffdf89" : "d8c386");
			var ink = new Color(button.Disabled ? "948461" : "493c23");
			if (button.ButtonPressed) (light, shadow) = (shadow, light);
			if (arrow != 0) {
				Vector2 tip = new(10 + 7 * arrow, 14), top = new(10 - 5 * arrow, 2), bottom = new(top.X, 26);
				button.DrawColoredPolygon([top, tip, bottom], fill);
				button.DrawLine(top, bottom, shadow, 2);
				button.DrawLine(top, tip, light, 3, true);
				button.DrawLine(bottom, tip, shadow, 3, true);
				button.DrawColoredPolygon([top + new Vector2(0, 7), tip - new Vector2(5 * arrow, 0), bottom - new Vector2(0, 7)], ink);
			} else {
				button.DrawRect(new Rect2(1, 1, 26, 26), fill);
				button.DrawPolyline([new(1, 26), new(1, 1), new(26, 1)], light, 2);
				button.DrawPolyline([new(1, 27), new(27, 27), new(27, 1)], shadow, 2);
				button.DrawRect(new Rect2(3, 3, 22, 22), shadow, false);
				icon(button, ink);
			}
		};
		AddChild(button);
		return button;
	}

	private static void DrawCity(Button b, Color c) {
		b.DrawRect(new Rect2(6, 12, 16, 9), c);
		for (int x = 6; x <= 20; x += 7) b.DrawRect(new Rect2(x, 8, 3, 5), c);
		b.DrawRect(new Rect2(12, 16, 4, 5), new Color("e6d69d"));
	}

	private static void DrawStack(Button b, Color c, int order) {
		b.DrawRect(new Rect2(11, 11, 11, 11), c, order < 0, order < 0 ? -1 : 2);
		b.DrawRect(new Rect2(6, 6, 11, 11), new Color("e6d69d"));
		b.DrawRect(new Rect2(6, 6, 11, 11), c, order > 0, order > 0 ? -1 : 2);
	}

	private static void DrawSwords(Button b, Color c) {
		for (int x = 0; x <= 6; x += 6) {
			b.DrawLine(new Vector2(6 + x, 20), new Vector2(16 + x, 8), c, 2, true);
			b.DrawLine(new Vector2(6 + x, 14), new Vector2(11 + x, 18), c, 2, true);
			b.DrawColoredPolygon([new(12 + x, 10), new(17 + x, 6), new(15 + x, 12)], c);
		}
	}
}
