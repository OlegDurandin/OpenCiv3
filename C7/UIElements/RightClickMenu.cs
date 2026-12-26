using System.Collections.Generic;
using Godot;
using C7GameData;
using C7Engine;
using C7Engine.Pathing;
using System;
using System.Linq;
using static Localization;

public partial class RightClickMenu : VBoxContainer {
	protected Game game;
	protected Vector2 position;
	private readonly Control frame;
	protected readonly VBoxContainer fixedActions;

	protected RightClickMenu(Game game, bool pinActions = false) : base() {
		this.game = game;

		// Set theme for menu node. TODO: This should be made moddable. I noticed in the Godot docs something about loading themes from files
		// but didn't look into how it works, but that's probably what we'll want to do.
		Color black = Color.Color8(0, 0, 0, 255);
		var theme = new Theme();
		theme.SetConstant("separation", "VBoxContainer", 0);
		theme.SetColor("font_color", "Button", black);
		theme.SetColor("font_hover_color", "Button", black);
		theme.SetColor("font_pressed_color", "Button", black);
		theme.SetColor("font_focus_color", "Button", black);
		theme.SetStylebox("normal", "Button", GetItemStyleBox(Color.Color8(255, 247, 222, 255)));
		theme.SetStylebox("hover", "Button", GetItemStyleBox(Color.Color8(255, 189, 107, 255)));
		theme.SetStylebox("pressed", "Button", GetItemStyleBox(Color.Color8(140, 200, 200, 255)));
		this.Theme = theme;

		this.Hide();

		// Add the menu as a child of "CanvasLayer" to ensure it's drawn overtop of the game map. "CanvasLayer" should have been named
		// something like "UILayer" since it's the layer that contains all UI elements. "CanvasLayer" is actually its type.
		var layer = game.GetNode("CanvasLayer");
		if (TouchUI.Enabled) {
			var scroll = new ScrollContainer { MouseForcePassScrollEvents = false };
			if (pinActions) {
				// Keep the command bar and cancel button reachable while the
				// player scrolls through a long stack.
				fixedActions = new VBoxContainer { Theme = theme };
				scroll.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color("fff7de") });
				scroll.SizeFlagsVertical = SizeFlags.ExpandFill;
				fixedActions.AddChild(scroll);
				SizeFlagsHorizontal = SizeFlags.ExpandFill;
			}
			frame = pinActions ? fixedActions : scroll;
			frame.AddToGroup("touch_order_menu");
			frame.Hide();
			layer.AddChild(frame);
			scroll.AddChild(this);
		} else {
			frame = this;
			layer.AddChild(this);
		}
	}

	public void Open(Vector2 position) {
		// Must show the container first in order to update its RectSize
		this.Show();
		if (frame != this) {
			frame.Show();
			// A long list of units or build choices must fit above the home indicator.
			Vector2 size = GetCombinedMinimumSize() + new Vector2(18, 0);
			if (fixedActions != null) {
				Vector2 actions = fixedActions.GetCombinedMinimumSize();
				size = new Vector2(Mathf.Max(size.X, actions.X), size.Y + actions.Y);
			}
			frame.Size = size.Min(GetViewportRect().Size - new Vector2(24, 40));
		}

		// Move "position" if the menu would extend past the right or bottom edges of the screen
		Vector2 offScreen = position + frame.Size - GetViewportRect().Size;
		if (offScreen.X > 0) {
			position.X = Mathf.Max(0, position.X - offScreen.X);
		}
		if (offScreen.Y > 0) {
			position.Y = Mathf.Max(0, position.Y - offScreen.Y);
		}
		if (frame != this)
			position = position.Clamp(new Vector2(12, 12), GetViewportRect().Size - frame.Size - new Vector2(12, 28));
		frame.SetPosition(position);

		// Godot 4.2.1 does not have an accessor for the position, so store it ourselves.
		this.position = position;
	}

	public void CloseAndDelete() {
		frame.QueueFree();
	}

	private static StyleBoxFlat GetItemStyleBox(Color color) {
		return new StyleBoxFlat() {
			BgColor = color,
			ContentMarginLeft = 10f,
			ContentMarginTop = 0f,
			ContentMarginRight = 10f,
			ContentMarginBottom = 0f
		};
	}

	public Button AddItem(string text, System.Action action, Texture2D icon = null, Container parent = null) {
		Button button = new Button();
		button.Text = text;
		if (icon != null) {
			button.Icon = icon;
		}
		button.Alignment = HorizontalAlignment.Left;
		if (action != null) {
			button.Pressed += action;
		}
		(parent ?? this).AddChild(button);
		return button;
	}

	protected (string status, string action) StandingOrder(MapUnit unit) {
		if (unit.WorkerJob is { } job) {
			string title = Tr(C7Action.ToTooltip(job.UIAction) ?? job.Name);
			return (TrPlural("{1} ({0} turn)", "{1} ({0} turns)", unit.TurnsToCompleteTerraform(job), title), Tr("Stop work"));
		}
		if (unit.isAutomated) return (Tr("Automated"), Tr("Stop automation"));
		if (unit.path?.PathLength() > 0) {
			var target = unit.path.destination;
			return ($"→ {target.XCoordinate}, {target.YCoordinate}", Tr("Cancel route"));
		}
		if (unit.IsOnSentry) return (Tr("On sentry"), Tr("Wake unit"));
		if (unit.onAirSuperiority) return (Tr("Air patrol"), Tr("Wake unit"));
		return (Tr("Fortified"), Tr("Wake unit"));
	}

	protected void AddCityOrders(City city) {
		AddItem(Tr("Production queue and governor"), () => {
			CloseAndDelete();
			game.ShowCityOrders(city);
		});
		string point = city.RallyPoint == null ? "" : $" ({city.RallyPoint.XCoordinate}, {city.RallyPoint.YCoordinate})";
		AddItem(Tr("Rally point") + point + "  ›", () => {
			CloseAndDelete();
			new RallyPointMenu(game, city).Open(position);
		});
	}

	protected void AddTreeSeparator() {
		var background = new ColorRect();
		background.Color = Color.Color8(255, 247, 222, 255);
		background.CustomMinimumSize = new Vector2(0, 12);
		background.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		background.MouseFilter = Control.MouseFilterEnum.Stop;

		var margin = new MarginContainer();
		margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		margin.MouseFilter = MouseFilterEnum.Stop;

		margin.AddThemeConstantOverride("margin_left", 10);
		margin.AddThemeConstantOverride("margin_right", 10);
		margin.AddThemeConstantOverride("margin_top", 5);
		margin.AddThemeConstantOverride("margin_bottom", 5);

		var line = new ColorRect();
		line.Color = Color.Color8(165, 165, 165, 255);
		line.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		line.CustomMinimumSize = new Vector2(0, 2);
		line.MouseFilter = Control.MouseFilterEnum.Stop;

		margin.AddChild(line);
		background.AddChild(margin);

		this.AddChild(background);
	}

	public void RemoveAll() {
		foreach (Node child in this.GetChildren()) {
			child.QueueFree();
		}
	}

	public override void _UnhandledInput(InputEvent input) {
		// Scrollable rows pass the original touch to their parent for dragging.
		// Don't let the map start a second gesture beneath the menu.
		if (input is InputEventScreenTouch or InputEventScreenDrag)
			GetViewport().SetInputAsHandled();
	}

	public override void _Input(InputEvent @event) {
		if (@event is InputEventScreenTouch touch) {
			if (touch.Pressed && !frame.GetGlobalRect().HasPoint(touch.Position)) {
				GetViewport().SetInputAsHandled();
				CloseAndDelete();
			}
			return;
		}
		if (@event is InputEventScreenDrag) return;
		// During touch emulation the hardware cursor can still be outside
		// the menu even when the emulated press lands on a row.
		bool mouseOverMenu = TouchUI.Enabled && @event is InputEventMouse mouse
			? frame.GetGlobalRect().HasPoint(mouse.Position)
			: new Rect2(Vector2.Zero, frame.Size).HasPoint(frame.GetLocalMousePosition());
		bool escapeKeyWasPressed = (@event is InputEventKey keyEvent) && keyEvent.Pressed && keyEvent.Keycode == Godot.Key.Escape;
		bool mouseClickedOutsideMenu = (@event is InputEventMouseButton mouseButtonEvent) && mouseButtonEvent.IsPressed() && !mouseOverMenu;

		if (escapeKeyWasPressed || mouseClickedOutsideMenu) {
			this.AcceptEvent(); // Prevents other controls from receiving this event
			CloseAndDelete();
			// Eat all events other than mouse events while the cursor is over the menu. We want the menu to grab all input while it's open but we
			// must make sure not to block mouse events from reaching its child buttons. (This had me confused for a while since the Godot docs
			// say that events reach children before their parents, but the catch is that there are three phases of input processing. The "input"
			// phase, this function, then "gui input", and finally "unhandled input". If a control eats an event during the "input" phase it won't
			// proceed to the "gui input" phase where buttons actually respond to it.)
		} else if (!((@event is InputEventMouse) && mouseOverMenu)) {
			this.AcceptEvent();
		}
	}
}

