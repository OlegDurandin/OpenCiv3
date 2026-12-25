using C7Engine;
using C7GameData;
using C7GameData.Save;
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Localization;
using Mode = TouchProductionBatch.Mode;
using Block = TouchProductionBatch.Block;

public partial class TouchProductionMenu : TouchListMenu {
	private const int Width = 510;
	private const int Height = 54;
	private readonly TouchCityMenu.Bookmark bookmark;
	private readonly City[] cities;
	private readonly Player owner;
	private readonly HBoxContainer options;
	private readonly Button confirm;
	private readonly Label heading;
	private readonly List<Entry> entries = [];
	private readonly List<ProductionOrder> projects;
	private readonly Dictionary<int, TouchProductionTemplate> slots = [];
	private record Entry(string Text, Action Select = null, bool Warning = false);
	private enum Page { All, Units, Buildings, Templates }
	private Page page;
	private int projectOffset;
	private Action goBack, accept;

	internal static void ShowProjects(Game game, TouchCityMenu.Bookmark bookmark, City[] cities) {
		if (!TouchUI.Enabled || !game.CanInspectMap || cities.Length == 0) return;
		var menu = new TouchProductionMenu(game, bookmark, cities);
		menu.Projects();
	}

	private TouchProductionMenu(Game game, TouchCityMenu.Bookmark bookmark, City[] cities) : base(game) {
		this.bookmark = bookmark;
		this.cities = cities;
		owner = game.controller;
		var data = EngineStorage.gameData;
		projects = cities.SelectMany(c => c.ListProductionOptions(data)).Select(ProductionOrder.From)
			.Distinct().OrderByDescending(p => p.Type).ThenBy(p => Title(p)).ToList();
		for (int i = 1; i <= 3; i++) slots[i] = TouchProductionTemplate.Read(PathFor(i));

		heading = new Label {
			CustomMinimumSize = new Vector2(Width, 38), ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill,
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
		};
		heading.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color("e6d3a5") });
		heading.AddThemeColorOverride("font_color", new Color("513b1c"));
		NewBar(0).AddChild(heading);
		options = NewBar(1);
		Command(footer, Tr("Back"), () => goBack());
		confirm = Command(footer, "", null);
		confirm.Pressed += () => { if (game.CanInspectMap) accept?.Invoke(); };
		confirm.AddThemeColorOverride("font_color", new Color("075fa1"));
		BuildRows(int.MaxValue, Width, Height, CreateRow);
	}

	private Action<int> CreateRow(Control line) {
		var button = new Button {
			Size = new Vector2(Width, Height), MouseFilter = MouseFilterEnum.Pass,
			Alignment = HorizontalAlignment.Left, ClipText = true,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		line.AddChild(button);
		var style = (StyleBoxFlat)button.GetThemeStylebox("normal").Duplicate();
		style.BorderWidthBottom = 1;
		style.BorderColor = new Color("d6c399");
		button.AddThemeStyleboxOverride("normal", style);
		button.AddThemeStyleboxOverride("disabled", style);
		Entry current = null, pressed = null;
		button.ButtonDown += () => pressed = current;
		button.Pressed += () => {
			if (ReferenceEquals(pressed, current) && game.CanInspectMap) current?.Select?.Invoke();
		};
		return index => {
			if (ReferenceEquals(current, entries[index])) return;
			current = entries[index];
			button.Text = current.Text;
			button.Disabled = current.Select == null;
			button.AddThemeColorOverride("font_disabled_color", new Color(current.Warning ? "95331c" : "185c50"));
		};
	}

	private void Begin(string title, Action previous, string action = null, Action apply = null) {
		heading.Text = title;
		entries.Clear();
		// The tapped tab must stay in the tree until Godot finishes dispatching the release.
		foreach (Control child in options.GetChildren()) {
			child.Hide();
			child.QueueFree();
		}
		goBack = previous;
		accept = apply;
		confirm.Visible = action != null;
		confirm.Text = action ?? "";
		confirm.Disabled = apply == null;
	}

	private void Option(string title, bool active, Action choose) {
		var button = Command(options, title, choose);
		button.ToggleMode = true;
		button.SetPressedNoSignal(active);
		button.AddThemeStyleboxOverride("hover_pressed", button.GetThemeStylebox("pressed"));
	}

	private void ReturnToCities(bool keepSelection) {
		CloseAndDelete();
		TouchCityMenu.ShowCities(game, bookmark, keepSelection ? cities : null);
	}

	private static string PathFor(int slot) => Path.Combine(GamePaths.WritableDir, $"production-{slot}.json");
	private static string Title(ProductionOrder order) =>
		order is { Type: ProducibleType.INFLOW, Name: "Wealth" } ? Localization.Tr("Produce wealth") : TrName(order.Name);

	private void Projects() {
		Begin(TrFormat("Selected cities: {0}", cities.Length), () => ReturnToCities(true));
		void Tab(Page target, string label) => Option(label, target == page, () => {
			page = target;
			projectOffset = 0;
			Projects();
		});
		Tab(Page.All, Tr("All"));
		Tab(Page.Units, Tr("Units"));
		Tab(Page.Buildings, Tr("Buildings"));
		Tab(Page.Templates, Tr("Templates"));

		void Choice(string title, ProductionOrder[] orders, bool template) {
			entries.Add(new(title + "   ›", () => {
				projectOffset = Offset;
				Preview(orders, template, Mode.Append);
			}));
		}
		if (page is Page.All or Page.Templates) {
			if (CopySources().Any())
				entries.Add(new(Tr("Copy a city's production plan") + "   ›", CopyCity));
			if (cities.Any(c => c.ProductionQueue.Count > 0))
				entries.Add(new(Tr("Clear future orders") + "   ›", () => Preview([], false, Mode.Pending)));
			if (cities.Length == 1 && cities[0].itemBeingProduced != null)
				entries.Add(new(TrFormat("Save queue as template · {0}", cities[0].name) + "   ›", SaveTemplate));
			else if (page == Page.Templates)
				entries.Add(new(Tr("Select one city to save its queue.")));
			if (owner.productionPlan.Count > 0) Choice(Tr("Saved game plan"), owner.productionPlan.ToArray(), true);
			foreach (var (slot, plan) in slots)
				if (plan != null) Choice(SlotName(slot) + "\n" + Summary(plan.Orders), plan.Orders, true);
		}
		foreach (var project in projects) {
			if (page == Page.All || (page == Page.Units && project.Type == ProducibleType.UNIT)
					|| (page == Page.Buildings && project.Type == ProducibleType.BUILDING))
				Choice(Title(project), [project], false);
		}
		if (entries.Count == 0) entries.Add(new(Tr("No project")));
		ShowRows(entries.Count, projectOffset);
	}

	private static string Summary(ProductionOrder[] orders) => string.Join(" → ", orders.Select(Title));
	private IEnumerable<City> CopySources() => owner.cities.Where(c => c.itemBeingProduced != null
		&& (cities.Length > 1 || c != cities[0]));

	private void CopyCity() {
		Begin(Tr("Copy a city's production plan"), Projects);
		foreach (var city in CopySources().OrderBy(c => c.name)) {
			var plan = TouchProductionBatch.Current(city).Select(ProductionOrder.From).ToArray();
			entries.Add(new(city.name + "   ›\n" + Summary(plan), () => Preview(plan, true, Mode.Append, city)));
		}
		ShowRows(entries.Count);
	}

	private string SlotName(int slot) => TrFormat("Template {0} · {1}", slot, slots[slot]?.City ?? Tr("Empty slot"));

	private void SaveTemplate() {
		var city = cities[0];
		var plan = new TouchProductionTemplate(city.name, TouchProductionBatch.Current(city).Select(ProductionOrder.From).ToArray());
		Begin(TrFormat("Save queue as template · {0}", city.name), Projects);
		foreach (int slot in slots.Keys) {
			var old = slots[slot];
			entries.Add(new(SlotName(slot) + (old == null ? "" : "\n" + Summary(old.Orders)), () => {
				Begin(SlotName(slot), SaveTemplate, old == null ? Tr("Save template") : Tr("Overwrite template"), () => {
					if (!plan.Write(PathFor(slot))) {
						heading.Text = Tr("Could not save template.");
						return;
					}
					slots[slot] = plan;
					page = Page.Templates;
					projectOffset = 0;
					Projects();
					heading.Text = TrFormat("Saved · {0}", SlotName(slot));
				});
				ShowOrders(plan.Orders);
				ShowRows(entries.Count);
			}));
		}
		ShowOrders(plan.Orders);
		ShowRows(entries.Count);
	}

	private void ShowOrders(ProductionOrder[] orders) {
		for (int i = 0; i < orders.Length; i++) entries.Add(new($"{i + 1}.  {Title(orders[i])}"));
	}

	private void Preview(ProductionOrder[] orders, bool template, Mode mode, City source = null) {
		var destinations = cities.Where(c => c != source).ToArray();
		var batch = new TouchProductionBatch(EngineStorage.gameData, owner, destinations, orders, mode);
		int ready = batch.Rows.Count(r => r.Reason == Block.None);
		Begin(TrFormat("Ready: {0} of {1}", ready, destinations.Length), source == null ? Projects : CopyCity, TrFormat("Apply ({0})", ready),
			ready == 0 ? null : () => {
				int changed = batch.Apply(EngineStorage.gameData, game.controller);
				new MsgShowTemporaryPopup(owner.id, TrFormat("Cities updated: {0} of {1}", changed, destinations.Length), destinations[0].location).send();
				ReturnToCities(false);
			});
		if (orders.Length > 0) {
			void Switch(Mode target) => Preview(orders, template, target, source);
			Option(Tr("+ Queue"), mode == Mode.Append, () => Switch(Mode.Append));
			Option(Tr("Future orders"), mode == Mode.Pending, () => Switch(Mode.Pending));
			Mode immediate = template ? Mode.Replace : Mode.Now;
			Option(template ? Tr("Replace queue") : Tr("Build now"), mode == immediate, () => Switch(immediate));
		}
		if (source != null) entries.Add(new(TrFormat("Source city (unchanged): {0}", source.name)));
		if (mode == Mode.Pending)
			entries.Add(new(orders.Length == 0 ? Tr("Clear future orders and keep current production.")
				: Tr("Replace future orders and keep current production."), Warning: true));
		if (mode == Mode.Replace || mode == Mode.Now && orders[0].Type == ProducibleType.INFLOW)
			entries.Add(new(Tr("Replaces current production and clears pending orders."), Warning: true));
		ShowOrders(orders);
		foreach (var row in batch.Rows.OrderBy(r => r.Reason == Block.None)) {
			string reason = row.Reason switch {
				Block.Unchanged => Tr("No change"),
				Block.Changed => Tr("City changed"),
				Block.Continuous => TrFormat("Continuous production · {0}", Title(new(ProducibleType.INFLOW, row.Project))),
				Block.Duplicate => TrFormat("Already ordered · {0}", TrName(row.Project)),
				Block.Exclusive => TrFormat("Only one city · {0}", TrName(row.Project)),
				Block.Unavailable => TrFormat("Unavailable · {0}", TrName(row.Project)),
				_ => null
			};
			if (reason != null) entries.Add(new("×  " + row.City.name + "\n" + reason, Warning: true));
			else {
				int queued = row.Before.Length - 1;
				string active = row.Before[0] == null ? Tr("No project") : Title(ProductionOrder.From(row.Before[0]));
				string change = mode == Mode.Pending || mode == Mode.Append && row.Before[0] != null
					? TrFormat("Queued: {0} → {1}", queued, mode == Mode.Pending ? orders.Length : queued + orders.Length)
					: active + " → " + Title(orders[0]);
				entries.Add(new("✓  " + row.City.name + "   ·   " + change));
			}
		}
		ShowRows(entries.Count);
	}
}
