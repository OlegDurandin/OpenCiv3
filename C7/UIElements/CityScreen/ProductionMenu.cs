using System;
using System.Collections.Generic;
using Godot;
using C7GameData;
using static Localization;

[Tool]
[GlobalClass]
public partial class ProductionMenu : Civ3TextureRect {
	private static readonly Color Ink = new("271b0d");
	private static readonly Color Blue = new("007bbd");
	private static readonly Color Green = new("155635");
	private readonly List<(IProducible item, Label time)> times = new();
	private readonly List<Button> slots = new();
	private VBoxContainer orders;
	private VBoxContainer choices;
	private ScrollContainer orderScroll;
	private Button heading;
	private Godot.MenuButton tools;
	private Label notice;
	private Timer noticeTimer;
	private City city;
	private GameData game;
	private Action refresh;
	private int selected;
	private bool shift;
	private bool Adding => shift || heading.ButtonPressed;

	private enum Command { Up, Down, Remove, Clear, Save, Load, Governor }

	public override void _Ready() {
		if (Engine.IsEditorHint()) return;
		Texture = TextureLoader.Load("city_screen.production_queue");
		MouseFilter = MouseFilterEnum.Stop;
		ZIndex = 1;
		Theme = new Theme { DefaultFont = GD.Load<FontFile>("res://Fonts/NotoSans-Regular.ttf"), DefaultFontSize = 11 };

		heading = new Button {
			Position = new(18, 3), Size = new(167, 24), Flat = true, ToggleMode = true, FocusMode = FocusModeEnum.None,
			TooltipText = Tr("Click to toggle queue mode. Shift-click a project to add or replace an order.")
		};
		AddChild(heading);
		foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed" })
			heading.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
		heading.Toggled += _ => UpdateMode();
		tools = new Godot.MenuButton {
			Text = "…", Position = new(179, 2), Size = new(20, 23), FocusMode = FocusModeEnum.None,
			TooltipText = Tr("Production queue and governor")
		};
		tools.AddThemeColorOverride("font_color", Green);
		AddChild(tools);
		tools.AboutToPopup += PrepareCommands;
		var popup = tools.GetPopup();
		popup.IdPressed += id => RunCommand((Command)id);
		var panel = new StyleBoxFlat { BgColor = new("fff1d2"), BorderColor = Green };
		panel.SetBorderWidthAll(2);
		panel.SetContentMarginAll(5);
		popup.AddThemeStyleboxOverride("panel", panel);
		popup.AddThemeStyleboxOverride("hover", new StyleBoxFlat { BgColor = new("e1e9d1") });
		popup.AddThemeColorOverride("font_color", Ink);
		popup.AddThemeColorOverride("font_hover_color", Blue);
		popup.AddThemeColorOverride("font_disabled_color", new Color("937f65"));
		popup.AddThemeColorOverride("font_separator_color", Green);

		bool touch = TouchUI.Enabled;
		if (touch) {
			heading.Position = new(4, 2);
			heading.Size = new(150, 40);
			heading.ClipText = true;
			tools.Position = new(156, 2);
			tools.Size = new(44, 40);
			tools.AddThemeFontSizeOverride("font_size", 20);
		}
		orderScroll = touch ? MakeList(44, 78, out orders) : MakeList(29, 61, out orders);
		int divider = touch ? 124 : 93;
		for (int y = divider; y <= divider + 2; y += 2)
			AddChild(new ColorRect { Color = Green, Position = new(2, y), Size = new(199, 1), MouseFilter = MouseFilterEnum.Ignore });
		MakeList(divider + 6, 347 - divider, out choices);
		notice = new Label {
			Position = new(4, 277), Size = new(195, 78), AutowrapMode = TextServer.AutowrapMode.WordSmart,
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = MouseFilterEnum.Ignore, Visible = false
		};
		var paper = new StyleBoxFlat { BgColor = new("fff1cf"), BorderColor = Green };
		paper.SetBorderWidthAll(1);
		paper.SetContentMarginAll(4);
		notice.AddThemeStyleboxOverride("normal", paper);
		notice.AddThemeColorOverride("font_color", Ink);
		AddChild(notice);
		noticeTimer = new Timer { OneShot = true, WaitTime = 3 };
		AddChild(noticeTimer);
		noticeTimer.Timeout += notice.Hide;
		VisibilityChanged += () => {
			if (IsVisibleInTree() && city != null) Refresh();
			else tools.GetPopup().Hide();
		};
	}

