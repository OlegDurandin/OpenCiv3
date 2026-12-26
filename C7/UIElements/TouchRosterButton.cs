using C7Engine;
using C7GameData;
using Godot;
using System;
using System.Linq;
using static Localization;
using Filter = TouchRoster.Filter;

public partial class TouchRosterButton : Button {
	private readonly Game game;
	private readonly bool cities, atlas;
	private readonly TouchCityMenu.Bookmark bookmark = new();
	private double elapsed = double.PositiveInfinity;
	private (int ready, int total) counts = (-1, -1);
	private Button stopExplore, areaSelect;
	private MapUnit explorer, pressedExplorer;
	private int exploring;
	private Label warning;
	private double warningTime;
	private int warningTurn = -1;
	private readonly System.Collections.Generic.HashSet<City> warned = new();

	public TouchRosterButton(Game game, bool cities = false, bool atlas = false) {
		this.game = game;
		this.cities = cities;
		this.atlas = atlas;
		Name = atlas ? "MapAtlas" : cities ? "CityRoster" : "UnitRoster";
		FocusMode = FocusModeEnum.None;
		Size = new Vector2(atlas ? 92 : 135, 48);
		if (atlas) Text = Tr("Map");
		AddThemeFontSizeOverride("font_size", 14);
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
			if (GetTree().HasGroup("touch_order_menu")) return;
			if (atlas) TouchForcesMenu.OpenAtlas(game);
			else if (cities) TouchCityMenu.ShowCities(game, bookmark);
			else TouchRosterMenu.ShowRoster(game);
		};
		if (atlas) {
			warning = new Label {
				MouseFilter = MouseFilterEnum.Ignore, HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center, Visible = false, Size = new(500, 60),
				ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
			};
			var alertStyle = new StyleBoxFlat { BgColor = new("702012f0"), BorderColor = new("f9d697") };
			alertStyle.SetBorderWidthAll(2);
			warning.AddThemeStyleboxOverride("normal", alertStyle);
			warning.AddThemeColorOverride("font_color", new("fff6df"));
			AddChild(warning);
			areaSelect = new Button {
				Name = "AreaSelect", Text = Tr("Box select"),
				Size = new(92, 48), FocusMode = FocusModeEnum.None
			};
			foreach (string state in new[] { "normal", "hover", "pressed" }) {
				areaSelect.AddThemeStyleboxOverride(state, (StyleBox)GetThemeStylebox(state).Duplicate());
				areaSelect.AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color", new Color("443319"));
			}
			areaSelect.AddThemeFontSizeOverride("font_size", 14);
			areaSelect.Pressed += () => {
				if (game.CanInspectMap && !GetTree().HasGroup("touch_order_menu"))
					game.GetNode("CanvasLayer").AddChild(new TouchAreaPicker(game));
			};
			AddChild(areaSelect);
		}
		if (!atlas && !cities) {
			stopExplore = new Button {
				Name = "StopExploration", Position = new Vector2(0, -56), Size = new Vector2(275, 48),
				Visible = false, ClipText = true, FocusMode = FocusModeEnum.None
			};
			foreach (string state in new[] { "normal", "hover", "pressed" })
				stopExplore.AddThemeStyleboxOverride(state, GetThemeStylebox(state));
			stopExplore.AddThemeFontSizeOverride("font_size", 14);
			stopExplore.AddThemeColorOverride("font_color", new Color("80351d"));
			stopExplore.ButtonDown += () => pressedExplorer = exploring == 1 ? explorer : null;
			stopExplore.Pressed += StopExploring;
			AddChild(stopExplore);
		}
	}

	private void StopExploring() {
		if (!game.CanInspectMap || GetTree().HasGroup("touch_order_menu") || EngineStorage.HasPendingAnimations()) return;
		var active = game.controller.units.Where(u => TouchRoster.Exploring(game.controller, u)).ToArray();
		if (active.Length == 0) return;
		if (active.Length == 1 && active[0] == pressedExplorer) {
			Stop(active[0]);
			return;
		}
		new ExplorerMenu(game, active, Stop).Open(stopExplore.GlobalPosition);
	}

	private void Stop(MapUnit unit) {
		if (!game.CanInspectMap || EngineStorage.HasPendingAnimations() || !game.controller.units.Contains(unit)
				|| !TouchRoster.Exploring(game.controller, unit)) return;
		unit.CancelStandingOrders();
		elapsed = double.PositiveInfinity;
		if (unit.CanBeActive()) game.SelectUnit(unit);
		else new MsgShowTemporaryPopup(game.controller.id, Tr("Orders cancelled"), unit.location).send();
	}

	private void UpdateThreats(Player player, double delta) {
		warningTime -= delta;
		warning.Visible = warningTime > 0 && !GetTree().HasGroup("touch_order_menu");
		if (warning.Visible) warning.Position = new Vector2((GetViewportRect().Size.X - warning.Size.X) / 2, 14) - Position;
		elapsed += delta;
		var data = EngineStorage.gameData;
		if (game.Atlas == null || data.observerMode || !game.CanInspectMap || GetTree().HasGroup("touch_order_menu")) return;
		if (warningTurn != data.turn) {
			warningTurn = data.turn;
			warned.Clear();
			elapsed = double.PositiveInfinity;
		}
		if (elapsed < (game.FramePacing?.Resting == true ? 5 : 1)) return;
		elapsed = 0;
		var threats = TouchAtlas.Threats(player);
		if (counts.total != threats.Length) {
			counts = (0, threats.Length);
			Text = Tr("Map");
			if (threats.Length > 0) Text += "\n" + TrFormat("Threats · {0}", threats.Length);
			var bg = new Color(threats.Length > 0 ? "8a2719" : "ffefc2");
			var fg = new Color(threats.Length > 0 ? "fff6df" : "443319");
			((StyleBoxFlat)GetThemeStylebox("normal")).BgColor = bg;
			((StyleBoxFlat)GetThemeStylebox("hover")).BgColor = bg;
			AddThemeColorOverride("font_color", fg);
			AddThemeColorOverride("font_hover_color", fg);
		}
		if (threats.Length == 0) {
			warningTime = 0;
			warning.Hide();
			return;
		}
		var first = threats.FirstOrDefault(t => !warned.Contains(t.City));
		if (first == null) return;
		game.Atlas.Tab = 3;
		foreach (var risk in threats) {
			if (warned.Add(risk.City)) game.Atlas.Record(data.turn, TrFormat("Enemy near {0}", risk.City.name), risk.City.location);
		}
		warning.Text = TrFormat("Enemy near {0}", first.City.name) + "\n" + Tr("Map → Threats") + "   ·   " +
			(first.Defenders == 0 ? Tr("No defenders") : TrFormat("Defenders: {0}", first.Defenders));
		warningTime = 5;
	}

	public override void _Process(double delta) {
		var player = game.controller;
		Visible = player != null && game.TouchMapIdle && (!cities || player.cities.Count > 0);
		if (!Visible) {
			elapsed = double.PositiveInfinity;
			return;
		}
		int column = atlas ? (player.cities.Count > 0 ? 2 : 1) : cities ? 1 : 0;
		Position = new Vector2(7 + column * 142, GetViewportRect().Size.Y - 206);
		if (atlas) {
			// Keep both controls left of the centered More grid on iPad mini.
			// Before the first city, the exploration stop button occupies the row above.
			UpdateThreats(player, delta);
			areaSelect.Position = player.cities.Count > 0 ? new(0, -56) : new(98, 0);
			return;
		}
		elapsed += delta;
		if (elapsed < (game.FramePacing?.Resting == true ? 3 : 0.4)) return;
		elapsed = 0;
		if (cities) {
			int count = player.cities.Count;
			int disorder = player.cities.Count(c => c.isInCivilDisorder);
			if (counts == (disorder, count)) return;
			counts = (disorder, count);
			Text = Tr("Cities") + " · " + count;
			if (disorder > 0) Text += "\n" + TrFormat("Disorder · {0}", disorder);
			AddThemeColorOverride("font_color", new Color(disorder > 0 ? "9b311d" : "443319"));
			return;
		}
		int ready = 0, total = 0, scouts = 0;
		MapUnit first = null;
		foreach (var unit in player.units) {
			if (!TouchRoster.Listed(player, unit)) continue;
			total++;
			if (TouchRoster.Ready(unit)) ready++;
			if (unit.isAutomated && TouchRoster.Exploring(player, unit)) {
				first ??= unit;
				scouts++;
			}
		}
		if (scouts != exploring || explorer != first) {
			explorer = first;
			exploring = scouts;
			stopExplore.Visible = scouts > 0;
			if (scouts > 0)
				stopExplore.Text = TrFormat("Stop exploring · {0}", scouts == 1 ? first.GetDisplayName() : $"{scouts}  ›");
		}
		if (counts == (ready, total)) return;
		counts = (ready, total);
		Text = Tr("Units") + "\n" + TrFormat("{0}/{1} ready", ready, total);
		Disabled = total == 0;
	}
}

