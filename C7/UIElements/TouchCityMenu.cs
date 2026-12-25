using C7Engine;
using C7GameData;
using Godot;
using System;
using System.Linq;
using static Localization;
using Filter = TouchCityStatus.Filter;
using Growth = TouchCityStatus.Growth;

public partial class TouchCityMenu : TouchListMenu {
	private const int Column = 255;
	private const int Height = 74;
	private readonly TouchCityStatus[] cities;
	private TouchCityStatus[] shown;
	private readonly Bookmark bookmark;

	// Keep only navigation state between visits. Re-read all forecasts after
	// production or citizen changes, including while editing several cities.
	internal sealed class Bookmark {
		internal int Turn = -1;
		internal int Offset;
		internal Filter Filter;
	}

	internal static void ShowCities(Game game, Bookmark bookmark) {
		if (!game.CanInspectMap) return;
		var data = EngineStorage.gameData;
		var cities = game.controller.cities.Where(c => c.owner == game.controller)
			.Select(c => new TouchCityStatus(data, c))
			.OrderByDescending(c => c.Matches(Filter.Trouble))
			.ThenByDescending(c => c.City.IsCapital()).ToArray();
		if (cities.Length == 0) return;
		if (bookmark.Turn != data.turn || !cities.Any(c => c.Matches(bookmark.Filter))) {
			bookmark.Filter = Filter.All;
			bookmark.Offset = 0;
			bookmark.Turn = data.turn;
		}
		var menu = new TouchCityMenu(game, cities, bookmark);
		menu.ShowFilter(bookmark.Filter, bookmark.Offset);
	}

	private TouchCityMenu(Game game, TouchCityStatus[] cities, Bookmark bookmark) : base(game) {
		this.cities = cities;
		this.bookmark = bookmark;
		var tabs = NewBar(0);
		void AddFilter(Filter filter, string label) =>
			AddTab(tabs, label, cities.Count(c => c.Matches(filter)), bookmark.Filter == filter, () => ShowFilter(filter));
		AddFilter(Filter.All, Tr("All"));
		AddFilter(Filter.Trouble, Tr("Alerts"));
		AddFilter(Filter.GrowthLimit, Tr("Growth limit"));
		AddFilter(Filter.EmptyQueue, Tr("Empty queue"));

		var headings = NewBar(1);
		foreach (var title in new[] { Tr("City and growth"), Tr("Production queue") }) {
			var cell = new Label {
				Text = title, CustomMinimumSize = new Vector2(Column, 32),
				HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
				SizeFlagsHorizontal = SizeFlags.ExpandFill
			};
			cell.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color("e6d3a5") });
			cell.AddThemeColorOverride("font_color", new Color("513b1c"));
			cell.AddThemeFontSizeOverride("font_size", 15);
			headings.AddChild(cell);
		}
		BuildRows(cities.Length, 2 * Column, Height, CreateRow);
	}

	private void ShowFilter(Filter filter, int offset = 0) {
		bookmark.Filter = filter;
		bookmark.Offset = offset;
		shown = filter == Filter.All ? cities : cities.Where(c => c.Matches(filter)).ToArray();
		ShowRows(shown.Length, offset);
	}

	private void Visit(City city, bool orders) {
		bookmark.Offset = Offset;
		CloseAndDelete();
		if (!game.CanInspectMap || city.owner != game.controller || !game.controller.cities.Contains(city)
				|| city.location.cityAtTile != city) return;
		if (orders) game.ShowCityOrders(city);
		else game.ShowCityScreenForCity(EngineStorage.gameData, city);
	}

	private Action<int> CreateRow(Control line) {
		TouchCityStatus current = null;
		Button Cell(bool orders) {
			var cell = new Button {
				MouseFilter = MouseFilterEnum.Pass, Alignment = HorizontalAlignment.Left,
				Position = new Vector2(orders ? Column : 0, 0), Size = new Vector2(Column, Height),
				ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
			};
			line.AddChild(cell);
			cell.AddThemeFontSizeOverride("font_size", 15);
			foreach (string state in new[] { "normal", "hover", "pressed" }) {
				var style = (StyleBoxFlat)cell.GetThemeStylebox(state).Duplicate();
				style.BorderWidthBottom = 1;
				style.BorderWidthLeft = orders ? 1 : 0;
				style.BorderColor = new Color("d6c399");
				if (orders && state == "normal") style.BgColor = new Color("fbefd0");
				cell.AddThemeStyleboxOverride(state, style);
			}
			TouchCityStatus pressed = null;
			cell.ButtonDown += () => pressed = current;
			cell.Pressed += () => {
				if (pressed != null && pressed == current) Visit(current.City, orders);
			};
			return cell;
		}

		var city = Cell(false);
		var project = Cell(true);
		project.AddThemeColorOverride("font_color", new Color("075fa1"));
		return index => {
			if (current == shown[index]) return;
			current = shown[index];
			var town = current.City;
			string title = $"{town.residents.Count}  ·  {town.name}";
			if (town.IsCapital()) title = "★ " + title;
			string alert = current.Disorder ? Tr("Civil Disorder!") : "";
			if (current.Resistance) alert += (alert == "" ? "" : "  ") + Tr("Resistance");
			city.Text = title + "\n" + GrowthText(current) + (alert == "" ? "" : "\n" + alert);
			city.AddThemeColorOverride("font_color", new Color(current.Matches(Filter.Trouble) ? "95331c" : "352712"));
			string item = town.itemBeingProduced switch {
				null => Tr("No project"),
				Inflow { name: "Wealth" } => Tr("Produce wealth"),
				_ => TrName(town.itemBeingProduced.name)
			};
			string time = current.ProductionTurns is int turns ? TrPlural("Complete in {0} turn", "Complete in {0} turns", turns)
				: town.itemBeingProduced is Inflow ? Tr("Continuous") : Tr("Paused");
			project.Text = item + "\n" + time;
			if (town.itemBeingProduced is not Inflow) project.Text += "\n" + TrFormat("Queued: {0}", current.Queued);
		};
	}

	private string GrowthText(TouchCityStatus city) => city.GrowthState switch {
		Growth.Hunger => Tr("Starving!"),
		Growth.Stable => Tr("Not growing."),
		Growth.Aqueduct => Tr("Needs aqueduct."),
		Growth.Hospital => Tr("Needs hospital."),
		_ => TrPlural("Growth in {0} turn.", "Growth in {0} turns.", city.GrowthTurns)
	};
}
