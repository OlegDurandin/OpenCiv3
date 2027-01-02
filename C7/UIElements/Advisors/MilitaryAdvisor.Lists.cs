using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using static C7GameData.MilitaryReport;
using static Localization;

// The desktop screen, laid out as in Civ3: the world and our leaders on top,
// the armies side by side, and the prisoners at the bottom. A click on a unit
// shows on the map where it is, and a second one goes there; a right click
// gives one of ours an order.
public partial class MilitaryAdvisor {
	private const int RowHeight = 45, IconSize = 32;
	private static readonly Color Ink = new("392610"), Faint = new("8a6d45"), Chosen = new("a03010");

	// One side of the screen.
	private class Side {
		public bool ByCity;
		public Button City, Unit;
		public Label View;
		public ScrollContainer Scroll;
		public VBoxContainer Rows;
		public Label Note;
		public HBoxContainer Captured, Lost;
		public Label CapturedTitle, LostTitle;
		public Player Owner;
	}

	private readonly Side _ours = new() { ByCity = true }, _theirs = new();
	private TextureRect _world;
	private Panel _marker;
	private HBoxContainer _leaders;
	private PopupMenu _orders;
	private Action<int> _give;
	private ID _marked;
	private double _sinceCheck;
	private (int, int, int) _shown;

	private void CreateLists() {
		_world = new TextureRect {
			Position = new(80, 92), Size = new(294, 139), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			TextureFilter = TextureFilterEnum.Nearest, MouseFilter = MouseFilterEnum.Ignore
		};
		background.AddChild(_world);
		var frame = new StyleBoxFlat { DrawCenter = false, BorderColor = Colors.Red };
		frame.SetBorderWidthAll(2);
		_marker = new Panel { Size = new(13, 13), MouseFilter = MouseFilterEnum.Ignore };
		_marker.AddThemeStyleboxOverride("panel", frame);
		_world.AddChild(_marker);

		Text(Tr("Leaders"), new(586, 110), new(168, 20), 13);
		_leaders = Icons(new(590, 132), new(160, 72));

		Text(Tr("Our army"), new(102, 250), new(418, 39), 18);
		CreateSide(_ours, 100);
		CreateSide(_theirs, 560);
		(_ours.CapturedTitle, _ours.Captured) = Prisoners(134, 184);
		(_ours.LostTitle, _ours.Lost) = Prisoners(319, 165);
		(_theirs.CapturedTitle, _theirs.Captured) = Prisoners(587, 184);
		(_theirs.LostTitle, _theirs.Lost) = Prisoners(772, 165);

		_orders = new PopupMenu();
		_orders.IndexPressed += index => _give((int)index);
		background.AddChild(_orders);
	}

