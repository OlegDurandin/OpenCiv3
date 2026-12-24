using System;
using System.Collections.Generic;
using Godot;
using C7GameData;
using static Localization;

[Tool]
[GlobalClass]
public partial class ProductionMenu : Civ3TextureRect {
	private readonly Dictionary<TreeItem, IProducible> options = new();
	private Tree choices;
	private Tree orders;
	private Label current;
	private Label hint;
	private Button append;
	private Button load;
	private Button up;
	private Button down;
	private Button remove;
	private OptionButton governor;
	private City city;
	private GameData game;
	private Action refresh;
	private static readonly Color Ink = new("362811");

	public override void _Ready() {
		if (Engine.IsEditorHint()) return;
		Texture = TextureLoader.Load("city_screen.production_queue");
		ExpandMode = ExpandModeEnum.IgnoreSize;
		Position = new Vector2(492, 89);
		Size = new Vector2(524, 416);
		MouseFilter = MouseFilterEnum.Stop;
		ZIndex = 1;
		Theme = new Theme { DefaultFont = GD.Load<FontFile>("res://Fonts/NotoSans-Regular.ttf"), DefaultFontSize = 13 };
		VisibilityChanged += () => {
			if (Visible && city != null) {
				RefreshChoices();
				RefreshQueue();
			}
		};

		Title(Tr("Build options"), 12, 9, 146);
		append = Command(Tr("+ Queue"), 162, 8, 97, null);
		append.ToggleMode = true;
		Title(Tr("Production queue"), 272, 9, 198);
		Command("×", 478, 8, 34, Hide);
		choices = ListAt(12, 41, 247, 295);
		choices.Columns = 2;
		choices.SetColumnExpand(1, false);
		choices.SetColumnCustomMinimumWidth(1, 38);
		choices.ItemSelected += Choose;
		current = Title("", 272, 40, 240);
		orders = ListAt(271, 69, 241, 161);
		orders.ItemSelected += UpdateButtons;
		up = Command("↑", 271, 236, 48, () => Edit(-1));
		down = Command("↓", 324, 236, 48, () => Edit(1));
		remove = Command(Tr("Remove order"), 377, 236, 135, () => Edit(0));
		Command(Tr("Save plan"), 271, 270, 118, SavePlan).TooltipText = "Shift + Q";
		load = Command(Tr("Load plan"), 394, 270, 118, LoadPlan);
		load.TooltipText = "Q";
		Title(Tr("Governor"), 271, 306, 106);
		governor = new OptionButton { FitToLongestItem = false };
		Style(governor, 375, 305, 137);
		foreach (string label in new[] { Tr("Manual control"), Tr("Balanced city"), Tr("City growth"), Tr("Shields"), Tr("Trade income") })
			governor.AddItem(label);
		governor.ItemSelected += index => {
			city.SetGovernor(game, (GovernorFocus)index);
			refresh();
			hint.Text = Tr("The governor assigns citizens each turn. Your queue comes first.");
			if (city.Governor == GovernorFocus.Manual) ShowHint();
		};
		hint = Title("", 12, 345, 500);
		hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		hint.Size = new Vector2(500, 60);
	}

	private Label Title(string text, int x, int y, int width) {
		var label = new Label { Text = text, Position = new(x, y), Size = new(width, 26),
			VerticalAlignment = VerticalAlignment.Center, ClipText = true };
		label.AddThemeColorOverride("font_color", Ink);
		AddChild(label);
		return label;
	}

	private static StyleBoxFlat Box(string fill) {
		var box = new StyleBoxFlat { BgColor = new Color(fill), BorderColor = new Color("8c794f") };
		box.SetBorderWidthAll(1);
		box.SetContentMarginAll(3);
		return box;
	}

	private void Style(Button b, int x, int y, int width) {
		AddChild(b);
		b.Position = new(x, y);
		b.Size = new(width, 27);
		b.FocusMode = FocusModeEnum.None;
		b.AddThemeStyleboxOverride("normal", Box("eee2c2"));
		b.AddThemeStyleboxOverride("hover", Box("fff4d0"));
		b.AddThemeStyleboxOverride("pressed", Box("a4d8cf"));
		b.AddThemeStyleboxOverride("disabled", Box("d4c9ad"));
		foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color" })
			b.AddThemeColorOverride(state, Ink);
		b.AddThemeColorOverride("font_disabled_color", new Color("786f5c"));
	}

	private Button Command(string text, int x, int y, int width, Action action) {
		var button = new Button { Text = text };
		Style(button, x, y, width);
		if (action != null) button.Pressed += action;
		return button;
	}

	private Tree ListAt(int x, int y, int width, int height) {
		var tree = new Tree { Position = new(x, y), Size = new(width, height), HideRoot = true,
			SelectMode = Tree.SelectModeEnum.Row, AllowReselect = true };
		tree.AddThemeStyleboxOverride("panel", Box("fff6dfcf"));
		tree.AddThemeStyleboxOverride("selected", Box("abdbd7"));
		tree.AddThemeStyleboxOverride("selected_focus", Box("abdbd7"));
		tree.AddThemeColorOverride("font_color", Ink);
		tree.AddThemeColorOverride("font_selected_color", Ink);
		AddChild(tree);
		return tree;
	}