// Inspecting a stack must leave every unit's orders intact.
public partial class TouchUnitMenu : RightClickMenu {
	private readonly Dictionary<MapUnit, Button> toggles = new();
	private readonly Dictionary<MapUnit, HBoxContainer> rows = new();
	private readonly List<(Button button, MapUnit[] members)> shortcuts = new();
	private readonly Dictionary<UnitAction, Button> commands = new();
	private Button move;
	private Button all;
	private readonly Func<bool> leaveCity;
	private Button stopOrder;
	private Button inspectedRow;
	private Action interrupt;

	private void Inspect(Button row = null, string action = null, Action commit = null) {
		inspectedRow?.RemoveThemeStyleboxOverride("normal");
		inspectedRow = row;
		interrupt = commit;
		if (row != null) row.AddThemeStyleboxOverride("normal", row.GetThemeStylebox("pressed"));
		stopOrder.Disabled = commit == null;
		stopOrder.Text = action ?? Tr("Select a unit to inspect");
	}

	// Inspecting a garrison leaves the city open. Only a valid order can
	// return to the map, where unit selection and worker prompts are handled.
	private bool PrepareOrder() {
		CloseAndDelete();
		if (game.CurrentState != Game.GameState.PlayerTurn) return false;
		if (leaveCity != null && !leaveCity()) return false;
		return !game.HasVisibleModal();
	}

