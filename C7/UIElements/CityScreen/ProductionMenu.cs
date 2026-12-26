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
	private ScrollContainer choiceScroll;
	private readonly List<ColorRect> dividers = new();
	private const int TouchRow = 44;
	private const int TouchWidth = 320;
	private Button buildNow, append;
	private Control orderActions, clearPrompt;
	private Button moveUp, moveDown;
	private Label clearReason;
	private Button confirmClear;
	private Action pendingChange;
	private bool editingQueue;
	private int dragFinger = -1;
	private int dragSource;
	private Vector2 dragStart, dragPoint;
	private float scrollRemainder;
	private Label preview;
	private ColorRect insertion;
	private Button heading;
	private Godot.MenuButton tools;
	private Label notice;
	private Timer noticeTimer;
	private City city;
	private GameData game;
	private Action refresh;
	private int selected;
	private bool shift;
	private bool Adding => shift || (TouchUI.Enabled ? editingQueue : heading.ButtonPressed);

	private enum Command { Up, Down, Remove, Clear, Save, Load, Governor }

	public override void _Ready() {
		if (Engine.IsEditorHint()) return;
		SetProcess(false);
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
			// Keep the panel inside the city map, clear of the production portrait.
			Position = new(1017 - TouchWidth, 100);
			Size = new(TouchWidth, 404);
			Theme.DefaultFontSize = 14;
			heading.Hide();
			buildNow = ModeButton(Tr("Build now"), 7, 86, false);
			append = ModeButton(Tr("+ Queue"), 101, 108, true);
			tools.Position = new(217, 2);
			tools.Size = new(44, TouchRow);
			tools.AddThemeFontSizeOverride("font_size", 20);
			var close = TouchAction(this, "×", 269, 2, TouchRow, Hide);
			close.TooltipText = Tr("Close");
			close.AddThemeFontSizeOverride("font_size", 22);
		}
		orderScroll = touch ? MakeList(48, TouchRow * 4, out orders) : MakeList(29, 61, out orders);
		int divider = touch ? 50 + TouchRow * 4 : 93;
		for (int y = divider; y <= divider + 2; y += 2) {
			var line = new ColorRect { Color = Green, Position = new(2, y), Size = new(touch ? TouchWidth - 4 : 199, 1), MouseFilter = MouseFilterEnum.Ignore };
			AddChild(line);
			dividers.Add(line);
		}
		choiceScroll = MakeList(divider + 6, touch ? 168 : 347 - divider, out choices);
		if (touch) {
			orderActions = new Control { Size = new(TouchWidth, TouchRow), Visible = false };
			AddChild(orderActions);
			moveUp = TouchAction(orderActions, "↑ " + Tr("Move up"), 7, 0, 94, () => RunCommand(Command.Up));
			moveDown = TouchAction(orderActions, "↓ " + Tr("Move down"), 109, 0, 104, () => RunCommand(Command.Down));
			TouchAction(orderActions, Tr("Remove order"), 221, 0, 92, () => RunCommand(Command.Remove), destructive: true);
			preview = new Label {
				Size = new(TouchWidth - 24, TouchRow), ClipText = true, VerticalAlignment = VerticalAlignment.Center,
				MouseFilter = MouseFilterEnum.Ignore, Visible = false
			};
			var style = new StyleBoxFlat { BgColor = new("fff1d2ed"), BorderColor = Green, ContentMarginRight = TouchRow };
			style.SetBorderWidthAll(1);
			preview.AddThemeStyleboxOverride("normal", style);
			preview.AddThemeColorOverride("font_color", Green);
			AddChild(preview);
			insertion = new ColorRect {
				Color = Blue, Size = new(TouchWidth - 24, 3), MouseFilter = MouseFilterEnum.Ignore, Visible = false
			};
			AddChild(insertion);
		}
		notice = new Label {
			Position = new(4, 277), Size = new(195, 78), AutowrapMode = TextServer.AutowrapMode.WordSmart,
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = MouseFilterEnum.Ignore, Visible = false
		};
		if (touch) {
			notice.Position = new(4, 316);
			notice.Size = new(TouchWidth - 8, 84);
			// A covered catalogue item must never receive the dismissal tap.
			notice.MouseFilter = MouseFilterEnum.Stop;
			notice.GuiInput += input => {
				if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
					notice.Hide();
			};
		}
		var paper = new StyleBoxFlat { BgColor = new("fff1cf"), BorderColor = Green };
		paper.SetBorderWidthAll(1);
		paper.SetContentMarginAll(4);
		notice.AddThemeStyleboxOverride("normal", paper);
		notice.AddThemeColorOverride("font_color", Ink);
		AddChild(notice);
		noticeTimer = new Timer { OneShot = true, WaitTime = 3 };
		AddChild(noticeTimer);
		noticeTimer.Timeout += notice.Hide;
		if (touch) {
			clearPrompt = new Panel { Size = Size, Visible = false, MouseFilter = MouseFilterEnum.Stop };
			clearPrompt.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new("36251088") });
			AddChild(clearPrompt);
			var prompt = new Panel { Position = new(4, 128), Size = new(TouchWidth - 8, 148) };
			prompt.AddThemeStyleboxOverride("panel", paper);
			clearPrompt.AddChild(prompt);
			clearReason = new Label {
				Position = new(12, 4), Size = new(288, 80), AutowrapMode = TextServer.AutowrapMode.WordSmart,
				VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
			};
			clearReason.AddThemeColorOverride("font_color", Ink);
			prompt.AddChild(clearReason);
			TouchAction(prompt, Tr("Cancel"), 8, 96, 108, CancelChange);
			confirmClear = TouchAction(prompt, Tr("Clear queue"), 124, 96, 180, () => {
				var apply = pendingChange;
				CancelChange();
				apply?.Invoke();
			}, destructive: true);
		}
		VisibilityChanged += () => {
			CancelDrag();
			CancelChange();
			if (IsVisibleInTree() && city != null) Refresh();
			else tools.GetPopup().Hide();
		};
	}

	private void ConfirmChange(string reason, string action, Action apply) {
		CancelDrag();
		notice.Hide();
		clearReason.Text = reason;
		confirmClear.Text = action;
		pendingChange = apply;
		clearPrompt.Show();
	}

	private void CancelChange() {
		pendingChange = null;
		clearPrompt?.Hide();
	}

	private static Button TouchAction(Control parent, string text, int x, int y, int width, Action action, bool destructive = false) {
		var button = new Button {
			Text = text, Position = new(x, y), Size = new(width, TouchRow), FocusMode = FocusModeEnum.None,
			ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		foreach (string state in new[] { "normal", "hover", "pressed", "disabled" }) {
			var style = new StyleBoxFlat {
				BgColor = new(state == "pressed" ? "cce8d6" : "fff1d2"),
				BorderColor = new(state == "disabled" ? "cabd99" : "92784c")
			};
			style.SetBorderWidthAll(1);
			button.AddThemeStyleboxOverride(state, style);
			button.AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color",
				state == "disabled" ? new Color("8c7e68") : destructive ? new Color("922d16") : Green);
		}
		button.Pressed += action;
		parent.AddChild(button);
		return button;
	}

	private Button ModeButton(string text, int x, int width, bool queue) {
		var button = new Button {
			Text = text, Position = new(x, 2), Size = new(width, TouchRow), FocusMode = FocusModeEnum.None
		};
		button.Pressed += () => {
			editingQueue = queue;
			SelectSlot(city.ProductionQueue.Count);
		};
		AddChild(button);
		return button;
	}

	private void HighlightMode(Button button, bool active) {
		var style = new StyleBoxFlat { BgColor = active ? Green : new Color("fff1d2"), BorderColor = Green };
		style.SetBorderWidthAll(1);
		foreach (string state in new[] { "normal", "hover", "pressed" }) {
			button.AddThemeStyleboxOverride(state, style);
			button.AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color", active ? Colors.White : Green);
		}
	}

	private ScrollContainer MakeList(int y, int height, out VBoxContainer rows) {
		var scroll = new ScrollContainer {
			Position = new(7, y), Size = new(TouchUI.Enabled ? TouchWidth - 14 : 190, height), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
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
		editingQueue = false;
		shift = Input.IsKeyPressed(Key.Shift);
		times.Clear();
		ClearRows(choices);
		foreach (var item in city.ListProductionOptions(game)) AddChoice(item);
		choices.GetParent<ScrollContainer>().ScrollVertical = 0;
		RefreshQueue(city.ProductionQueue.Count);
		if (!TouchUI.Enabled) UpdateMode();
	}

	internal static string ProjectName(IProducible item) =>
		TouchUI.Enabled && item is Inflow { name: "Wealth" } ? Localization.Tr("Produce wealth") : TrName(item.name);

	private void AddChoice(IProducible item) {
		var stats = TouchUI.Enabled ? item as UnitPrototype : null;
		int height = stats == null ? 42 : stats.bombard > 0 ? 62 : 46;
		var button = Row(choices, height);
		var name = ProjectName(item);
		if (!TouchUI.Enabled && item is UnitPrototype u)
			name += $"  {u.attack}{(u.bombard > 0 ? $"({u.bombard})" : "")}.{u.defense}.{u.movement}";
		button.TooltipText = name;
		button.AddChild(new TextureRect {
			Texture = RightClickChooseProductionMenu.GetProducibleIcon(item, city.owner),
			Position = new(0, (height - 32) / 2), Size = new(32, 32), MouseFilter = MouseFilterEnum.Ignore,
			ExpandMode = ExpandModeEnum.IgnoreSize, StretchMode = StretchModeEnum.KeepAspectCentered
		});
		int timeX = TouchUI.Enabled ? TouchWidth - 98 : 128;
		var title = new Label {
			Text = name, Position = new(35, 0), Size = new(timeX - 35, 42), AutowrapMode = TextServer.AutowrapMode.WordSmart,
			VerticalAlignment = VerticalAlignment.Center, MaxLinesVisible = 2, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		var time = new Label {
			Position = new(timeX, 0), Size = new(TouchUI.Enabled ? 72 : 50, 42), HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Center, ClipText = true
		};
		time.AddThemeFontSizeOverride("font_size", TouchUI.Enabled ? 12 : 10);
		if (stats != null) {
			title.AutowrapMode = TextServer.AutowrapMode.Off;
			title.ClipText = true;
			title.Size = new(timeX - 36, 23);
			time.Size = new(72, 23);
			string values = TrFormat("Attack {0} · Defense {1} · Moves {2}", stats.attack, stats.defense, stats.movement);
			if (stats.bombard > 0)
				values += "\n" + TrFormat(stats.bombardRange == 0 ? "Defensive shot {0}" : "Bombard {0} · Range {1}", stats.bombard, stats.bombardRange);
			var details = new Label {
				Text = values, Position = new(35, 22), Size = new(TouchWidth - 61, height - 22),
				ClipText = true, MouseFilter = MouseFilterEnum.Ignore
			};
			details.AddThemeColorOverride("font_color", new Color("5b482c"));
			details.AddThemeFontSizeOverride("font_size", 12);
			details.AddThemeConstantOverride("line_spacing", 0);
			button.AddChild(details);
			button.TooltipText = name + "\n" + values;
		}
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
		if (TouchUI.Enabled) {
			LayoutTouchQueue();
			HighlightMode(buildNow, !Adding);
			HighlightMode(append, Adding && selected == city.ProductionQueue.Count);
			for (int i = 0; i < slots.Count; i++) {
				bool active = Adding && i == selected;
				var row = slots[i];
				row.AddThemeColorOverride("font_color", active ? Green : Ink);
				if (row.GetThemeStylebox("normal") is StyleBoxFlat background)
					background.BgColor = active ? new Color("cce8d6") : Colors.Transparent;
				if (i < city.ProductionQueue.Count) {
					string prefix = active ? TrFormat("Replace #{0}", i + 2) : $"{i + 2}.";
					row.Text = $"  {prefix}  {ProjectName(city.ProductionQueue[i])}";
				}
			}
		}
		heading.Text = Adding ? Tr("Adding orders") : Tr("Change production");
		foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color" })
			heading.AddThemeColorOverride(state, Adding ? new Color("c82710") : Green);
		foreach (var (item, time) in times) {
			int turns = city.TurnsToProduce(item, useStoredShields: !Adding || city.itemBeingProduced is Inflow);
			time.Text = item is Inflow || turns == int.MaxValue ? "–" : TrPlural("{0} turn", "{0} turns", turns);
		}
	}

	private void RefreshQueue(int index) {
		CancelDrag();
		CancelChange();
		notice.Hide();
		slots.Clear();
		ClearRows(orders);
		// Slot 1 is the active project, shown on the production button below.
		for (int i = 0; i <= city.ProductionQueue.Count; ++i) {
			int slot = i;
			var row = Row(orders, TouchUI.Enabled ? TouchRow : 20);
			string name = i < city.ProductionQueue.Count ? ProjectName(city.ProductionQueue[i]) : Tr("Empty slot");
			row.Text = $"  {i + 2}.  {name}";
			row.TooltipText = TouchUI.Enabled ? name : name + "\n" + heading.TooltipText;
			if (TouchUI.Enabled) {
				bool grip = MovableCount > 1 && i < MovableCount;
				if (grip) AddGrip(row);
				row.AddThemeStyleboxOverride("normal", new StyleBoxFlat { ContentMarginRight = grip ? TouchRow : 0 });
			}
			row.Pressed += () => SelectSlot(slot, tapped: true);
			slots.Add(row);
		}
		SelectSlot(Math.Clamp(index, 0, slots.Count - 1));
		// Wait for the scroll bar to pick up the new size of the VBox.
		GetTree().ProcessFrame += RevealSelection;
	}

	private void LayoutTouchQueue() {
		bool replacing = Adding && selected < city.ProductionQueue.Count;
		orderActions.Visible = replacing;
		moveUp.Disabled = selected <= 0 || selected >= MovableCount;
		moveDown.Disabled = selected + 1 >= MovableCount;
		// Keep the edit controls below the orders. A second tap in the
		// same spot must never hit Remove after selecting the last row.
		int rows = Math.Min(3, slots.Count);
		orderScroll.Size = new(orderScroll.Size.X, TouchRow * rows);
		int divider = 50 + TouchRow * rows;
		orderActions.Position = new(0, divider);
		if (replacing) divider += TouchRow;
		for (int i = 0; i < dividers.Count; i++)
			dividers[i].Position = new(2, divider + 2 * i);
		choiceScroll.Position = new(7, divider + 6);
		choiceScroll.Size = new(choiceScroll.Size.X, 400 - divider - 6);
	}

	private int MovableCount => city.ProductionQueue.Count -
		(city.ProductionQueue.Count > 0 && city.ProductionQueue[^1] is Inflow ? 1 : 0);

	private static void AddGrip(Button row) {
		var style = new StyleBoxEmpty { ContentMarginRight = TouchRow };
		foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed" })
			row.AddThemeStyleboxOverride(state, style);
		for (int y = -5; y <= 5; y += 5) {
			var line = new ColorRect { Color = Green, MouseFilter = MouseFilterEnum.Ignore };
			row.AddChild(line);
			line.SetAnchorsPreset(LayoutPreset.CenterRight);
			line.Position = new(row.Size.X - TouchRow / 2 - 9, row.Size.Y / 2 + y - 1);
			line.Size = new(18, 2);
		}
	}

	// Only the grip owns the contact. Leave the label and scrollbar to Godot
	// for normal selection, scrolling and momentum.
	internal bool HandleOrderTouch(InputEvent input) {
		if (clearPrompt.Visible) return false;
		if (input is InputEventScreenDrag drag) {
			if (drag.Index != dragFinger) return false;
			UpdateDrag(drag.Position);
			return true;
		}
		if (input is not InputEventScreenTouch touch) return false;
		if (touch.Pressed) {
			if (dragFinger >= 0) {
				CancelDrag();
				return true;
			}
			if (MovableCount < 2 || !orderScroll.GetGlobalRect().HasPoint(touch.Position)) return false;
			int slot = SlotAt(touch.Position);
			Rect2 bounds = slots[slot].GetGlobalRect();
			if (!bounds.HasPoint(touch.Position) || touch.Position.X < bounds.End.X - TouchRow) return false;
			dragSource = slot;
			dragFinger = touch.Index;
			dragPoint = dragStart = touch.Position;
			notice.Hide();
			return true;
		}
		if (touch.Index != dragFinger) return false;
		bool drop = !touch.Canceled && orderScroll.GetGlobalRect().HasPoint(touch.Position);
		int target = drop ? SlotAt(touch.Position) : -1;
		bool moved = IsProcessing() || dragStart.DistanceTo(touch.Position) > 8;
		CancelDrag();
		if (drop && moved && city.MoveOrderTo(dragSource, target)) RefreshQueue(editingQueue ? city.ProductionQueue.Count : target);
		else if (drop && !moved && target == dragSource) SelectSlot(target, tapped: true);
		return true;
	}

	private int SlotAt(Vector2 point) {
		float y = orderScroll.MakeCanvasPositionLocal(point).Y + orderScroll.ScrollVertical;
		return Math.Clamp(Mathf.FloorToInt(y / TouchRow), 0, MovableCount - 1);
	}

	private void UpdateDrag(Vector2 point) {
		dragPoint = point;
		if (!IsProcessing() && dragStart.DistanceTo(point) <= 8) return;
		SetProcess(true);
		bool inside = orderScroll.GetGlobalRect().HasPoint(point);
		preview.Visible = inside;
		insertion.Visible = inside;
		if (!inside) return;
		int target = SlotAt(point);
		preview.Text = $"  {target + 2}.  {ProjectName(city.ProductionQueue[dragSource])}";
		float top = orderScroll.Position.Y;
		float bottom = top + orderScroll.Size.Y;
		float y = MakeCanvasPositionLocal(point).Y;
		preview.Position = new(orderScroll.Position.X, Mathf.Clamp(y - TouchRow / 2, top, bottom - TouchRow));
		int boundary = target > dragSource ? target + 1 : target;
		float line = top + boundary * TouchRow - orderScroll.ScrollVertical;
		insertion.Position = new(orderScroll.Position.X, Mathf.Clamp(line, top, bottom - insertion.Size.Y));
	}

	public override void _Process(double delta) {
		if (dragFinger < 0 || !preview.Visible) return;
		float y = orderScroll.MakeCanvasPositionLocal(dragPoint).Y;
		int direction = y < 18 ? -1 : y > orderScroll.Size.Y - 18 ? 1 : 0;
		if (direction == 0) return;
		scrollRemainder += direction * TouchRow * 4 * (float)delta;
		int distance = (int)scrollRemainder;
		scrollRemainder -= distance;
		if (distance == 0) return;
		orderScroll.ScrollVertical += distance;
		UpdateDrag(dragPoint);
	}

	public override void _Notification(int what) {
		if (what == NotificationWMWindowFocusOut || what == NotificationApplicationPaused || what == NotificationApplicationFocusOut)
			CancelDrag();
	}

	internal void CancelDrag() {
		if (dragFinger < 0) return;
		dragFinger = -1;
		scrollRemainder = 0;
		SetProcess(false);
		preview.Hide();
		insertion.Hide();
	}

	private void RevealSelection() {
		GetTree().ProcessFrame -= RevealSelection;
		if (!IsVisibleInTree()) return;
		if (TouchUI.Enabled && !Adding) orderScroll.ScrollVertical = 0;
		else orderScroll.EnsureControlVisible(slots[selected]);
	}

	private void SelectSlot(int slot, bool tapped = false) {
		selected = slot;
		if (TouchUI.Enabled) {
			if (tapped) editingQueue = true;
			UpdateMode();
			if (Adding) orderScroll.EnsureControlVisible(slots[selected]);
			else orderScroll.ScrollVertical = 0;
			return;
		}
		for (int i = 0; i < slots.Count; ++i)
			slots[i].AddThemeColorOverride("font_color", i == slot ? Blue : Ink);
	}

	private void Choose(IProducible item) {
		if (Adding) {
			var previous = city.itemBeingProduced;
			if (TouchUI.Enabled && previous is Inflow) {
				Notify(Tr("Continuous production never finishes. Choose Build now to change it."));
				return;
			}
			if (!city.SetProductionOrder(game, selected, item)) {
				Notify(Tr("Cannot add this order. Buildings cannot repeat and continuous projects must come last."));
				return;
			}
			if (previous == city.itemBeingProduced) {
				RefreshQueue(city.ProductionQueue.Count);
				return;
			}
			Callable.From(refresh).CallDeferred();
			return;
		}

		void BuildNow() {
			city.SetItemBeingProduced(item);
			Hide();
			Callable.From(refresh).CallDeferred();
		}
		if (TouchUI.Enabled && item is Inflow && city.ProductionQueue.Count > 0)
			ConfirmChange(TrFormat("Start {0}? Continuous production will clear the queue.", ProjectName(item)), Tr("Build now"), BuildNow);
		else BuildNow();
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
				// Don't arm the next order for replacement after a removal.
				RefreshQueue(TouchUI.Enabled ? city.ProductionQueue.Count : selected);
				break;
			case Command.Clear:
				if (TouchUI.Enabled) {
					if (city.ProductionQueue.Count == 0) return;
					ConfirmChange(Tr("Clear future orders and keep current production."), Tr("Clear queue"), () => {
						city.ClearProductionQueue();
						RefreshQueue(0);
					});
					return;
				}
				city.ClearProductionQueue();
				RefreshQueue(0);
				break;
			case Command.Save:
				city.SaveProductionPlan();
				Notify(Tr("Saved the current project and queue for use in other cities."));
				break;
			case Command.Load:
				void LoadPlan() {
					if (city.ApplyProductionPlan(game)) refresh();
					else Notify(Tr("No projects in this plan are available here."));
				}
				if (TouchUI.Enabled && city.ProductionQueue.Count > 0)
					ConfirmChange(Tr("Replaces current production and clears pending orders."), Tr("Load plan"), LoadPlan);
				else LoadPlan();
				break;
			default:
				city.SetGovernor(game, (GovernorFocus)(command - Command.Governor));
				refresh();
				break;
		}
	}

	public override void _Input(InputEvent e) {
		if (!IsVisibleInTree() || e is not InputEventKey key || key.Echo) return;
		if (clearPrompt?.Visible == true && key.Keycode != Key.Shift) {
			if (key.Pressed && key.Keycode == Key.Escape) CancelChange();
			GetViewport().SetInputAsHandled();
			return;
		}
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