	private ScrollContainer MakeList(int y, int height, out VBoxContainer rows) {
		var scroll = new ScrollContainer {
			Position = new(7, y), Size = new(190, height), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
			MouseForcePassScrollEvents = false, ScrollDeadzone = 8
		};
		AddChild(scroll);
		var bar = scroll.GetVScrollBar();
		bar.CustomMinimumSize = new(10, 0);
		bar.AddThemeStyleboxOverride("scroll", new StyleBoxFlat { BgColor = new("c7bb9880") });
		foreach (string state in new[] { "grabber", "grabber_highlight", "grabber_pressed" }) {
			var handle = new StyleBoxFlat { BgColor = new(state == "grabber" ? "578469" : "286446"), BorderColor = Green };
			handle.SetBorderWidthAll(1);
			handle.SetContentMarginAll(5);
			bar.AddThemeStyleboxOverride(state, handle);
		}
		rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		rows.AddThemeConstantOverride("separation", 0);
		scroll.AddChild(rows);
		return scroll;
	}

	private static void ClearRows(Control list) {
		foreach (var row in list.GetChildren()) {
			list.RemoveChild(row);
			row.QueueFree();
		}
	}

	private static Button Row(VBoxContainer parent, int height) {
		// Let the enclosing ScrollContainer track drags starting on a row.
		// Godot cancels the button press when the touch becomes a scroll.
		var button = new Button {
			Flat = true, FocusMode = FocusModeEnum.None, CustomMinimumSize = new(0, height),
			Alignment = HorizontalAlignment.Left, ClipText = true, MouseFilter = MouseFilterEnum.Pass
		};
		foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed" })
			button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
		button.AddThemeColorOverride("font_hover_color", Blue);
		button.AddThemeColorOverride("font_pressed_color", Blue);
		parent.AddChild(button);
		return button;
	}

	public void AddItems(GameData gameData, City selectedCity, Action changed) {
		city = selectedCity;
		game = gameData;
		refresh = changed;
		if (IsVisibleInTree()) Refresh();
	}

	private void Refresh() {
		MoveToFront();
		notice.Hide();
		tools.GetPopup().Hide();
		heading.SetPressedNoSignal(false);
		shift = Input.IsKeyPressed(Key.Shift);
		times.Clear();
		ClearRows(choices);
		foreach (var item in city.ListProductionOptions(game)) AddChoice(item);
		choices.GetParent<ScrollContainer>().ScrollVertical = 0;
		RefreshQueue(city.ProductionQueue.Count);
		UpdateMode();
	}