public partial class ExplorerMenu : RightClickMenu {
	internal ExplorerMenu(Game game, MapUnit[] units, Action<MapUnit> stop) : base(game, pinActions: true) {
		foreach (var unit in units) {
			var tile = unit.location;
			string text = TrFormat("Stop exploring · {0}", unit.GetDisplayName());
			var button = AddItem($"{text}  ({tile.XCoordinate}, {tile.YCoordinate})", () => {
				CloseAndDelete();
				if (unit.location == tile) stop(unit);
			});
			button.CustomMinimumSize = new Vector2(320, 48);
			button.MouseFilter = MouseFilterEnum.Pass;
		}
		AddItem(Tr("Cancel"), CloseAndDelete, parent: fixedActions).CustomMinimumSize = new Vector2(0, 48);
	}
}

public partial class TouchRosterMenu : TouchListMenu {
	private const int RowHeight = 62;
	private const int RowWidth = 415;
	private readonly MapUnit[] units;
	private MapUnit[] shown;
	private Filter active;

	internal static void ShowRoster(Game game, Filter filter = Filter.All, int offset = 0) {
		if (!game.CanInspectMap) return;
		var player = game.controller;
		var units = player.units.Where(u => TouchRoster.Listed(player, u)).OrderByDescending(TouchRoster.Ready).ToArray();
		if (units.Length == 0) return;
		if (!units.Any(u => TouchRoster.Matches(u, filter))) filter = Filter.All;
		var menu = new TouchRosterMenu(game, units, filter);
		menu.ShowUnits(filter, offset);
	}

