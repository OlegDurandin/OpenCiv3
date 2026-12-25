using C7GameData;
using Godot;
using System;
using static Localization;

// The map stays visible while selecting a landing. The markers follow the
// wrapped tile positions. Spread them out at low zoom to keep them tappable.
public partial class TouchFleetLanding : Control {
	private readonly MapView map;
	private readonly Tile origin;
	private readonly Tile[] beaches;
	private readonly Button[] markers;
	private readonly Button confirm;
	private readonly Label hint;
	private readonly PanelContainer bar;
	private int selected = -1;
	private Vector2 center, cell, viewportSize;
	private UnitButtons orders;

	public override void _Ready() {
		orders = map.game.GetNode<UnitButtons>("CanvasLayer/Control/UnitButtons");
		orders.SetTargeting(true);
	}

	public override void _ExitTree() {
		if (IsInstanceValid(orders) && orders.IsInsideTree()) orders.SetTargeting(false);
	}

	internal TouchFleetLanding(MapView map, Tile origin, Tile[] beaches, int count, Action back, Action<Tile> land) {
		this.map = map;
		this.origin = origin;
		this.beaches = beaches;
		Name = "LandingPicker";
		MouseFilter = MouseFilterEnum.Stop;
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		markers = new Button[beaches.Length];
		for (int i = 0; i < beaches.Length; i++) {
			int index = i;
			var marker = new Button {
				Text = (i + 1).ToString(), Size = new Vector2(46, 46), FocusMode = FocusModeEnum.None,
				ToggleMode = true
			};
			marker.AddThemeStyleboxOverride("normal", Style("fff1cd", 23));
			marker.AddThemeStyleboxOverride("hover", Style("ffda84", 23));
			marker.AddThemeStyleboxOverride("pressed", Style("73dec5", 23));
			marker.AddThemeStyleboxOverride("hover_pressed", marker.GetThemeStylebox("pressed"));
			foreach (string color in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color" })
				marker.AddThemeColorOverride(color, new Color("30270d"));
			marker.Pressed += () => Select(index);
			AddChild(marker);
			markers[i] = marker;
		}

		bar = new PanelContainer();
		var background = Style("fff1cd", 6);
		background.SetContentMarginAll(6);
		bar.AddThemeStyleboxOverride("panel", background);
		AddChild(bar);
		var controls = new HBoxContainer();
		controls.AddThemeConstantOverride("separation", 8);
		bar.AddChild(controls);
		Button Command(string text, string fill, Action action) {
			var button = new Button { Text = text, CustomMinimumSize = new Vector2(116, 50), FocusMode = FocusModeEnum.None };
			button.AddThemeStyleboxOverride("normal", Style(fill, 4));
			button.AddThemeStyleboxOverride("hover", Style(fill, 4));
			button.AddThemeStyleboxOverride("pressed", Style("393324", 4));
			button.AddThemeStyleboxOverride("disabled", Style("ded2ae", 4));
			foreach (string color in new[] { "font_color", "font_hover_color", "font_pressed_color" })
				button.AddThemeColorOverride(color, new Color("fff7de"));
			button.AddThemeColorOverride("font_disabled_color", new Color("665738"));
			button.Pressed += action;
			controls.AddChild(button);
			return button;
		}
		Command(Tr("Back"), "80502d", back);
		void Arrow(string text, int step) {
			if (beaches.Length < 2) return;
			var arrow = Command(text, "5b5035", () => Select(selected < 0
				? (step > 0 ? 0 : beaches.Length - 1)
				: (selected + step + beaches.Length) % beaches.Length));
			arrow.CustomMinimumSize = new(50, 50);
		}
		Arrow("◀", -1);
		hint = new Label {
			CustomMinimumSize = new Vector2(312, 50), HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center, ClipText = true
		};
		hint.AddThemeColorOverride("font_color", new Color("352712"));
		controls.AddChild(hint);
		Arrow("▶", 1);
		confirm = Command(TrFormat("Land ({0})", count), "285e4c", () => {
			if (selected < 0 || !map.game.CanInspectMap) return;
			confirm.Disabled = true;
			land(beaches[selected]);
		});
		if (beaches.Length == 1) Select(0);
		else {
			hint.Text = Tr("Tap a numbered landing site");
			confirm.Disabled = true;
		}
	}

	private static StyleBoxFlat Style(string color, int radius) {
		var style = new StyleBoxFlat { BgColor = new Color(color), BorderColor = new Color("70552d"),
			ShadowSize = 3, ShadowColor = new Color("00000080") };
		style.SetBorderWidthAll(2);
		style.SetCornerRadiusAll(radius);
		return style;
	}

	private int shoreFinger = -1;
	private Vector2 shoreDown;

	public override void _GuiInput(InputEvent input) {
		if (input is InputEventScreenDrag drag && drag.Index == shoreFinger && drag.Position.DistanceTo(shoreDown) > 12)
			shoreFinger = -1;
		if (input is not InputEventScreenTouch touch) return;
		AcceptEvent();
		if (touch.Pressed && !touch.Canceled) {
			shoreFinger = touch.Index;
			shoreDown = touch.Position;
			return;
		}
		if (touch.Index != shoreFinger) return;
		shoreFinger = -1;
		if (touch.Canceled || shoreDown.DistanceTo(touch.Position) > 12 || !map.game.CanInspectMap) return;
		var tile = map.tileOnScreenAt(C7Engine.EngineStorage.gameData.map, touch.Position);
		int index = Array.IndexOf(beaches, tile);
		if (index >= 0) Select(index);
	}

	private void Select(int index) {
		selected = index;
		for (int i = 0; i < markers.Length; i++) markers[i].SetPressedNoSignal(i == index);
		var tile = beaches[index];
		string terrain = tile.cityAtTile?.name ?? TrName(tile.overlayTerrainType.DisplayName);
		hint.Text = $"{index + 1}/{beaches.Length}  {terrain}  ({tile.XCoordinate}, {tile.YCoordinate})";
		confirm.Disabled = false;
		QueueRedraw();
	}

	public override void _Process(double delta) {
		var position = map.screenLocationOfTileAbsolute(origin);
		if (position == center && cell == map.scaledCellSize && Size == viewportSize && bar.Size == bar.GetCombinedMinimumSize()) return;
		viewportSize = Size;
		center = position;
		cell = map.scaledCellSize;
		var spacing = cell.Max(new Vector2(54, 28));
		for (int i = 0; i < markers.Length; i++) {
			var (dx, dy) = origin.DirectionTo(beaches[i]).ToCoordDiff();
			var topLeft = center + new Vector2(dx, dy) * spacing - markers[i].Size / 2;
			markers[i].Position = topLeft.Round().Clamp(Vector2.Zero, Size - markers[i].Size);
		}
		bar.ResetSize();
		bar.Position = new Vector2((Size.X - bar.Size.X) / 2, center.Y > Size.Y * 0.6f ? 18 : Size.Y - bar.Size.Y - 24);
		QueueRedraw();
	}

	public override void _Draw() {
		for (int i = 0; i < markers.Length; i++) {
			var (dx, dy) = origin.DirectionTo(beaches[i]).ToCoordDiff();
			var point = center + new Vector2(dx, dy) * cell;
			var x = new Vector2(cell.X, 0);
			var y = new Vector2(0, cell.Y);
			Vector2[] diamond = [point - x, point - y, point + x, point + y, point - x];
			DrawPolyline(diamond, new Color("241902"), 4, true);
			DrawPolyline(diamond, new Color(selected == i ? "61ffd2" : "ffe79f"), 2, true);
			DrawLine(point, markers[i].GetRect().GetCenter(), new Color("ffedbc"), 2);
		}
	}
}