	private void AddChoice(IProducible item) {
		var button = Row(choices, 42);
		var name = TrName(item.name);
		if (item is UnitPrototype u)
			name += $"  {u.attack}{(u.bombard > 0 ? $"({u.bombard})" : "")}.{u.defense}.{u.movement}";
		button.TooltipText = name;
		button.AddChild(new TextureRect {
			Texture = RightClickChooseProductionMenu.GetProducibleIcon(item, city.owner),
			Position = new(0, 5), Size = new(32, 32), MouseFilter = MouseFilterEnum.Ignore,
			ExpandMode = ExpandModeEnum.IgnoreSize, StretchMode = StretchModeEnum.KeepAspectCentered
		});
		var title = new Label {
			Text = name, Position = new(35, 0), Size = new(93, 42), AutowrapMode = TextServer.AutowrapMode.WordSmart,
			VerticalAlignment = VerticalAlignment.Center, MaxLinesVisible = 2, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		var time = new Label {
			Position = new(128, 0), Size = new(50, 42), HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Center, ClipText = true
		};
		time.AddThemeFontSizeOverride("font_size", 10);
		button.AddChild(title);
		button.AddChild(time);
		times.Add((item, time));
		Color normal = item == city.itemBeingProduced ? Blue : Ink;
		if (item is UnitPrototype { isArmy: true } && !MapUnit.CanSupportAnotherArmy(city.owner)) {
			button.TooltipText = Tr("We do not have enough cities to support another army.");
			normal = new Color("786f5c");
		}
		void Tint(Color color) {
			title.AddThemeColorOverride("font_color", color);
			time.AddThemeColorOverride("font_color", color);
		}
		Tint(normal);
		button.MouseEntered += () => Tint(Blue);
		button.MouseExited += () => Tint(normal);
		button.Pressed += () => Choose(item);
	}

	private void UpdateMode() {
		heading.Text = Adding ? Tr("Adding orders") : Tr("Change production");
		foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color" })
			heading.AddThemeColorOverride(state, Adding ? new Color("c82710") : Green);
		foreach (var (item, time) in times) {
			int turns = city.TurnsToProduce(item, useStoredShields: !Adding || city.itemBeingProduced is Inflow);
			time.Text = item is Inflow || turns == int.MaxValue ? "–" : TrPlural("{0} turn", "{0} turns", turns);
		}
	}

	private void RefreshQueue(int index) {
		notice.Hide();
		slots.Clear();
		ClearRows(orders);
		// Slot 1 is the active project, shown on the production button below.
		for (int i = 0; i <= city.ProductionQueue.Count; ++i) {
			int slot = i;
			var row = Row(orders, 20);
			string name = i < city.ProductionQueue.Count ? TrName(city.ProductionQueue[i].name) : Tr("Empty slot");
			row.Text = $"  {i + 2}.  {name}";
			row.TooltipText = name + "\n" + heading.TooltipText;
			row.Pressed += () => SelectSlot(slot);
			slots.Add(row);
		}
		SelectSlot(Math.Clamp(index, 0, slots.Count - 1));
		// Wait for the scroll bar to pick up the new size of the VBox.
		GetTree().ProcessFrame += RevealSelection;
	}

	private void RevealSelection() {
		GetTree().ProcessFrame -= RevealSelection;
		if (!IsVisibleInTree()) return;
		orderScroll.EnsureControlVisible(slots[selected]);
	}

	private void SelectSlot(int slot) {
		selected = slot;
		for (int i = 0; i < slots.Count; ++i)
			slots[i].AddThemeColorOverride("font_color", i == slot ? Blue : Ink);
	}

	private void Choose(IProducible item) {
		if (Adding) {
			var previous = city.itemBeingProduced;
			if (!city.SetProductionOrder(game, selected, item)) {
				Notify(Tr("Cannot add this order. Buildings cannot repeat and continuous projects must come last."));
				return;
			}
			if (previous == city.itemBeingProduced) {
				RefreshQueue(city.ProductionQueue.Count);
				return;
			}
		} else {
			city.SetItemBeingProduced(item);
			Hide();
		}
		Callable.From(refresh).CallDeferred();
	}

	private void Notify(string message) {
		notice.Text = message;
		notice.Show();
		noticeTimer.Start();
	}

	private void PrepareCommands() {
		var menu = tools.GetPopup();
		menu.Clear();
		bool empty = selected >= city.ProductionQueue.Count;
		void Entry(Command command, string label, bool disabled) {
			menu.AddItem(TouchUI.Enabled ? label.Split("   ")[0] : label, (int)command);
			menu.SetItemDisabled(menu.ItemCount - 1, disabled);
		}
		Entry(Command.Up, "↑  " + Tr("Move up"), empty || selected == 0 || city.ProductionQueue[selected] is Inflow);
		Entry(Command.Down, "↓  " + Tr("Move down"), selected + 1 >= city.ProductionQueue.Count || city.ProductionQueue[selected + 1] is Inflow);
		Entry(Command.Remove, Tr("Remove order") + "   Del", empty);
		Entry(Command.Clear, Tr("Clear queue") + "   Shift+Del", city.ProductionQueue.Count == 0);
		menu.AddSeparator();
		Entry(Command.Save, Tr("Save plan") + "   Shift+Q", false);
		Entry(Command.Load, Tr("Load plan") + "   Q", city.owner.productionPlan.Count == 0);
		menu.AddSeparator(Tr("Governor"));
		int i = 0;
		foreach (string label in new[] { Tr("Manual control"), Tr("Balanced city"), Tr("City growth"), Tr("Shields"), Tr("Trade income") }) {
			menu.AddRadioCheckItem(label, (int)Command.Governor + i);
			menu.SetItemChecked(menu.ItemCount - 1, (int)city.Governor == i++);
		}
	}

	private void RunCommand(Command command) {
		if (!IsVisibleInTree()) return;
		switch (command) {
			case Command.Up:
			case Command.Down:
				int offset = command == Command.Up ? -1 : 1;
				city.MoveOrder(selected, offset);
				RefreshQueue(selected + offset);
				break;
			case Command.Remove:
				city.RemoveOrder(selected);
				RefreshQueue(selected);
				break;
			case Command.Clear:
				city.ClearProductionQueue();
				RefreshQueue(0);
				break;
			case Command.Save:
				city.SaveProductionPlan();
				Notify(Tr("Saved the current project and queue for use in other cities."));
				break;
			case Command.Load:
				if (city.ApplyProductionPlan(game)) refresh();
				else Notify(Tr("No projects in this plan are available here."));
				break;
			default:
				city.SetGovernor(game, (GovernorFocus)(command - Command.Governor));
				refresh();
				break;
		}
	}

	public override void _Input(InputEvent e) {
		if (!IsVisibleInTree() || e is not InputEventKey key || key.Echo) return;
		if (key.Keycode == Key.Shift) {
			shift = key.Pressed;
			UpdateMode();
			return;
		}
		if (!key.Pressed || key.AltPressed || key.MetaPressed || key.CtrlPressed) return;
		switch (key.Keycode) {
			case Key.Q: RunCommand(key.ShiftPressed ? Command.Save : Command.Load); break;
			case Key.Delete:
			case Key.Backspace: RunCommand(key.ShiftPressed ? Command.Clear : Command.Remove); break;
			default: return;
		}
		GetViewport().SetInputAsHandled();
	}
}
