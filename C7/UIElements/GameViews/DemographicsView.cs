using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using static Localization;

// The Demographics screen (F11): the five best cities of the world with
// their wonders, and how our nation compares with the others.
[GlobalClass]
[Tool]
public partial class DemographicsView : Control {

	[Export] public TextureRect background;

	private TextureButton _close;
	private Control _content;

	// The frames drawn on the background.
	private const int CityLeft = 50, CityTop = 88, CityHeight = 122;
	private const int WondersLeft = 231, WonderCell = 33, WonderColumns = 7, WonderRows = 3;
	private const int RowTop = 154, RowHeight = 42;

	private static readonly Color Ink = new("392610");

	public DemographicsView() {
		MouseFilter = MouseFilterEnum.Stop;
	}

	public override void _Ready() {
		this.CreateUI();
	}

	private void CreateUI() {
		background.Texture = TextureLoader.Load("screens.demographics.background");

		AddLabel(background, Tr("TOP 5 CITIES"), 50, 22, 462, 42, 24);
		AddLabel(background, Tr("DEMOGRAPHICS"), 532, 22, 449, 42, 24);

		_content = new Control { MouseFilter = MouseFilterEnum.Ignore };
		background.AddChild(_content);

		_close = AdvisorUtils.CreateExitButton(background);
		_close.Pressed += () => { this.GetParent<GameViews>().Hide(); };
	}

	public void ShowView() {
		Show();

		EngineStorage.ReadGameData((GameData gameData) => {
			foreach (Node child in _content.GetChildren()) {
				_content.RemoveChild(child);
				child.QueueFree();
			}
			Player player = gameData.GetFirstHumanPlayer();
			HashSet<Player> known = [player, .. gameData.GetKnownRivals(player)];

			List<City> cities = Demographics.TopCities(gameData);
			for (int i = 0; i < cities.Count; i++) {
				ShowCity(cities[i], known.Contains(cities[i].owner), CityTop + i * CityHeight);
			}

			AddLabel(_content, Tr("Value"), 720, 88, 157, 66, 17);
			AddLabel(_content, Tr("Rank"), 877, 88, 104, 66, 17);
			int y = RowTop;
			foreach (Demographics.Entry entry in Demographics.For(gameData, player)) {
				AddLabel(_content, NameOf(entry.Measure), 538, y, 180, RowHeight, 13, HorizontalAlignment.Left);
				AddLabel(_content, Format(entry), 720, y, 157, RowHeight, 15);
				AddLabel(_content, entry.Rank.ToString(), 877, y, 104, RowHeight, 16);
				y += RowHeight;
			}
		});
	}

	private void ShowCity(City city, bool known, int top) {
		string owner = known ? TrName(city.owner.civilization.name) : Tr("Unknown civilization");
		AddLabel(_content, city.name, CityLeft + 8, top + 14, 166, 30, 18);
		AddLabel(_content, owner, CityLeft + 8, top + 44, 166, 24, 14);
		AddLabel(_content, TrFormat("Size: {0}", city.residents.Count), CityLeft + 8, top + 66, 166, 22, 13);
		AddLabel(_content, TrFormat("Culture: {0}", city.GetCulture()), CityLeft + 8, top + 86, 166, 22, 13);

		List<Building> wonders = city.constructed_buildings.Select(b => b.building).Where(b => b.IsGreatWonder()).ToList();
		for (int i = 0; i < Math.Min(wonders.Count, WonderColumns * WonderRows); i++) {
			Building wonder = wonders[i];
			var icon = CityArt.Picture(_content, TextureLoader.Load("building_icons.small", wonder, useCache: true),
				new(WondersLeft + i % WonderColumns * WonderCell + 1, top + 13 + i / WonderColumns * WonderCell), new(31, 31));
			icon.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
			icon.MouseFilter = MouseFilterEnum.Pass;
			icon.TooltipText = TrName(wonder.name);
		}
	}

	private static string NameOf(Demographics.Measure measure) => measure switch {
		Demographics.Measure.ApprovalRating => Localization.Tr("Approval Rating"),
		Demographics.Measure.Population => Localization.Tr("Population"),
		Demographics.Measure.GrossNationalProduct => Localization.Tr("GNP"),
		Demographics.Measure.ManufacturedGoods => Localization.Tr("Mfg. Goods"),
		Demographics.Measure.LandArea => Localization.Tr("Land Area"),
		Demographics.Measure.Literacy => Localization.Tr("Literacy"),
		Demographics.Measure.Disease => Localization.Tr("Disease"),
		Demographics.Measure.Pollution => Localization.Tr("Pollution"),
		Demographics.Measure.LifeExpectancy => Localization.Tr("Life Expectancy"),
		Demographics.Measure.FamilySize => Localization.Tr("Family Size"),
		Demographics.Measure.MilitaryService => Localization.Tr("Military Service"),
		Demographics.Measure.AnnualIncome => Localization.Tr("Annual Income"),
		Demographics.Measure.Productivity => Localization.Tr("Productivity"),
		_ => measure.ToString(),
	};

	private static string Format(Demographics.Entry entry) {
		// Thin groups of digits read the same in every language we have.
		string Number(string format) => entry.Value.ToString(format, CultureInfo.InvariantCulture).Replace(',', '\u00a0');
		return entry.Measure switch {
			Demographics.Measure.ApprovalRating or Demographics.Measure.Literacy or Demographics.Measure.Disease => Number("0") + "%",
			Demographics.Measure.GrossNationalProduct => TrFormat("{0} million", Number("N0")),
			Demographics.Measure.ManufacturedGoods => TrFormat("{0} megatons", Number("N0")),
			Demographics.Measure.LandArea => TrFormat("{0} sq. miles", Number("N0")),
			Demographics.Measure.Pollution => TrFormat("{0} tons", Number("N0")),
			Demographics.Measure.LifeExpectancy or Demographics.Measure.MilitaryService => TrFormat("{0} years", Number("0.#")),
			Demographics.Measure.FamilySize => TrFormat("{0} children", Number("0.#")),
			_ => Number("N0"),
		};
	}

	private static void AddLabel(Control parent, string text, int x, int y, int width, int height, int size,
			HorizontalAlignment align = HorizontalAlignment.Center) {
		Label label = CityArt.Caption(parent, text, new(x, y), new(width, height), size);
		label.HorizontalAlignment = align;
		label.AddThemeColorOverride("font_color", Ink);
	}
}
