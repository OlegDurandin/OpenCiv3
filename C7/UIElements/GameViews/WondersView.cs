using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using static Localization;

// The wonders of the world (F7): each great wonder that stands, with its
// owner, city and year, then the wonders nations we know are working on.
[GlobalClass]
[Tool]
public partial class WondersView : Control {

	[Export] public TextureRect background;

	private TextureButton _close;
	private ScrollContainer _scroll;
	private GridContainer _grid;

	private static readonly Color Ink = new("392610");
	private static readonly Vector2 CardSize = new(370, 200);

	public WondersView() {
		MouseFilter = MouseFilterEnum.Stop;
	}

	public override void _Ready() {
		this.CreateUI();
	}

	private void CreateUI() {
		background.Texture = TextureLoader.Load("screens.wonders.background");

		_scroll = new ScrollContainer {
			Position = new(100, 74), Size = new(830, 628),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		};
		background.AddChild(_scroll);
		_grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_grid.AddThemeConstantOverride("h_separation", 60);
		_grid.AddThemeConstantOverride("v_separation", 12);
		_scroll.AddChild(_grid);

		_close = AdvisorUtils.CreateExitButton(background);
		_close.Pressed += () => { this.GetParent<GameViews>().Hide(); };

		AdvisorUtils.CreateAdvisorTitle(background, background.Texture.GetWidth(), Tr("WONDERS OF THE WORLD"));
	}

	public void ShowView() {
		Show();
		_scroll.ScrollVertical = 0;

		EngineStorage.ReadGameData((GameData gameData) => {
			foreach (Node child in _grid.GetChildren()) {
				_grid.RemoveChild(child);
				child.QueueFree();
			}
			Player player = gameData.GetFirstHumanPlayer();
			HashSet<Player> known = [player, .. gameData.GetKnownRivals(player)];
			Texture2D box = CityArt.Optional("Art/Advisors/wondersBOX.pcx");

			var standing = gameData.cities
				.SelectMany(c => c.constructed_buildings.Where(b => b.building.IsGreatWonder()).Select(b => (city: c, wonder: b)))
				.OrderBy(w => w.wonder.year).ToList();
			foreach (var (city, wonder) in standing) {
				// Word of a wonder reaches everyone, but not the name of
				// a nation we have yet to meet.
				bool met = known.Contains(city.owner);
				AddCard(box, wonder.building, [
					met ? TrName(city.owner.civilization.name) : Tr("Unknown civilization"),
					met ? city.name : "",
					gameData.timeOptions.GetDisplayTimeFromRaw(wonder.year),
				]);
			}
			// A rival's project is no secret from its neighbours in Civ3.
			var projects = gameData.cities
				.Where(c => known.Contains(c.owner) && c.itemBeingProduced is Building b && b.IsGreatWonder())
				.GroupBy(c => (Building)c.itemBeingProduced).OrderBy(g => TrName(g.Key.name));
			foreach (var project in projects) {
				List<string> lines = [Tr("Wonder under construction:")];
				lines.AddRange(project.Take(4).Select(c => $"{c.name} ({TrName(c.owner.civilization.name)})"));
				if (project.Count() > 4) lines.Add("…");
				AddCard(box, project.Key, lines);
			}
			if (_grid.GetChildCount() == 0) {
				_grid.AddChild(MakeLabel(Tr("No great wonders have been built yet."), 20));
			}
		});
	}

	private void AddCard(Texture2D box, Building wonder, IEnumerable<string> lines) {
		// Touches that start on a card still scroll the list.
		var card = new Control { CustomMinimumSize = CardSize, MouseFilter = MouseFilterEnum.Pass };
		if (box != null) {
			CityArt.Picture(card, box, Vector2.Zero, CardSize);
		} else {
			var frame = new Panel { Size = CardSize, MouseFilter = MouseFilterEnum.Ignore };
			var style = new StyleBoxFlat { BgColor = new("fff1d2"), BorderColor = new("846338") };
			style.SetBorderWidthAll(2);
			frame.AddThemeStyleboxOverride("panel", style);
			card.AddChild(frame);
		}
		TextureRect picture = CityArt.Picture(card, CityArt.Illustration(wonder), new(20, 36), new(132, 132));
		picture.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;

		var text = new VBoxContainer { Position = new(166, 18), Size = new(188, 164), MouseFilter = MouseFilterEnum.Ignore };
		text.AddThemeConstantOverride("separation", 2);
		text.AddChild(MakeLabel(TrName(wonder.name), 17));
		foreach (string line in lines.Where(l => l != "")) {
			text.AddChild(MakeLabel(line, 14));
		}
		card.AddChild(text);
		_grid.AddChild(card);
	}

	private static Label MakeLabel(string text, int size) {
		var label = new Label {
			Text = text, CustomMinimumSize = new(188, 0), AutowrapMode = TextServer.AutowrapMode.WordSmart,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		label.AddThemeFontSizeOverride("font_size", size);
		label.AddThemeColorOverride("font_color", Ink);
		return label;
	}
}