	private void RefreshSelection() {
		var first = toggles.FirstOrDefault(p => p.Value.ButtonPressed).Key;
		int selected = 0;
		foreach (var (unit, toggle) in toggles) {
			// A port may contain both ships and troops. An order applies to
			// only one of these groups, even with "Select all".
			toggle.Disabled = !rows[unit].Visible || (first != null && unit.IsWaterUnit() != first.IsWaterUnit());
			if (toggle.ButtonPressed) selected++;
			toggle.Text = toggle.ButtonPressed ? "−" : "+";
		}
		if (stopOrder != null && selected > 0) Inspect();
		move.Text = TrFormat("Move together ({0})", selected);
		move.Disabled = selected < 2;
		all.Disabled = toggles.Values.All(b => b.Disabled);
		all.Text = toggles.Values.All(b => b.Disabled || b.ButtonPressed) ? Tr("Clear selection") : Tr("Select all");
		foreach (var (action, button) in commands)
			button.Disabled = selected < 2 || toggles.Any(p => p.Value.ButtonPressed && !TouchSquad.Supports(p.Key, action));
	}

	private void AddFilters() {
		var bar = new HBoxContainer();
		bar.AddThemeConstantOverride("separation", 1);
		fixedActions.AddChild(bar);
		fixedActions.MoveChild(bar, 0);
		var filters = new ButtonGroup();
		foreach (var filter in Enum.GetValues<TouchSquad.Filter>()) {
			string label = filter switch {
				TouchSquad.Filter.Ready => Tr("Ready units"),
				TouchSquad.Filter.Military => Tr("Military"),
				TouchSquad.Filter.Workers => Tr("Workers"),
				_ => Tr("All")
			};
			int count = rows.Keys.Count(u => TouchSquad.Matches(u, filter));
			var button = AddItem($"{label} {count}", () => {
				// Never apply an order to a hidden row.
				foreach (var (unit, row) in rows) row.Visible = TouchSquad.Matches(unit, filter);
				foreach (var toggle in toggles.Values) toggle.SetPressedNoSignal(false);
				foreach (var shortcut in shortcuts)
					shortcut.button.Visible = filter == TouchSquad.Filter.All || shortcut.members.All(u => rows[u].Visible);
				if (stopOrder != null) Inspect();
				if (move != null) RefreshSelection();
				GetParent<ScrollContainer>().ScrollVertical = 0;
			}, parent: bar);
			button.ToggleMode = true;
			button.ButtonGroup = filters;
			button.SetPressedNoSignal(filter == TouchSquad.Filter.All);
			button.CustomMinimumSize = new Vector2(0, 46);
			button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			button.Alignment = HorizontalAlignment.Center;
			button.AddThemeFontSizeOverride("font_size", 14);
			button.AddThemeStyleboxOverride("hover_pressed", button.GetThemeStylebox("pressed"));
			button.Disabled = count == 0;
			button.AddThemeColorOverride("font_disabled_color", new Color("827860"));
			button.AddThemeStyleboxOverride("disabled", button.GetThemeStylebox("normal"));
		}
	}

	private void AddGroupControls(Tile tile) {
		var bar = new HBoxContainer();
		bar.AddThemeConstantOverride("separation", 1);
		(fixedActions ?? this).AddChild(bar);
		fixedActions?.MoveChild(bar, 0);
		all = AddItem(Tr("Select all"), () => {
			bool select = toggles.Values.Any(b => !b.Disabled && !b.ButtonPressed);
			var first = toggles.First(p => !p.Value.Disabled).Key;
			foreach (var (unit, toggle) in toggles)
				toggle.SetPressedNoSignal(select && !toggle.Disabled && unit.IsWaterUnit() == first.IsWaterUnit());
			RefreshSelection();
		}, parent: bar);
		all.CustomMinimumSize = new Vector2(146, 46);
		move = AddItem("", () => {
			var members = toggles.Where(p => p.Value.ButtonPressed).Select(p => p.Key).ToArray();
			if (members.Length >= 2 && PrepareOrder()) game.BeginGroupMove(members);
		}, parent: bar);
		move.CustomMinimumSize = new Vector2(205, 46);
		move.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		move.AddThemeColorOverride("font_color", new Color("075fa1"));
		move.AddThemeColorOverride("font_disabled_color", new Color("827860"));
		move.AddThemeStyleboxOverride("disabled", move.GetThemeStylebox("normal"));
		var actions = new HBoxContainer();
		actions.AddThemeConstantOverride("separation", 1);
		fixedActions.AddChild(actions);
		fixedActions.MoveChild(actions, 1);
		foreach (var (command, label) in new[] {
			(UnitAction.Fortify, Tr("Fortify")), (UnitAction.Sentry, Tr("Guard")), (UnitAction.Hold, Tr("Skip turn"))
		}) {
			var button = AddItem(label, () => {
				var members = toggles.Where(p => p.Value.ButtonPressed).Select(p => p.Key).ToArray();
				if (members.Length < 2 || !PrepareOrder()) return;
				var owner = game.controller;
				int turn = EngineStorage.gameData.turn;
				string success = TrFormat("Group order: {0} ({1})", label, members.Length);
				string failure = Tr("Group orders cancelled: selection changed.");
				new ActionToEngineMsg(() => {
					bool applied = turn == EngineStorage.gameData.turn && TouchSquad.Apply(owner, tile, members, command);
					new MsgShowTemporaryPopup(owner.id, applied ? success : failure, tile).send();
				}).send();
			}, parent: actions);
			button.CustomMinimumSize = new Vector2(0, 46);
			button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			button.Alignment = HorizontalAlignment.Center;
			button.AddThemeColorOverride("font_disabled_color", new Color("827860"));
			button.AddThemeStyleboxOverride("disabled", button.GetThemeStylebox("normal"));
			commands[command] = button;
		}
	}

