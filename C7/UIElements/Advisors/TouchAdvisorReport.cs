using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using static Localization;

// Snapshot the values while the advisor holds the game data lock. Sorting
// afterwards only touches the displayed rows, never the player's lists.
internal partial class TouchAdvisorReport : Panel {
	private record Row(string Name, string Left, string Right, int LeftValue, int RightValue, System.Action Open);
	private int column;
	private bool reverse;
	private ScrollContainer body;

	// The desktop advisors' speech bubble holds a single line by default.
	private static void FitAdvice(Label advice) {
		advice.Size = new(185, 110);
		advice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		advice.AddThemeFontSizeOverride("font_size", 14);
		advice.ClipText = true;
	}

	internal static void Trade(Advisors host, Control parent, Label advice, GameData data, Player player) {
		var trade = data.GetTradeNetwork();
		var rows = new List<Row>();
		foreach (var city in player.cities) {
			var resources = trade.GetResourcesAvailableToCity(player, city);
			string[] Names(ResourceCategory kind) => resources.Where(r => r.Value > 0 && r.Key.Category == kind)
				.Select(r => TrName(r.Key.Name)).OrderBy(n => n).ToArray();
			var strategic = Names(ResourceCategory.STRATEGIC);
			var luxuries = Names(ResourceCategory.LUXURY);
			rows.Add(new(city.name, string.Join(", ", strategic), string.Join(", ", luxuries), strategic.Length, luxuries.Length, () => host.VisitCity(city)));
		}
		FitAdvice(advice);
		advice.Text = Localization.Tr("Resources available to each city. Tap a column to sort by count.");
		ShowRows(host, parent, Localization.Tr("City"), Localization.Tr("Strategic Resources"), Localization.Tr("Luxury Resources"), rows, 0);
	}

	internal static void Cultural(Advisors host, Control parent, Label advice, Player player) {
		var rows = new List<Row>();
		foreach (var city in player.cities) {
			int culture = city.GetCulture(), rate = city.GetCulturePerTurn();
			long threshold = (long)System.Math.Pow(10, city.GetBorderExpansionLevel());
			rows.Add(new(city.name, $"{culture} / {threshold}", rate.ToString("+0;-0;0"), culture, rate, () => host.VisitCity(city)));
		}
		FitAdvice(advice);
		advice.Text = TrFormat("Culture {0} (+{1})", CultureFlip.TotalCulture(player), rows.Sum(r => r.RightValue));
		ShowRows(host, parent, Localization.Tr("City"), Localization.Tr("Culture / next border"), Localization.Tr("Per turn"), rows, 1);
	}

	// Our army next to what we can see of a rival's.
	internal static void Military(Advisors host, Control parent, Player player, Player rival, int total, int allowed) {
		var ours = player.units.Where(u => TouchRoster.Listed(player, u)).ToLookup(u => u.unitType);
		bool sees = rival != null && MilitaryReport.SeesUnits(player, rival);
		var theirs = sees ? MilitaryReport.Forces(player, rival).ToDictionary(f => f.Type, f => f.Units.Count) : [];
		var rows = ours.Select(g => g.Key).Union(theirs.Keys).Select(type => {
			int count = ours[type].Count(), ready = ours[type].Count(TouchRoster.Ready), enemy = theirs.GetValueOrDefault(type);
			return new Row(TrName(type.name), count == 0 ? "" : TrFormat("{0} (ready: {1})", count, ready),
				enemy == 0 ? "" : enemy.ToString(), count, enemy, count == 0 ? null : () => host.VisitUnits(type));
		}).ToList();
		string footer = TrFormat("Units for support: {0}   ·   Free support: {1}", total, allowed);
		if (rival != null && !sees) footer = Localization.Tr("We only learn of other armies in war, or from a spy.") + "\n" + footer;
		ShowRows(host, parent, Localization.Tr("Unit type"), Localization.Tr("Our army"),
			rival == null ? "" : TrName(rival.civilization.name), rows, 1, footer);
	}

