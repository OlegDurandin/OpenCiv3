using C7GameData;
using Godot;
using System.Collections.Generic;
using System.Linq;
using static Localization;

public partial class DomesticAdvisor {
	private Button scienceDown, scienceUp, luxuryDown, luxuryUp, government, alerts, towns, accounts;
	private Label taxShare;
	private readonly List<Button> headings = new();
	private readonly List<CityReport> reports = new();
	private bool accountView, alertsOnly, descending;
	private int sortColumn;

	// Take a snapshot under the game lock. Changing the sort, view or filter
	// should neither recalculate city yields nor reorder the player's cities.
	private record CityReport(City City, string Name, string Alert, string[] Town, int?[] TownRank,
		string[] Account, int?[] AccountRank);

	private static Button BudgetButton(Control parent, string title, int x, int y, int width, System.Action action) {
		var button = new Button {
			Position = new(x, y), Size = new(width, 46), Text = title, FocusMode = FocusModeEnum.None,
			ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled" }) {
			bool active = state.EndsWith("pressed");
			var style = new StyleBoxFlat {
				BgColor = new(active ? "155635" : state == "hover" ? "f2dfb6" : "fff1cf"), BorderColor = new("947349")
			};
			style.SetBorderWidthAll(1);
			button.AddThemeStyleboxOverride(state, style);
			button.AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color",
				active ? Colors.White : new(state == "disabled" ? "907d62" : "392610"));
		}
		button.AddThemeFontSizeOverride("font_size", title is "+" or "−" ? 24 : 15);
		button.Pressed += action;
		parent.AddChild(button);
		return button;
	}

	private void CreateTouchBudget() {
		Panel Paper(int x, int y, int w, int h) {
			var panel = new Panel { Position = new(x, y), Size = new(w, h) };
			var edge = new StyleBoxFlat { BgColor = new("fff1d2"), BorderColor = new("886639") };
			edge.SetBorderWidthAll(2);
			panel.AddThemeStyleboxOverride("panel", edge);
			background.AddChild(panel);
			return panel;
		}
		void Place(Control parent, Label label, int x, int y, int w, int h, int font = 15) {
			if (label.GetParent() == null) parent.AddChild(label);
			else if (label.GetParent() != parent) label.Reparent(parent, false);
			label.LabelSettings = null;
			label.Position = new(x, y);
			label.ClipText = true;
			label.Size = new(w, h);
			label.VerticalAlignment = VerticalAlignment.Center;
			label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
			label.AddThemeFontSizeOverride("font_size", font);
			label.AddThemeConstantOverride("line_spacing", 0);
			label.AddThemeColorOverride("font_color", new("392610"));
			label.Show();
		}
		var budget = Paper(24, 66, 774, 169);
		Place(budget, incomeSummary, 14, 5, 202, 25, 16);
		Place(budget, incomeDetails, 14, 33, 202, 92, 14);
		Place(budget, expenseSummary, 226, 5, 216, 25, 16);
		Place(budget, expenseDetails, 226, 30, 216, 134, 14);
		Place(budget, sumSummary, 14, 128, 209, 30, 16);
		taxShare = new Label();
		Place(budget, taxShare, 453, 3, 309, 25);
		Place(budget, scienceSliderLabel, 505, 31, 205, 46, 16);
		Place(budget, luxurySliderLabel, 505, 82, 205, 46, 16);
		scienceSliderLabel.HorizontalAlignment = luxurySliderLabel.HorizontalAlignment = HorizontalAlignment.Center;
		scienceDown = BudgetButton(budget, "−", 452, 31, 48, LessScience);
		scienceUp = BudgetButton(budget, "+", 715, 31, 48, MoreScience);
		luxuryDown = BudgetButton(budget, "−", 452, 82, 48, LessLuxury);
		luxuryUp = BudgetButton(budget, "+", 715, 82, 48, MoreLuxury);
		Place(budget, scienceStatus, 452, 132, 311, 29);
		Place(background, DialogBoxAdvise, 816, 119, 182, 47);
		DialogBoxAdvise.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		Place(background, treasury, 816, 169, 182, 58, 16);
		treasury.AutowrapMode = TextServer.AutowrapMode.WordSmart;

		var report = Paper(24, 243, 976, 456);
		var scroll = cityListContainer.GetParent<ScrollContainer>();
		scroll.Reparent(report, false);
		scroll.Position = new(8, 60);
		scroll.Size = new(960, 387);
		scroll.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
		scroll.Show();
		cityListContainer.AddThemeConstantOverride("separation", 1);

		towns = BudgetButton(background, Tr("Cities"), 26, 709, 132, () => SwitchReport(false));
		accounts = BudgetButton(background, Tr("City finances"), 164, 709, 158, () => SwitchReport(true));
		alerts = BudgetButton(background, "", 328, 709, 174, () => {
			alertsOnly = alerts.ButtonPressed;
			ShowCityRows();
		});
		towns.ToggleMode = accounts.ToggleMode = alerts.ToggleMode = true;
		government = BudgetButton(background, "", 520, 709, 202, ChangeGovernments);
		mobilization.Position = new(728, 709);
		mobilization.Size = new(204, 46);
		mobilization.ClipText = true;
	}

	private void ShowTouchBudget(GameData data, bool keepPlace, int net) {
		var player = playerController;
		scienceSliderLabel.Text = TrFormat("Science {0}%", player.scienceRate * 10);
		luxurySliderLabel.Text = TrFormat("Entertainment {0}%", player.luxuryRate * 10);
		taxShare.Text = TrFormat("Taxes {0}%", player.taxRate * 10);
		scienceDown.Disabled = player.scienceRate <= player.minScienceRate;
		scienceUp.Disabled = player.scienceRate >= player.maxScienceRate;
		luxuryDown.Disabled = player.luxuryRate <= player.minLuxuryRate;
		luxuryUp.Disabled = player.luxuryRate >= player.maxLuxuryRate;
		sumSummary.AddThemeColorOverride("font_color", new(net < 0 ? "952c16" : "155635"));
		bool anarchy = player.government.transitionType;
		government.Disabled = data.observerMode;
		string action = GovernmentNotices.CanStart(data, player)
			? Tr("Change government") : Tr("Government Types");
		government.Text = anarchy && !GovernmentNotices.MustChoose(data, player)
			? TrFormat("Anarchy · Turns left: {0}", player.inAnarchyUntilTurn - data.turn)
			: (anarchy ? Tr("Select government") : action) + "  ›\n" + governmentLabel.Text;
		bool shortfall = net < 0 && (long)player.gold + net < 0;
		treasury.AddThemeColorOverride("font_color", new(shortfall ? "952c16" : "392610"));
		if (!player.government.transitionType || player.inAnarchyUntilTurn <= data.turn)
			DialogBoxAdvise.Text = shortfall ? Tr("Shortfall next turn") : Tr("Economy");

		reports.Clear();
		foreach (var city in player.cities) reports.Add(ReadCity(data, city));
		int count = reports.Count(r => r.Alert != "");
		alerts.Text = $"{Tr("Alerts")} · {count}";
		if (!keepPlace) alertsOnly = false;
		alerts.SetPressedNoSignal(alertsOnly);
		if (headings.Count == 0) SwitchReport(accountView);
		else ShowCityRows();
	}

	private CityReport ReadCity(GameData data, City city) {
		var state = new TouchCityStatus(data, city);
		var problems = new List<string>();
		if (state.Disorder) problems.Add(Tr("Civil Disorder!"));
		else if (state.DisorderRisk) problems.Add(Tr("Unrest risk"));
		if (state.Resistance) problems.Add(Tr("Resistance"));
		if (state.GrowthState == TouchCityStatus.Growth.Hunger) problems.Add(Tr("Starving!"));

		string item = city.itemBeingProduced switch {
			null => Tr("No project"),
			Inflow { name: "Wealth" } => Tr("Produce wealth"),
			_ => TrName(city.itemBeingProduced.name)
		};
		if (city.itemBeingProduced != null)
			item += "\n" + (state.ProductionTurns is int turns ? TrPlural("{0} turn", "{0} turns", turns)
				: city.itemBeingProduced is Inflow ? Tr("Continuous") : Tr("Paused"));

		var commerce = city.CurrentCommerceYield();
		int[] amounts = [commerce.taxes + commerce.wealth, commerce.beakers, commerce.happiness, commerce.corrupted, city.MaintenanceCosts()];
		int size = city.residents.Count, food = city.FoodGrowthPerTurn();
		var shields = city.CurrentProductionYield();
		string output = shields.corrupt > 0 ? $"{shields.useful} (−{shields.corrupt})" : shields.useful.ToString();
		string mood = TrFormat("Happy {0} · Unhappy {1}", state.Happy, state.Unhappy);
		return new(city, city.name, string.Join(" · ", problems),
			[size.ToString(), food.ToString("+0;-0;0"), output, mood, item],
			[size, food, shields.useful, state.Happy - state.Unhappy, state.ProductionTurns],
			amounts.Select(n => n.ToString()).ToArray(), amounts.Select(n => (int?)n).ToArray());
	}

	private int[] Widths => accountView ? [218, 112, 121, 160, 159, 156] : [218, 117, 95, 140, 180, 176];

	private void SwitchReport(bool finances) {
		if (accountView == finances && headings.Count > 0) {
			(finances ? accounts : towns).SetPressedNoSignal(true);
			return;
		}
		if (accountView != finances) {
			sortColumn = 0;
			descending = false;
		}
		accountView = finances;
		towns.SetPressedNoSignal(!finances);
		accounts.SetPressedNoSignal(finances);
		foreach (var button in headings) button.QueueFree();
		headings.Clear();
		var panel = cityListContainer.GetParent().GetParent<Panel>();
		int[] widths = Widths;
		int x = 8;
		for (int i = 0; i < widths.Length; i++) {
			int index = i;
			var heading = BudgetButton(panel, "", x, 7, widths[i], () => {
				descending = sortColumn == index ? !descending : index != 0 && (accountView || index != 5);
				sortColumn = index;
				ShowCityRows();
			});
			heading.ToggleMode = true;
			headings.Add(heading);
			x += widths[i] + 3;
		}
		ShowCityRows();
	}

	private void ShowCityRows() {
		string[] titles = accountView
			? [Tr("City"), Tr("Gold"), Tr("Science"), Tr("Entertainment"), Tr("Corruption"), Tr("Maintenance")]
			: [Tr("City"), Tr("Population"), Tr("Food"), Tr("Shields (loss)"), Tr("Mood"), Tr("Production")];
		for (int i = 0; i < headings.Count; i++) {
			headings[i].Text = titles[i] + (i == sortColumn ? descending ? "  ↓" : "  ↑" : "");
			headings[i].SetPressedNoSignal(i == sortColumn);
		}
		foreach (var child in cityListContainer.GetChildren()) {
			cityListContainer.RemoveChild(child);
			child.QueueFree();
		}
		var rows = reports.Where(r => !alertsOnly || r.Alert != "");
		int? Rank(CityReport row) => (accountView ? row.AccountRank : row.TownRank)[sortColumn - 1];
		// Paused and continuous projects have no completion date. Keep them last in both directions.
		if (sortColumn == 0) rows = descending ? rows.OrderByDescending(r => r.Name) : rows.OrderBy(r => r.Name);
		else rows = rows.OrderBy(r => !Rank(r).HasValue).ThenBy(r => descending ? -Rank(r) : Rank(r)).ThenBy(r => r.Name);
		int[] widths = Widths;
		foreach (var row in rows) {
			var line = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
			line.AddThemeConstantOverride("separation", 3);
			cityListContainer.AddChild(line);
			bool warning = row.Alert.Length != 0;
			var city = new Button {
				Text = row.Name + "  ›" + (warning ? "\n" + row.Alert : ""),
				CustomMinimumSize = new(widths[0], 52), AutowrapMode = TextServer.AutowrapMode.WordSmart,
				FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Pass, Alignment = HorizontalAlignment.Left
			};
			city.AddThemeFontSizeOverride("font_size", 15);
			city.AddThemeColorOverride("font_color", new(warning ? "902610" : "075fa1"));
			city.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new("ffefc2"), ContentMarginLeft = 6 });
			city.Pressed += () => GetParent<Advisors>().VisitCity(row.City);
			line.AddChild(city);
			var stripe = new StyleBoxFlat { BgColor = new(cityListContainer.GetChildCount() % 2 == 1 ? "f2dfb6" : "fff1d2") };
			string[] values = accountView ? row.Account : row.Town;
			for (int i = 0; i < values.Length; i++) {
				var cell = new Label {
					Text = values[i], CustomMinimumSize = new(widths[i + 1], 0), SizeFlagsVertical = SizeFlags.Fill,
					AutowrapMode = TextServer.AutowrapMode.WordSmart, VerticalAlignment = VerticalAlignment.Center,
					HorizontalAlignment = HorizontalAlignment.Center
				};
				cell.AddThemeStyleboxOverride("normal", stripe);
				cell.AddThemeColorOverride("font_color", new("392610"));
				cell.AddThemeFontSizeOverride("font_size", 15);
				line.AddChild(cell);
			}
		}
		if (cityListContainer.GetChildCount() == 0) {
			var empty = new Label { Text = alertsOnly ? Tr("No city alerts") : Tr("No entries yet"),
				CustomMinimumSize = new(935, 58), HorizontalAlignment = HorizontalAlignment.Center };
			empty.AddThemeColorOverride("font_color", new("155635"));
			cityListContainer.AddChild(empty);
		}
		cityListContainer.GetParent<ScrollContainer>().ScrollVertical = 0;
	}
}
