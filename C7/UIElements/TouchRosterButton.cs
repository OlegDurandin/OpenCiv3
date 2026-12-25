using C7Engine;
using C7GameData;
using Godot;
using System;
using System.Linq;
using static Localization;
using Filter = TouchRoster.Filter;

public partial class TouchRosterButton : Button {
	private readonly Game game;
	private double refreshIn;
	private (int ready, int total) counts = (-1, -1);

	public TouchRosterButton(Game game) {
		this.game = game;
		Name = "UnitRoster";
		FocusMode = FocusModeEnum.None;
		Size = new Vector2(220, 48);
		AddThemeFontSizeOverride("font_size", 16);
		foreach (string state in new[] { "normal", "hover", "pressed" }) {
			var style = new StyleBoxFlat {
				BgColor = new Color(state == "pressed" ? "a7d4cb" : "ffefc2"),
				BorderColor = new Color("856741")
			};
			style.SetCornerRadiusAll(6);
			style.SetBorderWidthAll(2);
			AddThemeStyleboxOverride(state, style);
			AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color", new Color("443319"));
		}
		Pressed += () => {
			if (!GetTree().HasGroup("touch_order_menu")) TouchRosterMenu.ShowRoster(game);
		};
	}

	public override void _Process(double delta) {
		var player = game.controller;
		Visible = player != null && game.TouchMapIdle;
		if (!Visible) {
			refreshIn = 0;
			return;
		}
		Position = new Vector2(36, GetViewportRect().Size.Y - 206);
		refreshIn -= delta;
		if (refreshIn > 0) return;
		refreshIn = 0.4;
		int ready = 0, total = 0;
		foreach (var unit in player.units) {
			if (!TouchRoster.Listed(player, unit)) continue;
			total++;
			if (TouchRoster.Ready(unit)) ready++;
		}
		if (counts == (ready, total)) return;
		counts = (ready, total);
		Text = TrFormat("Units · {0}/{1} ready", ready, total);
		Disabled = total == 0;
	}
}

public partial class TouchRosterMenu : RightClickMenu {
	private const int RowHeight = 62;
	private const int RowWidth = 415;
	private readonly ScrollContainer scroll;
	private readonly Control body = new() { MouseFilter = MouseFilterEnum.Pass };
	private readonly MapUnit[] units;
	private MapUnit[] shown;
	private Filter active;
	private Action refreshRows;