	private static void ShowRows(Advisors host, Control parent, string first, string second, string third, List<Row> rows,
			int initial, string footer = null) {
		int offset = 0;
		bool descending = initial != 0;
		if (parent.GetNodeOrNull<TouchAdvisorReport>("AdvisorReport") is { } old) {
			if (host.RestoringReport) {
				initial = old.column;
				descending = old.reverse;
				offset = old.body.ScrollVertical;
			}
			parent.RemoveChild(old);
			old.QueueFree();
		}
		var paper = new TouchAdvisorReport { Name = "AdvisorReport", Position = new(32, 82), Size = new(752, 614) };
		var edge = new StyleBoxFlat { BgColor = new("fff1d2"), BorderColor = new("846338") };
		edge.SetBorderWidthAll(2);
		paper.AddThemeStyleboxOverride("panel", edge);
		parent.AddChild(paper);
		var scroll = new ScrollContainer {
			Position = new(8, 64), Size = new(736, footer == null ? 540 : 496),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		paper.body = scroll;
		paper.AddChild(scroll);
		var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		list.AddThemeConstantOverride("separation", 1);
		scroll.AddChild(list);
		int[] widths = [212, 244, 244];
		string[] titles = [first, second, third];
		var buttons = new Button[3];
		int current = initial;
		void Sort() {
			paper.column = current;
			paper.reverse = descending;
			for (int i = 0; i < buttons.Length; i++)
				buttons[i].Text = titles[i] + (i == current ? descending ? "  ↓" : "  ↑" : "");
			foreach (var child in list.GetChildren()) {
				list.RemoveChild(child);
				child.QueueFree();
			}
			int Rank(Row row) => current == 1 ? row.LeftValue : row.RightValue;
			var ordered = current == 0 ? (descending ? rows.OrderByDescending(r => r.Name) : rows.OrderBy(r => r.Name))
				: (descending ? rows.OrderByDescending(Rank) : rows.OrderBy(Rank)).ThenBy(r => r.Name);
			foreach (var row in ordered) {
				var line = new HBoxContainer { CustomMinimumSize = new(0, 46) };
				line.AddThemeConstantOverride("separation", 8);
				list.AddChild(line);
				var link = new Button {
					Text = row.Open == null ? row.Name : row.Name + "  ›", Alignment = HorizontalAlignment.Left, FocusMode = FocusModeEnum.None,
					CustomMinimumSize = new(widths[0], 46), SizeFlagsVertical = SizeFlags.Fill,
					AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Pass
				};
				link.AddThemeFontSizeOverride("font_size", 16);
				link.AddThemeColorOverride("font_color", new("075fa1"));
				link.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new("ffefc2"), ContentMarginLeft = 6 });
				if (row.Open != null) link.Pressed += row.Open;
				line.AddChild(link);
				string[] cells = [row.Name, row.Left, row.Right];
				for (int i = 1; i < cells.Length; i++) {
					var text = new Label {
						Text = cells[i].Length > 0 ? cells[i] : "—", CustomMinimumSize = new(widths[i], 0),
						AutowrapMode = TextServer.AutowrapMode.WordSmart, VerticalAlignment = VerticalAlignment.Center,
						SizeFlagsVertical = Control.SizeFlags.Fill, HorizontalAlignment = HorizontalAlignment.Center
					};
					var stripe = new StyleBoxFlat { BgColor = new(list.GetChildCount() % 2 == 1 ? "f2dfb6" : "fff1d2") };
					stripe.SetContentMarginAll(6);
					text.AddThemeStyleboxOverride("normal", stripe);
					text.AddThemeFontSizeOverride("font_size", 16);
					text.AddThemeColorOverride("font_color", new("392610"));
					line.AddChild(text);
				}
			}
			scroll.ScrollVertical = 0;
		}
		int x = 8;
		for (int i = 0; i < buttons.Length; i++) {
			int index = i;
			var button = buttons[i] = new Button {
				Position = new(x, 8), Size = new(widths[i], 48), FocusMode = Control.FocusModeEnum.None,
				AutowrapMode = TextServer.AutowrapMode.WordSmart
			};
			button.AddThemeFontSizeOverride("font_size", 15);
			button.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new("155635") });
			button.AddThemeColorOverride("font_color", Colors.White);
			button.Pressed += () => {
				descending = index == current ? !descending : index != 0;
				current = index;
				Sort();
			};
			paper.AddChild(button);
			x += widths[i] + 8;
		}
		if (rows.Count == 0 || footer != null) {
			var note = new Label {
				Text = rows.Count == 0 ? Localization.Tr("No entries yet") : footer,
				Position = new(8, rows.Count == 0 ? 92 : 564), Size = new(736, 42),
				HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
			};
			note.AddThemeColorOverride("font_color", new("513b1c"));
			paper.AddChild(note);
		}
		Sort();
		if (offset > 0) scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, offset);
	}
}