	private void AddStackOrders(List<MapUnit> units, HashSet<MapUnit> ready, Tile tile) {
		foreach (var group in units.Where(u => u.path?.GroupId != null && u.path.PathLength() > 0)
				.GroupBy(u => u.path.GroupId.Value)) {
			var destination = group.First().path.destination;
			string label = TrFormat("Cancel group route ({0})", group.Count())
				+ $"  ·  {destination.XCoordinate}, {destination.YCoordinate}";
			var cancel = AddItem(label, () => {
				if (!PrepareOrder()) return;
				var owner = game.controller;
				new ActionToEngineMsg(() => GroupMove.Cancel(owner, group.Key)).send();
				new MsgShowTemporaryPopup(owner.id, Tr("Orders cancelled"), tile).send();
			});
			cancel.CustomMinimumSize = new Vector2(0, 46);
			shortcuts.Add((cancel, group.ToArray()));
		}
		if (ready.Count < 2) return;
		AddGroupControls(tile);
		foreach (var type in ready.GroupBy(u => u.unitType).Where(g => g.Count() > 1)) {
			var selectType = AddItem(TrFormat("Select type · {0} ({1})", Tr(type.Key.name), type.Count()), () => {
				foreach (var (unit, toggle) in toggles)
					toggle.SetPressedNoSignal(unit.unitType == type.Key);
				RefreshSelection();
			});
			selectType.CustomMinimumSize = new Vector2(0, 44);
			shortcuts.Add((selectType, type.ToArray()));
		}
	}