	public void AddItems(GameData gameData, City selectedCity, Action changed) {
		if (city != selectedCity) append.ButtonPressed = false;
		city = selectedCity;
		game = gameData;
		refresh = changed;
		if (Visible) {
			RefreshChoices();
			RefreshQueue();
		}
	}

	private void RefreshChoices() {
		// Population buttons are rebuilt whenever the governor reassigns workers.
		MoveToFront();
		options.Clear();
		choices.Clear();
		var root = choices.CreateItem();
		foreach (var item in city.ListProductionOptions(game)) {
			var row = choices.CreateItem(root);
			string stats = item is UnitPrototype u ? $"  {u.attack}{(u.bombard > 0 ? $"({u.bombard})" : "")}.{u.defense}.{u.movement}" : "";
			row.SetText(0, TrName(item.name) + stats);
			row.SetIcon(0, RightClickChooseProductionMenu.GetProducibleIcon(item, city.owner));
			row.SetIconMaxWidth(0, 32);
			row.SetCustomMinimumHeight(34);
			row.SetAutowrapMode(0, TextServer.AutowrapMode.WordSmart);
			int time = city.TurnsToProduce(item);
			row.SetText(1, item is Inflow || time == int.MaxValue ? "–" : Math.Max(1, time).ToString());
			row.SetTooltipText(1, TrPlural("{0} turn", "{0} turns", time));
			if (item is UnitPrototype { isArmy: true } && !MapUnit.CanSupportAnotherArmy(city.owner)) {
				row.SetTooltipText(0, Tr("We do not have enough cities to support another army."));
				row.SetCustomColor(0, new Color("786f5c"));
			}
			options[row] = item;
		}
	}

	private void ShowHint() {
		hint.Text = Tr("Click to replace the current project. Shift + click adds an order. Save a plan to reuse it in another city.");
	}

	private void RefreshQueue(int select = -1) {
		current.Text = TrFormat("Current project — {0}", TrName(city.itemBeingProduced.name));
		current.TooltipText = current.Text;
		governor.Select((int)city.Governor);
		load.Disabled = city.owner.productionPlan.Count == 0;
		orders.Clear();
		var root = orders.CreateItem();
		for (int i = 0; i < city.ProductionQueue.Count; ++i) {
			var row = orders.CreateItem(root);
			row.SetText(0, $"{i + 1}. {TrName(city.ProductionQueue[i].name)}");
			row.SetCustomMinimumHeight(23);
			if (i == select) row.Select(0);
		}
		if (orders.GetSelected() is TreeItem selected) orders.ScrollToItem(selected);
		UpdateButtons();
		ShowHint();
	}

	private void UpdateButtons() {
		int i = orders.GetSelected()?.GetIndex() ?? -1;
		remove.Disabled = i < 0;
		up.Disabled = i <= 0 || city.ProductionQueue[i] is Inflow;
		down.Disabled = i < 0 || i + 1 >= city.ProductionQueue.Count || city.ProductionQueue[i + 1] is Inflow;
	}

	private void Edit(int offset) {
		int i = orders.GetSelected()?.GetIndex() ?? -1;
		if (i < 0) return;
		if (offset == 0) city.RemoveOrder(i);
		else city.MoveOrder(i, offset);
		RefreshQueue(Math.Min(i + offset, city.ProductionQueue.Count - 1));
	}

	private void Choose() {
		if (choices.GetSelected() is not TreeItem row || !options.TryGetValue(row, out var item)) return;
		if (append.ButtonPressed || Input.IsKeyPressed(Key.Shift)) {
			var previous = city.itemBeingProduced;
			if (!city.QueueProduction(game, item)) {
				hint.Text = Tr("Cannot add this order. Buildings cannot repeat and continuous projects must come last.");
				return;
			}
			if (previous == city.itemBeingProduced) {
				RefreshQueue(city.ProductionQueue.Count - 1);
				return;
			}
		} else {
			city.SetItemBeingProduced(item);
		}
		// Wait for Tree to finish dispatching selection before replacing its rows.
		Callable.From(refresh).CallDeferred();
	}

	private void SavePlan() {
		city.SaveProductionPlan();
		load.Disabled = false;
		hint.Text = Tr("Saved the current project and queue for use in other cities.");
	}

	private void LoadPlan() {
		if (city.ApplyProductionPlan(game)) refresh();
		else hint.Text = Tr("No projects in this plan are available here.");
	}

	public override void _Input(InputEvent e) {
		if (!IsVisibleInTree() || e is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Q } key
				|| key.AltPressed || key.MetaPressed || key.CtrlPressed) return;
		if (key.ShiftPressed) SavePlan();
		else LoadPlan();
		GetViewport().SetInputAsHandled();
	}
}