	private readonly Action<MapUnit, Tile, int> inspect;

	internal static void ShowReport(Game game, MapUnit[] units, int offset, Action<MapUnit, Tile, int> inspect) {
		var menu = new TouchRosterMenu(game, units, Filter.All, inspect);
		menu.ShowUnits(Filter.All, offset);
	}

	private TouchRosterMenu(Game game, MapUnit[] units, Filter filter, Action<MapUnit, Tile, int> inspect = null) : base(game) {
		this.inspect = inspect;
		this.units = units;
		active = filter;
		if (inspect != null) {
			BuildRows(units.Length, RowWidth, RowHeight, CreateRow);
			return;
		}
		var top = NewBar(0);
		var bottom = NewBar(1);
		AddFilter(top, Filter.All, Tr("All"));
		AddFilter(top, Filter.Ready, Tr("Ready units"));
		AddFilter(top, Filter.Assigned, Tr("With orders"));
		AddFilter(bottom, Filter.Wounded, Tr("Damaged units"));
		AddFilter(bottom, Filter.Workers, Tr("Workers"));
		AddFilter(bottom, Filter.Fleet, Tr("Fleet"));
		var orders = NewBar(2);
		Command(orders, Tr("Group orders"), () => {
			CloseAndDelete();
			TouchForcesMenu.OpenOrders(game, active, Offset, shown);
		});
		Command(orders, Tr("Upgrades"), () => {
			CloseAndDelete();
			TouchForcesMenu.OpenUpgrades(game, active, Offset, shown);
		});
		Command(footer, Tr("Armies"), () => {
			CloseAndDelete();
			TouchForcesMenu.OpenArmies(game, active, Offset);
		});
		if (units.Any(u => u.IsWaterUnit())) {
			Command(footer, Tr("Convoys"), () => {
				CloseAndDelete();
				TouchForcesMenu.OpenFleet(game, active, Offset);
			});
		}
		BuildRows(units.Length, RowWidth, RowHeight, CreateRow);
	}

	private void AddFilter(HBoxContainer bar, Filter filter, string label) =>
		AddTab(bar, label, units.Count(u => TouchRoster.Matches(u, filter)), filter == active, () => ShowUnits(filter));

	private void ShowUnits(Filter filter, int offset = 0) {
		active = filter;
		shown = filter == Filter.All ? units : units.Where(u => TouchRoster.Matches(u, filter)).ToArray();
		ShowRows(shown.Length, offset);
	}

	private Action<int> CreateRow(Control line) {
		var row = new Button { MouseFilter = MouseFilterEnum.Pass };
		line.AddChild(row);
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
			if (inspect != null) inspect(current, origin, Offset);
			else game.VisitRosterUnit(current, origin, active, Offset);
		};

		return index => {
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
		};
	}
}