	public TouchUnitMenu(Game game, Tile tile, List<MapUnit> units, Func<bool> leaveCity = null, Action backToRoster = null) : base(game, pinActions: true) {
		this.leaveCity = leaveCity;
		if (TouchUI.Enabled && leaveCity == null && game.WorkPlans is { } plans
				&& units.Any(u => plans.Ready(game.controller, u) || plans.Active(u) != null)) {
			AddItem(Tr("Work crew") + "   ›", () => {
				var group = toggles.Where(p => p.Value.ButtonPressed).Select(p => p.Key).ToArray();
				if (PrepareOrder()) TouchForcesMenu.OpenWorks(game, tile, group.Length > 0 ? group : units.ToArray());
			}).CustomMinimumSize = new Vector2(0, 48);
		}
		if (TouchUI.Enabled && leaveCity == null && units.Any(u =>
				TouchAir.Ready(game.controller, u, UnitAction.Rebase) || TouchAir.Ready(game.controller, u, UnitAction.Bombing))) {
			AddItem(Tr("Air orders") + "   ›", () => {
				if (PrepareOrder()) TouchForcesMenu.OpenAir(game, tile, units.ToArray());
			}).CustomMinimumSize = new Vector2(0, 48);
		}
		if (TouchUI.Enabled && leaveCity == null && TouchBattle.Targets(game.controller, tile, units).Any()) {
			AddItem(Tr("Battle orders") + "   ›", () => {
				var group = toggles.Where(p => p.Value.ButtonPressed).Select(p => p.Key).ToArray();
				if (PrepareOrder()) TouchForcesMenu.OpenBattle(game, tile, group.Length > 0 ? group : units.ToArray());
			}).CustomMinimumSize = new Vector2(0, 48);
		}
		if (TouchUI.Enabled && leaveCity == null && units.Any(u => TouchFleet.Ship(game.controller, u))) {
			AddItem(Tr("Convoy orders") + "   ›", () => {
				if (PrepareOrder()) TouchForcesMenu.OpenFleet(game, TouchRoster.Filter.Fleet, 0, tile);
			}).CustomMinimumSize = new Vector2(0, 48);
		}
		if (leaveCity == null && tile.cityAtTile?.owner == game.controller) {
			if (TouchUI.Enabled) AddItem(Tr("City defense") + "   ›", () => {
				if (PrepareOrder()) TouchForcesMenu.OpenDefense(game, tile.cityAtTile);
			}).CustomMinimumSize = new Vector2(0, 48);
			AddItem(TrFormat("Zoom to {0}", tile.cityAtTile.name), () => {
				CloseAndDelete();
				game.ShowCityScreenForCity(EngineStorage.gameData, tile.cityAtTile);
			});
		}
		var ready = units.Where(GroupMove.Eligible).GroupBy(u => u.IsWaterUnit())
			.Where(g => g.Count() >= 2).SelectMany(g => g).ToHashSet();
		// A single portrait only controls that unit. The whole garrison
		// menu shows the complete group and its cancellation command.
		if (units.Count > 1) AddStackOrders(units, ready, tile);
		if (units.Any(u => u.IsBusy() || u.IsOnSentry)) {
			stopOrder = AddItem("", () => interrupt?.Invoke(), parent: fixedActions);
			stopOrder.CustomMinimumSize = new Vector2(0, 48);
			stopOrder.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
			stopOrder.Alignment = HorizontalAlignment.Center;
			stopOrder.AddThemeColorOverride("font_color", new Color("8b331e"));
			stopOrder.AddThemeColorOverride("font_disabled_color", new Color("756543"));
			stopOrder.AddThemeStyleboxOverride("disabled", stopOrder.GetThemeStylebox("normal"));
			Inspect();
		}
		foreach (var unit in units.OrderByDescending(u => u.CanBeActive() && !u.IsOnSentry)) {
			var line = new HBoxContainer();
			line.AddThemeConstantOverride("separation", 0);
			AddChild(line);
			rows.Add(unit, line);
			bool busy = unit.IsBusy() || unit.IsOnSentry;
			string text = unit.GetDisplayName();
			if (unit.IsArmy()) text += $" ({unit.ArmyMembers().Count}/{unit.Capacity()})";
			else if (unit.IsCombatUnit()) text += "  ·  " + Tr(unit.experienceLevel.displayName);
			var order = busy ? StandingOrder(unit) : default;
			var originalJob = unit.WorkerJob;
			var originalPath = unit.path;
			if (busy) text += "  ·  " + order.status;
			string stats = TrFormat("Moves {0}/{1}", unit.movementPoints.getMixedNumber(), unit.MaxMovementPoints());
			if (unit.IsCombatUnit())
				stats += "   " + TrFormat("HP {0}/{1}", unit.CombatHitPoints(), unit.CombatMaxHitPoints())
					+ $"   {unit.unitType.attack}.{unit.unitType.defense}";
			// A busy row only changes the pinned action. Recheck the order on commit.
			void Activate() {
				if (unit.owner != game.controller || unit.location != tile || unit.hitPointsRemaining <= 0
						|| unit.IsInArmy() || (leaveCity != null && unit.IsLoaded())
						|| busy != (unit.IsBusy() || unit.IsOnSentry) || (!busy && !unit.movementPoints.canMove)
						|| (busy && (unit.WorkerJob != originalJob || unit.path != originalPath || order != StandingOrder(unit)))) {
					CloseAndDelete();
					return;
				}
				if (!PrepareOrder()) return;
				if (busy && !unit.movementPoints.canMove && unit.WorkerJob == null) {
					unit.CancelStandingOrders();
					new MsgShowTemporaryPopup(game.controller.id, Tr("Orders cancelled"), tile).send();
				} else {
					game.SelectUnit(unit);
				}
			}
			bool card = units.Count == 1;
			if (card) {
				string state = busy ? order.status : unit.IsLoaded() ? Tr("On board") : unit.CanBeActive() ? Tr("Ready") : Tr("No moves left");
				string name = unit.GetDisplayName();
				if (unit.IsCombatUnit()) name += "  ·  " + TrName(unit.experienceLevel.displayName);
				string place = tile.cityAtTile?.name ?? TrName(tile.overlayTerrainType.DisplayName);
				text = name + "\n" + place + "\n" + TrFormat("Order: {0}", state);
				stats = TrFormat("Moves {0}/{1}", unit.movementPoints.getMixedNumber(), unit.MaxMovementPoints())
					+ "    " + TrFormat("HP {0}/{1}", unit.CombatHitPoints(), unit.CombatMaxHitPoints())
					+ "\n" + TrFormat("Attack: {0}", unit.unitType.attack) + "    " + TrFormat("Defense: {0}", unit.unitType.defense);
				if (unit.unitType.bombard > 0) stats += "\n" + TrFormat("Bombard: {0} (rate {1}, range {2})",
					unit.unitType.bombard, unit.unitType.rateOfFire, unit.unitType.bombardRange);
				if (unit.IsArmy()) stats += $"\n{Tr("Units")}  {unit.ArmyMembers().Count}/{unit.Capacity()}";
			}
			Button row = AddItem(text + "\n" + stats, null, parent: line);
			void InspectOrder() => Inspect(row, order.action + "  ·  " + unit.GetDisplayName(), Activate);
			row.Pressed += () => {
				if (card) return;
				if (toggles.Values.Any(t => t.ButtonPressed)) {
					if (toggles.TryGetValue(unit, out var toggle) && !toggle.Disabled) {
						toggle.SetPressedNoSignal(!toggle.ButtonPressed);
						RefreshSelection();
					}
					return;
				}
				if (busy) InspectOrder();
				else Activate();
			};
			if (busy && units.Count == 1) InspectOrder();
			row.Disabled = !card && !busy && !unit.movementPoints.canMove;
			row.CustomMinimumSize = card ? new Vector2(352, 154) : new Vector2(306, 60);
			row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			row.ClipContents = true;
			row.AddThemeFontSizeOverride("font_size", 15);
			foreach (string state in new[] { "normal", "hover", "pressed", "disabled", "hover_pressed" }) {
				var style = (StyleBox)row.GetThemeStylebox(state == "disabled" ? "normal" : state).Duplicate();
				style.ContentMarginLeft = card ? 82 : 58;
				row.AddThemeStyleboxOverride(state, style);
			}
			var (sprite, tint) = SpriteUtils.GetUnitSprites(game, unit);
			row.AddChild(sprite);
			sprite.AddChild(tint);
			sprite.Position = card ? new Vector2(41, 65) : new Vector2(28, 32);
			sprite.Scale = Vector2.One * (card ? 1f : 0.72f);
			if (card) {
				row.MouseFilter = MouseFilterEnum.Ignore;
				float hp = Mathf.Clamp((float)unit.CombatHitPoints() / Math.Max(1, unit.CombatMaxHitPoints()), 0, 1);
				var track = new ColorRect {
					Position = new Vector2(13, 104), Size = new Vector2(56, 8),
					Color = new Color("513f27"), MouseFilter = MouseFilterEnum.Ignore
				};
				track.AddChild(new ColorRect {
					Position = Vector2.One, Size = new Vector2(54 * hp, 6), MouseFilter = MouseFilterEnum.Ignore,
					Color = new Color(hp > 0.66f ? "4ea863" : hp > 0.33f ? "e2a632" : "d44d32")
				});
				row.AddChild(track);
				if (leaveCity == null) {
					var stack = tile.unitsOnTile.Where(u => u.owner == game.controller && !u.IsInArmy()).ToList();
					if (stack.Count > 1) AddItem(TrFormat("View stack ({0})", stack.Count), () => {
						CloseAndDelete();
						new TouchUnitMenu(game, tile, stack).Open(position);
					}).CustomMinimumSize = new Vector2(0, 48);
					if (unit == game.CurrentlySelectedUnit && !busy && unit.CanBeActive()) {
						AddItem(Tr("Center on active unit"), () => {
							if (PrepareOrder()) game.CenterTouchUnit();
						}).CustomMinimumSize = new Vector2(0, 48);
						if (unit.unitType.actions.Contains(UnitAction.Goto))
							AddItem(Tr("Move"), () => {
								if (PrepareOrder()) game.StartTouchMove(unit);
							}).CustomMinimumSize = new Vector2(0, 48);
					}
				}
			}
			row.AddThemeColorOverride("font_disabled_color", new Color("827860"));
			if (unit == game.CurrentlySelectedUnit)
				row.AddThemeColorOverride("font_color", new Color("075fa1"));
			if (move != null && ready.Contains(unit)) {
				var toggle = AddItem("+", RefreshSelection, parent: line);
				toggle.ToggleMode = true;
				toggle.CustomMinimumSize = new Vector2(48, 60);
				toggle.Alignment = HorizontalAlignment.Center;
				toggle.AddThemeFontSizeOverride("font_size", 24);
				toggle.AddThemeStyleboxOverride("hover_pressed", toggle.GetThemeStylebox("pressed"));
				toggle.AddThemeStyleboxOverride("disabled", toggle.GetThemeStylebox("normal"));
				toggle.AddThemeColorOverride("font_disabled_color", new Color("827860"));
				toggles.Add(unit, toggle);
			}
		}
		if (units.Count > 1) AddFilters();
		if (move != null) RefreshSelection();
		if (backToRoster != null) {
			AddItem(Tr("Back to unit list"), () => {
				CloseAndDelete();
				backToRoster();
			}, parent: fixedActions).CustomMinimumSize = new Vector2(0, 48);
		}
		AddTreeSeparator();
		AddItem(Tr("Cancel"), CloseAndDelete, parent: fixedActions).CustomMinimumSize = new Vector2(0, 44);
	}
}

