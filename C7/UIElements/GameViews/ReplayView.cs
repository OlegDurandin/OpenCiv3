using System;
using System.Collections.Generic;
using System.Linq;
using C7.Textures;
using C7Engine;
using C7GameData;
using Godot;
using static Localization;

// The replay of a finished game: the cities and borders spreading over the map, turn
// by turn, with the events of the turn on the left and the nations on the right.
public partial class ReplayView : CenterContainer {
	private const double SecondsPerTurn = 0.12;

	private record Nation(ID Id, string Name, Color Color);

	private static readonly Color Ink = new("392610");
	private static readonly Rect2 MapFrame = new(295, 143, 426, 202);
	private static readonly Rect2 Progress = new(297, 363, 421, 9);

	private readonly Action _closed;
	private List<ReplayEvent> _events;
	private Dictionary<ID, Nation> _nations;
	private string[] _dates;
	private Image _terrain;
	private Vector2I _mapSize;
	private ReplayWorld _world = new();
	private HashSet<(int, int)> _land = [];

	private Label _date;
	private TextureRect _map;
	private ColorRect _bar;
	private VBoxContainer _news;
	private VBoxContainer _standings;
	private ScrollContainer _newsScroll;
	private Button _play;
	private int _turn;
	private bool _playing = true;
	private double _elapsed;
	private int _framesToScroll;

	public ReplayView(Action closed) {
		_closed = closed;
		MouseFilter = MouseFilterEnum.Stop;
	}

	public override void _Ready() {
		var background = new TextureRect { Texture = TextureLoader.Load("screens.replay.background"), MouseFilter = MouseFilterEnum.Stop };
		AddChild(background);
		CityArt.Caption(background, Tr("Replay"), new(240, 14), new(536, 40), 26);
		_date = CityArt.Caption(background, "", new(392, 104), new(234, 32), 18);
		_map = CityArt.Picture(background, null, MapFrame.Position, MapFrame.Size);
		_map.TextureFilter = TextureFilterEnum.Nearest;
		_bar = new ColorRect { Position = Progress.Position, Size = new(0, Progress.Size.Y), Color = new("2f7d46"), MouseFilter = MouseFilterEnum.Ignore };
		background.AddChild(_bar);

		int x = 298;
		AddButton(background, "|<", ref x, () => Jump(0));
		_play = AddButton(background, "", ref x, () => {
			if (!_playing && _turn >= _dates.Length - 1) Jump(0);
			SetPlaying(!_playing);
		}, 170);
		AddButton(background, ">|", ref x, () => Jump(_dates.Length - 1));

		(_newsScroll, _news) = AddList(background, new(170, 442, 315, 230));
		(_, _standings) = AddList(background, new(533, 442, 315, 230));

		TextureButton close = AdvisorUtils.CreateExitButton(background);
		close.Pressed += () => _closed();

		EngineStorage.ReadGameData(Read);
		SetPlaying(true);
		ShowTurn(0);
	}

	private static Button AddButton(Control parent, string text, ref int x, Action action, int width = 116) {
		var button = new Button { Text = text, Position = new(x, 378), Size = new(width, 36), FocusMode = FocusModeEnum.None };
		button.AddThemeFontSizeOverride("font_size", 16);
		button.Pressed += action;
		parent.AddChild(button);
		x += width + 9;
		return button;
	}