	internal static void ShowRoster(Game game, Filter filter = Filter.All, int offset = 0) {
		if (!game.CanInspectMap) return;
		var player = game.controller;
		var units = player.units.Where(u => TouchRoster.Listed(player, u)).OrderByDescending(TouchRoster.Ready).ToArray();
		if (units.Length == 0) return;
		if (!units.Any(u => TouchRoster.Matches(u, filter))) filter = Filter.All;
		var menu = new TouchRosterMenu(game, units, filter);
		menu.Open(new Vector2(16, game.GetViewport().GetVisibleRect().Size.Y));
		if (offset > 0) menu.scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, offset);
	}

	private TouchRosterMenu(Game game, MapUnit[] units, Filter filter) : base(game, pinActions: true) {
		this.units = units;
		active = filter;
		scroll = GetParent<ScrollContainer>();
		scroll.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
		AddChild(body);
		var group = new ButtonGroup();
		var top = NewBar(0);
		var bottom = NewBar(1);
		AddFilter(top, group, Filter.All, Tr("All"));
		AddFilter(top, group, Filter.Ready, Tr("Ready units"));
		AddFilter(top, group, Filter.Assigned, Tr("With orders"));
		AddFilter(bottom, group, Filter.Wounded, Tr("Damaged units"));
		AddFilter(bottom, group, Filter.Workers, Tr("Workers"));
		AddFilter(bottom, group, Filter.Fleet, Tr("Fleet"));
		var close = AddItem(Tr("Close"), CloseAndDelete, parent: fixedActions);
		close.CustomMinimumSize = new Vector2(0, 46);
		close.Alignment = HorizontalAlignment.Center;
		close.AddThemeColorOverride("font_color", new Color("075fa1"));
		ShowUnits(filter);

		// Scroll over a full-height spacer. Reuse just enough portraits for
		// one viewport and a partial row on either edge, even in a huge game.
		int poolSize = Math.Min(units.Length, Mathf.CeilToInt(GetViewportRect().Size.Y / RowHeight) + 2);
		for (int i = 0; i < poolSize; i++) CreateRow(i, poolSize);
		scroll.GetVScrollBar().ValueChanged += _ => refreshRows();
		refreshRows();
	}

	private HBoxContainer NewBar(int index) {
		var bar = new HBoxContainer();
		bar.AddThemeConstantOverride("separation", 1);
		fixedActions.AddChild(bar);
		fixedActions.MoveChild(bar, index);
		return bar;
	}

	private void AddFilter(HBoxContainer bar, ButtonGroup group, Filter filter, string label) {
		int count = units.Count(u => TouchRoster.Matches(u, filter));
		var tab = AddItem($"{label} {count}", () => ShowUnits(filter), parent: bar);
		tab.ToggleMode = true;
		tab.ButtonGroup = group;
		tab.SetPressedNoSignal(filter == active);
		tab.CustomMinimumSize = new Vector2(0, 46);
		tab.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		tab.Alignment = HorizontalAlignment.Center;
		tab.Disabled = count == 0;
		tab.AddThemeFontSizeOverride("font_size", 14);
		tab.AddThemeStyleboxOverride("hover_pressed", tab.GetThemeStylebox("pressed"));
		tab.AddThemeStyleboxOverride("disabled", tab.GetThemeStylebox("normal"));
		tab.AddThemeColorOverride("font_disabled_color", new Color("827860"));
	}

	private void ShowUnits(Filter filter) {
		active = filter;
		shown = filter == Filter.All ? units : units.Where(u => TouchRoster.Matches(u, filter)).ToArray();
		body.CustomMinimumSize = new Vector2(RowWidth, shown.Length * RowHeight);
		scroll.ScrollVertical = 0;
		// Different filters can have the same number of rows.
		refreshRows?.Invoke();
		if (Visible) Open(position);
	}

	private void CreateRow(int slot, int poolSize) {
		var row = new Button { MouseFilter = MouseFilterEnum.Pass };
		body.AddChild(row);
		row.Size = new Vector2(RowWidth, RowHeight);
		row.Alignment = HorizontalAlignment.Left;
		row.ClipContents = true;
		row.ClipText = true;
		row.AddThemeFontSizeOverride("font_size", 15);
		foreach (string state in new[] { "normal", "hover", "pressed" }) {
			var style = (StyleBoxFlat)row.GetThemeStylebox(state).Duplicate();
			style.ContentMarginLeft = 60;
			style.BorderWidthBottom = 1;
			style.BorderColor = new Color("e2d4b1");
			row.AddThemeStyleboxOverride(state, style);
		}
		var sprite = new Sprite2D { Position = new Vector2(30, 30), Scale = Vector2.One * 0.72f };
		var tint = new Sprite2D();
		sprite.AddChild(tint);
		row.AddChild(sprite);
		MapUnit current = null, pressed = null;
		Tile origin = null;
		row.ButtonDown += () => pressed = current;
		row.Pressed += () => {
			if (pressed == null || current != pressed) return;
			CloseAndDelete();
			game.VisitRosterUnit(current, origin, active, scroll.ScrollVertical);
		};

		void Refresh() {
			int first = scroll.ScrollVertical / RowHeight;
			int index = first + Mathf.PosMod(slot - first, poolSize);
			row.Visible = index < shown.Length;
			if (!row.Visible) return;
			row.Position = new Vector2(0, index * RowHeight);
			if (current == shown[index]) return;
			current = shown[index];
			origin = current.location;
			string where = origin.cityAtTile?.name ?? TrName(origin.overlayTerrainType.DisplayName);
			string status = current.IsLoaded() ? Tr("On board") :
				current.IsBusy() || current.IsOnSentry ? StandingOrder(current).status :
				current.CanBeActive() ? TrFormat("Moves {0}/{1}", current.movementPoints.getMixedNumber(), current.MaxMovementPoints()) : Tr("No moves left");
			string hp = TrFormat("HP {0}/{1}", current.CombatHitPoints(), current.CombatMaxHitPoints());
			row.Text = $"{current.GetDisplayName()}  ·  {status}\n{where} ({origin.XCoordinate}, {origin.YCoordinate})   {hp}";
			row.AddThemeColorOverride("font_color", new Color(current == game.CurrentlySelectedUnit ? "075fa1" : "352712"));
			SpriteUtils.UpdateUnitSprites(game, current, sprite, tint);
		}
		refreshRows += Refresh;
	}
}
