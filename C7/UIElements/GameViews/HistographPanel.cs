using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using C7.Textures;
using Godot;
using static Localization;

// The histograph (F8): how the power, culture and score of the nations we
// know changed over the game. The highest nation of each graph is the top
// of the scale.
public partial class HistographPanel : TextureRect {
	private enum Graph { Power, Culture, Score }

	private record Line(string Name, Color Color, List<HistTurnRecord> History);

	// The parchments drawn on the background.
	private static readonly Rect2 Field = new(152, 78, 584, 600);
	private const int NamesLeft = 800, NamesTop = 74, NamesWidth = 160, NamesHeight = 610;
	private static readonly Color Ink = new("392610");

	private readonly Dictionary<Graph, Button> _buttons = new();
	private Label _title;
	private Label _maximum;
	private Label _start;
	private Label _end;
	private VBoxContainer _names;
	private Plot _plot;
	private Graph _graph = Graph.Score;
	private List<Line> _lines = [];

	private partial class Plot : Control {
		internal readonly List<(Vector2[] points, Color color)> Curves = [];

		public override void _Draw() {
			for (int i = 1; i < 4; i++) {
				float y = Size.Y * i / 4;
				DrawLine(new(0, y), new(Size.X, y), new Color(Ink, 0.2f));
			}
			foreach (var (points, color) in Curves) {
				if (points.Length == 1) {
					DrawCircle(points[0], 3, color);
					continue;
				}
				// A dark edge keeps pale nations visible on the parchment.
				DrawPolyline(points, new Color(Ink, 0.55f), 4.5f, true);
				DrawPolyline(points, color, 2.5f, true);
			}
		}
	}

	public override void _Ready() {
		Texture = TextureLoader.Load("screens.standing.histogram.background");
		MouseFilter = MouseFilterEnum.Stop;

		_title = CityArt.Caption(this, "", new(140, 14), new(204, 34), 20);
		CityArt.Caption(this, Tr("Rank"), new(796, 12), new(160, 40), 20);

		int x = 356;
		foreach (Graph graph in Enum.GetValues<Graph>()) {
			var button = new Button { Position = new(x, 11), Size = new(128, 42), Text = NameOf(graph), FocusMode = FocusModeEnum.None };
			button.AddThemeFontSizeOverride("font_size", 15);
			button.Pressed += () => ShowGraph(graph);
			AddChild(button);
			_buttons[graph] = button;
			x += 134;
		}

		_plot = new Plot { Position = Field.Position, Size = Field.Size, MouseFilter = MouseFilterEnum.Ignore };
		AddChild(_plot);
		_maximum = CityArt.Caption(this, "", new(66, 66), new(76, 24), 14);
		CityArt.Caption(this, "0", new(66, 670), new(76, 24), 14);
		_start = CityArt.Caption(this, "", new(142, 700), new(200, 24), 14);
		_start.HorizontalAlignment = HorizontalAlignment.Left;
		_end = CityArt.Caption(this, "", new(546, 700), new(200, 24), 14);
		_end.HorizontalAlignment = HorizontalAlignment.Right;

		var scroll = new ScrollContainer {
			Position = new(NamesLeft, NamesTop), Size = new(NamesWidth, NamesHeight),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		};
		AddChild(scroll);
		_names = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		scroll.AddChild(_names);
	}

	// Copies the records, so that drawing needs no game data.
	public void ReadHistory(GameData gameData) {
		Player player = gameData.GetFirstHumanPlayer();
		_lines = new List<Player> { player }.Concat(gameData.GetKnownRivals(player))
			.Select(p => new Line(TrName(p.civilization.name), TextureLoader.LoadColor(p.GetPlayerColor()),
				gameData.history != null && gameData.history.TryGetValue(p.id.ToString(), out var records) ? [.. records] : []))
			.Where(l => l.History.Count > 0).ToList();
		var dates = _lines.SelectMany(l => l.History).Select(r => r.Date).DefaultIfEmpty().ToList();
		_start.Text = _lines.Count == 0 ? "" : gameData.timeOptions.GetDisplayTimeFromRaw(dates.Min());
		_end.Text = _lines.Count == 0 ? "" : gameData.timeOptions.GetDisplayTimeFromRaw(dates.Max());
		ShowGraph(_graph);
	}

	private static string NameOf(Graph graph) => graph switch {
		Graph.Power => Localization.Tr("Power"),
		Graph.Culture => Localization.Tr("Culture"),
		_ => Localization.Tr("Total score"),
	};

	private static long ValueOf(HistTurnRecord record, Graph graph) => graph switch {
		Graph.Power => record.Power,
		Graph.Culture => record.Culture,
		_ => record.Score,
	};

	private void ShowGraph(Graph graph) {
		_graph = graph;
		_title.Text = NameOf(graph);
		foreach (var (kind, button) in _buttons) {
			button.Disabled = kind == graph;
		}

		// Turns are evenly spaced, however many years each one takes. A nation
		// whose records are missing at the start is aligned to the last turn.
		int turns = _lines.Select(l => l.History.Count).DefaultIfEmpty(0).Max();
		long top = Math.Max(1, _lines.SelectMany(l => l.History).Select(r => ValueOf(r, graph)).DefaultIfEmpty(0).Max());
		_maximum.Text = top.ToString();
		_plot.Curves.Clear();
		// Ours is drawn last, on top.
		foreach (Line line in Enumerable.Reverse(_lines)) {
			int missing = turns - line.History.Count;
			_plot.Curves.Add((line.History.Select((r, i) => new Vector2(
				turns == 1 ? 0 : _plot.Size.X * (i + missing) / (turns - 1),
				_plot.Size.Y * (1 - Math.Max(0, ValueOf(r, graph)) / (float)top))).ToArray(), line.Color));
		}
		_plot.QueueRedraw();

		foreach (Node child in _names.GetChildren()) {
			_names.RemoveChild(child);
			child.QueueFree();
		}
		foreach (Line line in _lines.OrderByDescending(l => ValueOf(l.History[^1], graph))) {
			var row = new HBoxContainer();
			row.AddChild(new ColorRect { Color = line.Color, CustomMinimumSize = new(14, 14), SizeFlagsVertical = SizeFlags.ShrinkCenter });
			var name = new Label {
				Text = $"{line.Name}\n{ValueOf(line.History[^1], graph)}",
				SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			};
			name.AddThemeFontSizeOverride("font_size", 14);
			name.AddThemeColorOverride("font_color", Ink);
			row.AddChild(name);
			_names.AddChild(row);
		}
	}
}
