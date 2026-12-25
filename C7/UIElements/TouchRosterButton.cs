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
		if (atlas) return;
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
		int ready = 0, total = 0;
		foreach (var unit in player.units) {
			if (!TouchRoster.Listed(player, unit)) continue;
			total++;
			if (TouchRoster.Ready(unit)) ready++;
		}
		if (counts == (ready, total)) return;
		counts = (ready, total);
		Text = Tr("Units") + "\n" + TrFormat("{0}/{1} ready", ready, total);
		Disabled = total == 0;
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

	private TouchRosterMenu(Game game, MapUnit[] units, Filter filter) : base(game) {
		this.units = units;
		active = filter;
		var top = NewBar(0);
		var bottom = NewBar(1);
		AddFilter(top, Filter.All, Tr("All"));
		AddFilter(top, Filter.Ready, Tr("Ready units"));
		AddFilter(top, Filter.Assigned, Tr("With orders"));
		AddFilter(bottom, Filter.Wounded, Tr("Damaged units"));
		AddFilter(bottom, Filter.Workers, Tr("Workers"));
		AddFilter(bottom, Filter.Fleet, Tr("Fleet"));
		Command(footer, Tr("Upgrades"), () => {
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
			game.VisitRosterUnit(current, origin, active, Offset);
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