public partial class RightClickTileMenu : RightClickMenu {
	public RightClickTileMenu(Game game, Tile tile) : base(game) {
		ResetItems(tile);
	}

	private bool isUnitFortified(MapUnit unit, Dictionary<ID, bool> uiStates) {
		if (uiStates is null || !uiStates.ContainsKey(unit.id)) {
			return unit.isFortified;
		}
		return uiStates[unit.id];
	}

	private bool isUnitLoadedOnTransport(MapUnit unit) => unit.IsLoaded();

	private string describeUnitAction(MapUnit unit, bool isFortified) {
		if (unit.owner == game.controller) {
			return isFortified ? TrFormat("Wake {0}", unit.Describe()) : TrFormat("Activate {0}", unit.Describe());
		}
		return TrFormat("Contact {0}", unit.Describe());
	}

	private static StyleBoxFlat AltItemStyleBox(Color color) {
		return new StyleBoxFlat() {
			BgColor = color,
			ContentMarginLeft = 20f,
			ContentMarginTop = 2f,
			ContentMarginRight = 4f,
			ContentMarginBottom = 2f
		};
	}

	// uiUpdatedUnitStates maps unit guid to a boolean that is true if they were fortified
	// and false if they were selected in the previous action. This is to update the UI
	// since the actions update the engine asynchronously and otherwise the UI may not
	// reflect these changes immediately.
	public void ResetItems(Tile tile, Dictionary<ID, bool> uiUpdatedUnitStates = null) {
		RemoveAll();

		AddItem(Tr("Terrain Info"), () => {
			game.ShowTileInfo(tile);
			CloseAndDelete();
		});

		AddTreeSeparator();

		bool observerMode = false;
		EngineStorage.ReadGameData((GameData gameData) => {
			observerMode = gameData.observerMode;
		});

		int fortifiedCount = 0;
		List<MapUnit> playerUnits = tile.unitsOnTile.FindAll(unit => unit.owner.id == game.controller.id || observerMode);
		List<MapUnit> nonPlayerUnits = tile.unitsOnTile.FindAll(unit => unit.owner.id != game.controller.id && !observerMode);

		// Sort by transport group
		playerUnits = playerUnits
			.GroupBy(u => u.CanTransport() ? u.id : u.loadedOnUnitId ?? ID.None("Other"))
			.SelectMany(g => g.OrderBy(u => u.CanTransport() ? int.MinValue : 0))
			.ToList();

		foreach (MapUnit unit in playerUnits) {
			bool isFortified = isUnitFortified(unit, uiUpdatedUnitStates);
			fortifiedCount += isFortified ? 1 : 0;
			var menuItem = AddItem(describeUnitAction(unit, isFortified), () => SelectUnit(unit.id));

			if (isUnitLoadedOnTransport(unit))
				ApplyAltItemOverrides(menuItem);
		}
		int unfortifiedCount = playerUnits.Count - fortifiedCount;

		MapUnit renamed = playerUnits.Find(u => u == game.CurrentlySelectedUnit) ?? (playerUnits.Count == 1 ? playerUnits[0] : null);
		if (renamed != null) {
			AddItem(Tr("Rename unit"), () => {
				CloseAndDelete();
				game.AskUnitName(renamed);
			});
		}

		if (fortifiedCount > 1) {
			AddItem(TrPlural("Wake All ({0} unit)", "Wake All ({0} units)", fortifiedCount), () => ForAll(tile.XCoordinate, tile.YCoordinate, false));
		}
		if (unfortifiedCount > 1) {
			AddItem(TrPlural("Fortify All ({0} unit)", "Fortify All ({0} units)", unfortifiedCount), () => ForAll(tile.XCoordinate, tile.YCoordinate, true));
		}
		if (tile.cityAtTile?.owner == game.controller) {
			AddTreeSeparator();
			AddItem(TrFormat("Zoom to {0}", tile.cityAtTile.name), () => {
				this.CloseAndDelete();
				EngineStorage.ReadGameData((GameData gameData) => {
					game.ShowCityScreenForCity(gameData, tile.cityAtTile);
				});
			});
			AddTreeSeparator();
			AddItem(Tr("Change Production"), () => {
				// Close the first menu before opening the second menu.
				this.CloseAndDelete();
				new RightClickChooseProductionMenu(game, tile.cityAtTile).Open(this.position);
			});
			AddItem(Tr("Hurry Production"), () => {
				this.CloseAndDelete();
				EngineStorage.ReadGameData((GameData gameData) => {
					City.HurryProductionDetails details = tile.cityAtTile.GetHurryProductionDetails();
					new MsgDisplayHurryProductionPopup(tile.cityAtTile, details).send();
				});
			});
			AddCityOrders(tile.cityAtTile);
			AddItem(Tr("Rename city"), () => {
				CloseAndDelete();
				game.AskCityName(tile.cityAtTile);
			});
			AddItem(Tr("Abandon City"), () => {
				this.CloseAndDelete();
				EngineStorage.ReadGameData((GameData gameData) => {
					// TODO: perhaps add some conditions as to when we are able to do that,
					// and if not add a popup message to explain why not (eg last city)
					new MsgDisplayAbandonCityPopup(tile.cityAtTile).send();
				});
			});

			// AddTreeSeparator();
			// TODO: Wikipedia links

		}

		// If we're looking at an enemy tile, then the behavior depends on whether the units
		// are in a city. We can see the full list of units outside of a city, but in a city
		// we can only see the top defender.
		if (nonPlayerUnits.Count > 0) {
			Action contactCiv = () => {
				this.CloseAndDelete();
				game.controller.EnsureRelationshipExists(nonPlayerUnits[0].owner);
				game.OnDiplomacySelected(new ParameterWrapper<ID>(nonPlayerUnits[0].owner.id));
			};

			if (tile.cityAtTile == null) {
				foreach (MapUnit unit in nonPlayerUnits) {
					AddItem($"{Nationality(unit)} {unit.Describe()}", null);
				}
			} else {
				// TODO: This isn't necessarily the top unit, get that code to an accessible
				// location and then use it here.
				MapUnit unit = nonPlayerUnits[0];
				AddItem($"{Nationality(unit)} {unit.Describe()}", null);
			}

			if (!nonPlayerUnits[0].owner.isBarbarians && nonPlayerUnits[0].NationalityVisibleTo(game.controller))
				AddItem(TrFormat("Contact {0}", TrName(nonPlayerUnits[0].owner.civilization.name)), contactCiv);
		}
	}