	private static (ScrollContainer, VBoxContainer) AddList(Control parent, Rect2 area) {
		var scroll = new ScrollContainer { Position = area.Position, Size = area.Size, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
		parent.AddChild(scroll);
		var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		list.AddThemeConstantOverride("separation", 0);
		scroll.AddChild(list);
		return (scroll, list);
	}

	private void Read(GameData gameData) {
		_events = Replay.Events(gameData);
		_nations = gameData.players.Where(p => !p.isBarbarians).ToDictionary(p => p.id,
			p => new Nation(p.id, TrName(p.civilization.name), TextureLoader.LoadColor(p.GetPlayerColor())));
		_dates = Enumerable.Range(0, gameData.turn + 1).Select(gameData.timeOptions.GetDisplayTime).ToArray();

		// Squares of odd rows stand half a square to the right, so each
		// square is two pixels wide. The game is over: no secrets remain.
		_mapSize = new(gameData.map.numTilesWide, gameData.map.numTilesTall);
		_terrain = Image.CreateEmpty(_mapSize.X, _mapSize.Y, false, Image.Format.Rgba8);
		foreach (Tile tile in gameData.map.tiles) {
			Color color = TerrainMiniLayer.TerrainColorMap.GetValueOrDefault(tile.overlayTerrainType.Key,
				tile.IsWater() ? Colors.SteelBlue : Colors.DarkSeaGreen);
			if (tile.IsLand()) _land.Add((tile.XCoordinate, tile.YCoordinate));
			_terrain.SetPixel(tile.XCoordinate, tile.YCoordinate, color);
			_terrain.SetPixel((tile.XCoordinate + 1) % _mapSize.X, tile.YCoordinate, color);
		}
	}

	public override void _Process(double delta) {
		// The list has its new height only after it is laid out.
		if (_framesToScroll > 0 && --_framesToScroll == 0)
			_newsScroll.ScrollVertical = (int)_newsScroll.GetVScrollBar().MaxValue;
		if (!_playing) return;
		_elapsed += delta;
		if (_elapsed < SecondsPerTurn) return;
		_elapsed = 0;
		if (_turn < _dates.Length - 1) {
			ShowTurn(_turn + 1);
		} else {
			SetPlaying(false);
		}
	}

	private void SetPlaying(bool playing) {
		_playing = playing;
		_play.Text = playing ? Tr("Pause") : Tr("Play");
	}

	private void Jump(int turn) {
		SetPlaying(false);
		foreach (Node child in _news.GetChildren()) {
			_news.RemoveChild(child);
			child.QueueFree();
		}
		// The news of the last turns are enough to read.
		_world = new ReplayWorld(_events, turn - 1);
		foreach (ReplayEvent e in _events.Where(e => e.Turn < turn && e.Kind != ReplayKind.Borders).TakeLast(40)) {
			AddNews(e);
		}
		ShowTurn(turn);
	}

	private void ShowTurn(int turn) {
		_turn = turn;
		_date.Text = _dates[turn];
		_bar.Size = new(Progress.Size.X * (_dates.Length < 2 ? 1 : (float)turn / (_dates.Length - 1)), Progress.Size.Y);

		List<ReplayEvent> today = _events.Where(e => e.Turn == turn).ToList();
		foreach (ReplayEvent e in today) {
			_world.Apply(e);
			if (e.Kind != ReplayKind.Borders) AddNews(e);
		}
		if (today.Exists(e => e.Kind != ReplayKind.Borders)) {
			_framesToScroll = 2;
		}

		DrawMap(today);
		ShowStandings();
	}

	private void DrawMap(List<ReplayEvent> today) {
		using Image image = (Image)_terrain.Duplicate();
		foreach (var ((x, y), owner) in _world.Borders) {
			if (!_nations.TryGetValue(owner, out Nation nation)) continue;
			// Waters inside the borders stay recognizable as waters.
			float share = _land.Contains((x, y)) ? 0.75f : 0.3f;
			foreach (int px in new[] { x, (x + 1) % _mapSize.X }) {
				image.SetPixel(px, y, image.GetPixel(px, y).Lerp(nation.Color, share));
			}
		}
		foreach (var ((x, y), owner) in _world.Cities) {
			if (!_nations.TryGetValue(owner, out Nation nation)) continue;
			if (_world.Borders.GetValueOrDefault((x, y)) == owner) {
				// The territory already shows whose it is.
				image.SetPixel(x, y, Colors.Black);
				image.SetPixel((x + 1) % _mapSize.X, y, Colors.Black);
			} else {
				Mark(image, x, y, nation.Color, Colors.Black);
			}
		}
		// Where something happened this turn.
		foreach (ReplayEvent e in today.Where(e => e.Kind is not (ReplayKind.CivilizationDestroyed or ReplayKind.Borders or ReplayKind.GoldenAge))) {
			Mark(image, e.X, e.Y, e.Kind == ReplayKind.WonderBuilt ? Colors.Gold : Colors.White, Colors.Black);
		}
		_map.Texture = ImageTexture.CreateFromImage(image);
	}

	private void Mark(Image image, int x, int y, Color color, Color edge) {
		for (int dx = -2; dx <= 3; dx++) {
			for (int dy = -2; dy <= 2; dy++) {
				int py = y + dy;
				if (py < 0 || py >= _mapSize.Y) continue;
				bool border = dx is -2 or 3 || dy is -2 or 2;
				image.SetPixel(((x + dx) % _mapSize.X + _mapSize.X) % _mapSize.X, py, border ? edge : color);
			}
		}
	}

	private void AddNews(ReplayEvent e) {
		string nation = _nations.TryGetValue(e.Player, out Nation n) ? n.Name : Tr("Unknown civilization");
		string text = e.Kind switch {
			ReplayKind.CityFounded => TrFormat("{0}: {1} founded", nation, e.Name),
			ReplayKind.CityTaken => TrFormat("{0}: {1} taken", nation, e.Name),
			ReplayKind.CityDestroyed => TrFormat("{0}: {1} destroyed", nation, e.Name),
			ReplayKind.WonderBuilt => TrFormat("{0}: {1} completed", nation, TrName(e.Name)),
			ReplayKind.GoldenAge => TrFormat("{0}: a golden age begins", nation),
			_ => TrFormat("{0}: the civilization has been destroyed", nation),
		};
		AddLine(_news, $"{_dates[Math.Clamp(e.Turn, 0, _dates.Length - 1)]}  {text}", n?.Color);
	}

	private void ShowStandings() {
		foreach (Node child in _standings.GetChildren()) {
			_standings.RemoveChild(child);
			child.QueueFree();
		}
		foreach (var group in _world.Cities.Values.GroupBy(id => id).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.ToString())) {
			if (_nations.TryGetValue(group.Key, out Nation nation)) {
				AddLine(_standings, $"{nation.Name}: {TrPlural("{0} city", "{0} cities", group.Count())}", nation.Color);
			}
		}
	}

	private static void AddLine(VBoxContainer list, string text, Color? color) {
		var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
		row.AddChild(new ColorRect { Color = color ?? Colors.Gray, CustomMinimumSize = new(10, 10), SizeFlagsVertical = SizeFlags.ShrinkCenter });
		var label = new Label { Text = text, SizeFlagsHorizontal = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };
		label.AddThemeFontSizeOverride("font_size", 13);
		label.AddThemeColorOverride("font_color", Ink);
		row.AddChild(label);
		list.AddChild(row);
	}
}