	private void CreateSide(Side side, int x) {
		side.View = Text(Tr("View:"), new(x + 6, 298), new(90, 30), 14, HorizontalAlignment.Left);
		side.City = Link(Tr("By city"), new(x + 90, 298), new(130, 30), () => Switch(side, true));
		side.Unit = Link(Tr("By unit"), new(x + 224, 298), new(130, 30), () => Switch(side, false));
		side.Scroll = new ScrollContainer {
			Position = new(x, 337), Size = new(424, 7 * RowHeight - 1), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		side.Rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		side.Rows.AddThemeConstantOverride("separation", 0);
		side.Scroll.AddChild(side.Rows);
		background.AddChild(side.Scroll);
		side.Note = Text("", new(x + 20, 350), new(370, 120), 16);
		side.Note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
	}

	private (Label, HBoxContainer) Prisoners(int x, int width) =>
		(Text("", new(x + 2, 651), new(width - 4, 24), 11), Icons(new(x + 4, 676), new(width - 8, 66)));

	private Label Text(string text, Vector2 at, Vector2 size, int fontSize, HorizontalAlignment align = HorizontalAlignment.Center) {
		var label = Caption(text, at, size, fontSize, align);
		background.AddChild(label);
		return label;
	}

	private static Label Caption(string text, Vector2 at, Vector2 size, int fontSize, HorizontalAlignment align) {
		var label = new Label {
			ClipText = true, Text = text, Position = at, CustomMinimumSize = size, Size = size, HorizontalAlignment = align,
			VerticalAlignment = VerticalAlignment.Center, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			MouseFilter = MouseFilterEnum.Ignore
		};
		label.AddThemeFontSizeOverride("font_size", fontSize);
		label.AddThemeColorOverride("font_color", Ink);
		return label;
	}

	private HBoxContainer Icons(Vector2 at, Vector2 size) {
		var scroll = new ScrollContainer { Position = at, Size = size, VerticalScrollMode = ScrollContainer.ScrollMode.Disabled };
		var box = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		box.AddThemeConstantOverride("separation", 4);
		scroll.AddChild(box);
		background.AddChild(scroll);
		return box;
	}

	private Button Link(string text, Vector2 at, Vector2 size, Action pressed) {
		var button = FlatButton(text, at, size, 14, pressed);
		background.AddChild(button);
		return button;
	}

	private static Button FlatButton(string text, Vector2 at, Vector2 size, int fontSize, Action pressed) {
		var button = new Button {
			ClipText = true, Text = text, Position = at, CustomMinimumSize = size, Size = size, Flat = true, FocusMode = FocusModeEnum.None,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		button.AddThemeFontSizeOverride("font_size", fontSize);
		button.AddThemeColorOverride("font_color", Ink);
		button.AddThemeColorOverride("font_hover_color", Chosen);
		button.AddThemeColorOverride("font_pressed_color", Chosen);
		button.Pressed += pressed;
		return button;
	}

	private void Switch(Side side, bool byCity) {
		side.ByCity = byCity;
		side.Scroll.ScrollVertical = 0;
		EngineStorage.ReadGameData(data => FillSide(data, data.GetFirstHumanPlayer(), side));
	}

	// Orders given from here run in the engine: show their outcome.
	public override void _Process(double delta) {
		if (_ours.Owner == null || !IsVisibleInTree() || (_sinceCheck += delta) < .3) return;
		_sinceCheck = 0;
		EngineStorage.ReadGameData(data => {
			if (Signature(_ours.Owner) != _shown) ShowForces(data, _ours.Owner);
		});
	}

	private static (int, int, int) Signature(Player player) =>
		(player.units.Count, player.units.Count(u => u.isFortified), player.gold);

	private void FillLists(GameData gameData, Player player, Player rival) {
		_shown = Signature(player);
		_ours.Owner = player;
		_theirs.Owner = rival;
		DrawWorld(gameData);
		Fill(_leaders, Leaders(player), u => TrName(u.name), 160);
		FillSide(gameData, player, _ours);
		FillSide(gameData, player, _theirs);

		_ours.CapturedTitle.Text = Tr("Captured units (0 gold)");
		_ours.LostTitle.Text = Tr("Lost units");
		FillPrisoners(gameData, _ours);
		_theirs.CapturedTitle.Text = rival == null ? "" : TrFormat("Captured: {0}", TrName(rival.civilization.name));
		_theirs.LostTitle.Text = rival == null ? "" : TrFormat("Lost: {0}", TrName(rival.civilization.name));
		FillPrisoners(gameData, _theirs);
	}

	private void FillPrisoners(GameData gameData, Side side) {
		Fill(side.Captured, side.Owner == null ? [] : Captured(side.Owner), u => TrName(u.nationality.name), 56);
		Fill(side.Lost, side.Owner == null ? [] : Lost(side.Owner, gameData), u => TrName(u.owner.civilization.name), 56);
	}

	private void FillSide(GameData gameData, Player viewer, Side side) {
		Clear(side.Rows);
		Player owner = side.Owner;
		side.City.Visible = side.Unit.Visible = side.View.Visible = owner != null;
		side.City.AddThemeColorOverride("font_color", side.ByCity ? Chosen : Faint);
		side.Unit.AddThemeColorOverride("font_color", side.ByCity ? Faint : Chosen);
		if (owner == null) {
			side.Note.Text = Tr("We know of no other civilizations.");
			return;
		}
		side.Note.Text = (side.ByCity ? SeesCities(viewer, owner) : SeesUnits(viewer, owner)) ? ""
			: side.ByCity ? Tr("Only a spy can tell us where their units are stationed.")
			: Tr("We only learn of other armies in war, or from a spy.");
		if (side.Note.Text != "") return;

		if (side.ByCity) {
			foreach (City city in owner.cities) AddCity(viewer, side, city);
		} else {
			foreach (Force force in Forces(viewer, owner).OrderByDescending(f => f.Units.Count).ThenBy(f => TrName(f.Type.name))) {
				Control row = AddRow(side);
				var name = Caption($"{TrName(force.Type.name)} ({force.Units.Count})", new(6, 0), new(122, RowHeight), 13, HorizontalAlignment.Left);
				name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
				row.AddChild(name);
				AddUnits(row, force.Units, 130, 276);
			}
		}
	}

	private void AddCity(Player viewer, Side side, City city) {
		Control row = AddRow(side);
		if (city.owner == viewer) {
			var name = FlatButton(city.name, new(2, 0), new(126, RowHeight), 13, () => GetParent<Advisors>().VisitCity(city));
			name.Alignment = HorizontalAlignment.Left;
			name.TooltipText = city.name;
			row.AddChild(name);
		} else {
			row.AddChild(Caption(city.name, new(6, 0), new(122, RowHeight), 13, HorizontalAlignment.Left));
		}
		AddUnits(row, Garrison(viewer, city), 130, 228);
		if (city.itemBeingProduced is not UnitPrototype type) return;
		int turns = city.TurnsUntilProductionFinished();
		string left = turns == int.MaxValue ? "--" : turns.ToString();
		row.AddChild(new TextureRect {
			Texture = RightClickChooseProductionMenu.GetProducibleIcon(type, city.owner), Position = new(364, 0), Size = new(IconSize, IconSize),
			TooltipText = TrFormat("In production: {0} ({1})", TrName(type.name), left), MouseFilter = MouseFilterEnum.Pass
		});
		row.AddChild(Caption(left, new(360, 28), new(40, 14), 10, HorizontalAlignment.Center));
	}

	private static Control AddRow(Side side) {
		var row = new Control { CustomMinimumSize = new(410, RowHeight), MouseFilter = MouseFilterEnum.Pass };
		side.Rows.AddChild(row);
		return row;
	}

	// However many there are, they all fit: the more, the closer.
	private void AddUnits(Control row, List<MapUnit> units, int x, int width) {
		float step = units.Count < 2 ? 0 : Mathf.Min(IconSize + 2, (width - IconSize) / (float)(units.Count - 1));
		for (int i = 0; i < units.Count; i++) {
			Control icon = Icon(units[i]);
			icon.Position = new(x + i * step, (RowHeight - IconSize) / 2);
			row.AddChild(icon);
		}
	}

	private void Fill(HBoxContainer box, List<MapUnit> units, Func<MapUnit, string> caption, int width) {
		Clear(box);
		foreach (MapUnit unit in units) {
			var cell = new VBoxContainer { CustomMinimumSize = new(width, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
			cell.AddThemeConstantOverride("separation", 0);
			Control icon = Icon(unit);
			icon.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
			cell.AddChild(icon);
			cell.AddChild(Caption(caption(unit), Vector2.Zero, new(width, 16), 11, HorizontalAlignment.Center));
			box.AddChild(cell);
		}
	}

	private static void Clear(Control box) {
		foreach (Node child in box.GetChildren()) {
			box.RemoveChild(child);
			child.QueueFree();
		}
	}

	private Control Icon(MapUnit unit) {
		var icon = new TextureRect {
			Texture = RightClickChooseProductionMenu.GetProducibleIcon(unit.unitType, unit.owner),
			CustomMinimumSize = new(IconSize, IconSize), Size = new(IconSize, IconSize),
			TooltipText = unit.Describe(), MouseFilter = MouseFilterEnum.Pass
		};
		icon.GuiInput += input => {
			if (input is not InputEventMouseButton { Pressed: true } click) return;
			if (click.ButtonIndex == MouseButton.Left) Locate(unit, click.DoubleClick);
			else if (click.ButtonIndex == MouseButton.Right) OfferOrders(unit, GetViewport().GetMousePosition());
			else return;
			icon.AcceptEvent();
		};
		return icon;
	}

	// Lists are snapshots: the unit may be gone by now.
	private static bool StillThere(MapUnit unit) => unit.owner.units.Contains(unit) && Tile.IsTileValid(unit.location);

	private void Locate(MapUnit unit, bool go) => EngineStorage.ReadGameData(data => {
		Player player = data.GetFirstHumanPlayer();
		if (!StillThere(unit)) return;
		if (!SeesCities(player, unit.owner)) {
			_dialogBoxLabel.Text = Tr("Only a spy can tell us where their units are stationed.");
			return;
		}
		_marked = unit.id;
		Mark(data, unit.location);
		if (go) GetParent<Advisors>().VisitTile(unit.location);
	});

	private void OfferOrders(MapUnit unit, Vector2 at) => EngineStorage.ReadGameData(data => {
		if (!StillThere(unit) || unit.owner != data.GetFirstHumanPlayer() || unit.IsInArmy()) return;
		var orders = new List<Action>();
		_orders.Clear();
		void Offer(string text, Action order) {
			_orders.AddItem(text);
			orders.Add(order);
		}
		if (unit.unitType.actions.Contains(UnitAction.Disband))
			Offer(Tr("Disband"), () => new MsgDisbandUnitConfirmation(unit).send());
		if (!unit.isFortified && unit.unitType.actions.Contains(UnitAction.Fortify))
			Offer(Tr("Fortify"), () => new MsgSetFortification(unit.id, true).send());
		if (UnitUpgrade.Target(data, unit) is UnitPrototype better)
			Offer(TrFormat("Upgrade to {0} ({1} gold)", TrName(better.name), UnitUpgrade.Cost(unit.owner, unit.unitType, better)),
				() => new ActionToEngineMsg(() => UnitUpgrade.Order(EngineStorage.gameData, unit)).send());
		if (orders.Count == 0) return;
		_give = index => {
			bool there = false;
			EngineStorage.ReadGameData(_ => there = StillThere(unit));
			if (there) orders[index]();
		};
		_orders.Position = (Vector2I)at;
		_orders.ResetSize();
		_orders.Popup();
	});

	private void DrawWorld(GameData gameData) {
		GameMap map = gameData.map;
		using var image = Image.CreateEmpty(map.numTilesWide, map.numTilesTall / 2, false, Image.Format.Rgba8);
		MiniMapLayer[] layers = [
			new BaseLandMiniLayer(), new TerrainMiniLayer(), new PlayerColorMiniLayer(), new CityMiniLayer(),
			new WaterMiniLayer(), new FogOfWarMiniLayer()
		];
		foreach (MiniMapLayer layer in layers) layer.Configure(gameData);
		foreach (Tile tile in map.tiles) {
			foreach (MiniMapLayer layer in layers) layer.DrawTile(image, tile, tile.XCoordinate, tile.YCoordinate / 2);
		}
		_world.Texture = ImageTexture.CreateFromImage(image);
		MapUnit marked = _marked == null ? null : gameData.GetUnit(_marked);
		_marker.Visible = false;
		if (marked != null && StillThere(marked) && SeesCities(gameData.GetFirstHumanPlayer(), marked.owner)) Mark(gameData, marked.location);
	}

	private void Mark(GameData gameData, Tile tile) {
		var share = new Vector2(tile.XCoordinate + .5f, tile.YCoordinate + .5f) / new Vector2(gameData.map.numTilesWide, gameData.map.numTilesTall);
		_marker.Position = share * _world.Size - _marker.Size / 2;
		_marker.Visible = true;
	}
}