	private string Nationality(MapUnit unit) {
		return unit.NationalityVisibleTo(game.controller) ? TrNoun(unit.owner.civilization) : TranslationServer.Translate("Unknown", "Nationality");
	}

	private static void ApplyAltItemOverrides(Button menuItem) {
		var grey = Color.Color8(64, 64, 64, 255);
		menuItem.AddThemeColorOverride("font_color", grey);
		menuItem.AddThemeColorOverride("font_hover_color", grey);
		menuItem.AddThemeColorOverride("font_pressed_color", grey);
		menuItem.AddThemeColorOverride("font_focus_color", grey);
		menuItem.AddThemeStyleboxOverride("normal", AltItemStyleBox(Color.Color8(255, 247, 222, 255)));
		menuItem.AddThemeStyleboxOverride("hover", AltItemStyleBox(Color.Color8(255, 189, 107, 255)));
		menuItem.AddThemeStyleboxOverride("pressed", AltItemStyleBox(Color.Color8(140, 200, 200, 255)));
	}

	public void SelectUnit(ID id) {
		EngineStorage.ReadGameData((GameData gameData) => {
			MapUnit toSelect = gameData.mapUnits.Find(u => u.id == id);

			if (toSelect != null && toSelect.owner == game.controller) {
				game.SelectUnit(toSelect);

				new MsgSetFortification(toSelect.id, false).send();
				ResetItems(toSelect.location, new Dictionary<ID, bool>() { { toSelect.id, false } });
			}
		});
		if (!Input.IsKeyPressed(Godot.Key.Shift)) {
			CloseAndDelete();
		}
	}

	public void ForAll(int tileX, int tileY, bool isFortify) {
		EngineStorage.ReadGameData((GameData gameData) => {
			bool hasSelectedUnit = false;
			Tile tile = gameData.map.tileAt(tileX, tileY);
			Dictionary<ID, bool> modified = new Dictionary<ID, bool>();
			foreach (MapUnit unit in tile.unitsOnTile) {
				if (unit.isFortified != isFortify) {
					modified[unit.id] = isFortify;
					new MsgSetFortification(unit.id, isFortify).send();

					if (!hasSelectedUnit && !isFortify) {
						bool canMove = game.unitSelector.SetSelectedUnit(unit);
						if (!canMove) {
							new MsgShowTemporaryPopup(unit.owner.id, Tr("This unit has already moved."), tile).send();
						}
					}
				}
			}

			ResetItems(tile, modified);
		});
		if (!Input.IsKeyPressed(Godot.Key.Shift)) {
			CloseAndDelete();
		}
	}
}

// A right click menu for the player's city when there are no units.
public partial class RightClickCityMenu : RightClickMenu {
	public RightClickCityMenu(Game game, Tile tile) : base(game) {
		ResetItems(tile);
	}

	public void ResetItems(Tile tile) {
		RemoveAll();

		// TODO: maybe look into unifying this with the other right click menu (when there are units present)
		// I don't like this much duplication
		AddItem(Tr("Terrain Info"), () => {
			game.ShowTileInfo(tile);
			CloseAndDelete();
		});

		AddTreeSeparator();

		if (tile.cityAtTile?.owner == game.controller) {
			AddItem(TrFormat("Zoom to {0}", tile.cityAtTile.name), () => {
				this.CloseAndDelete();
				EngineStorage.ReadGameData((GameData gameData) => {
					game.ShowCityScreenForCity(gameData, tile.cityAtTile);
				});
			});
			AddTreeSeparator();
			AddItem(Tr("Change Production"), () => {
				// Close the first menu before opening the second menu.
				this.CloseAndDelete();
				new RightClickChooseProductionMenu(game, tile.cityAtTile).Open(this.position);
			});
			AddItem(Tr("Hurry Production"), () => {
				this.CloseAndDelete();
				EngineStorage.ReadGameData((GameData gameData) => {
					City.HurryProductionDetails details = tile.cityAtTile.GetHurryProductionDetails();
					new MsgDisplayHurryProductionPopup(tile.cityAtTile, details).send();
				});
			});
			AddCityOrders(tile.cityAtTile);
			AddItem(Tr("Rename city"), () => {
				CloseAndDelete();
				game.AskCityName(tile.cityAtTile);
			});
			AddItem(Tr("Abandon City"), () => {
				this.CloseAndDelete();
				EngineStorage.ReadGameData((GameData gameData) => {
					// TODO: perhaps add some conditions as to when we are able to do that,
					// and if not add a popup message to explain why not (eg last city)
					new MsgDisplayAbandonCityPopup(tile.cityAtTile).send();
				});
			});
		}
	}
}

public partial class RallyPointMenu : RightClickMenu {
	public RallyPointMenu(Game game, City city) : base(game) {
		void Set(bool continent, bool clear) {
			CloseAndDelete();
			if (clear) city.SetRallyPoint(null, continent);
			else game.PickRallyPoint(city, continent);
		}
		AddItem(Tr("Set rally point"), () => Set(false, false));
		if (city.RallyPoint != null)
			AddItem(Tr("Clear rally point"), () => Set(false, true));
		AddTreeSeparator();
		AddItem(Tr("Set for cities on this continent"), () => Set(true, false));
		if (city.owner.cities.Any(c => city.IsOnSameContinentAs(c) && c.RallyPoint != null))
			AddItem(Tr("Clear for cities on this continent"), () => Set(true, true));
	}
}

public partial class RightClickChooseProductionMenu : RightClickMenu {
	private ID cityID;

	public static ImageTexture GetProducibleIcon(IProducible producible, Player player) {
		if (producible is UnitPrototype proto) {
			return TextureLoader.Load("unit_icons", new ItemContext(proto, player), useCache: true);
		} else if (producible is Building b) {
			return TextureLoader.Load("building_icons.small", b, useCache: true);
		} else if (producible is Inflow inflow) {
			return TextureLoader.Load("building_icons.small", inflow, useCache: true);
		} else {
			return null;
		}
	}

	public RightClickChooseProductionMenu(Game game, City city) : base(game) {
		cityID = city.id;
		EngineStorage.ReadGameData((GameData gameData) => {
			foreach (IProducible option in city.ListProductionOptions(gameData)) {
				int buildTime = city.TurnsToProduce(option);
				string label = TrPlural("{1} ({0} turn)", "{1} ({0} turns)", buildTime, TrName(option.name));
				// An army nobody can support yet waits in the city once built.
				if (option is UnitPrototype { isArmy: true } && !MapUnit.CanSupportAnotherArmy(city.owner)) {
					label += " - " + Tr("not enough cities");
				}
				AddItem(label, () => ChooseProduction(option.name), GetProducibleIcon(option, city.owner));
			}
		});
	}

	public void ChooseProduction(string producibleName) {
		new MsgChooseProduction(cityID, producibleName).send();
		CloseAndDelete();
	}
}
