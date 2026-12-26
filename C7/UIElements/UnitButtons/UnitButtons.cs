using Godot;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using C7Engine;
using C7GameData;
using Serilog;
using System.Linq;
using static Localization;

/*
 The map's unit controls send ActionRequested only for deliberate clicks or
 taps. Holding or hovering over an order is read-only.
*/

public partial class UnitButtons : VBoxContainer {
	[Signal] public delegate void ActionRequestedEventHandler(string action);

	private ILogger log = LogManager.ForContext<UnitButtons>();

	// A record holding a button and the base tooltip (without any indication
	// of how many turns an action might take).
	public record ButtonAndTooltip(BaseButton button, string baseTooltip, Terraform job = null) {
		public string Tooltip {
			get => TouchUI.Enabled ? button.GetMeta("order_hint", "").AsString() : button.TooltipText;
			set {
				if (TouchUI.Enabled) button.SetMeta("order_hint", value);
				else button.TooltipText = value;
			}
		}
	}

	private const ulong HoldMs = 450;
	private ButtonAndTooltip held;
	private ulong downAt;
	private Label hint;
	private ButtonAndTooltip shown;
	private Vector2 contact;
	private bool dragged;
	private MapUnit displayedUnit;
	private bool targeting;
	private nint pencilHover;

	// Hover never injects taps or changes the pointer position.
	internal bool TryPencilPosition(out Vector2 point) => ReadPencil(pencilHover, out point) != 0;

	internal unsafe int ReadPencil(nint source, out Vector2 point) {
		point = default;
		if (source == 0) return 0;
		float x, y;
		var read = (delegate* unmanaged[Cdecl]<float*, float*, int>)source;
		int result = read(&x, &y);
		if (result == 0) return 0;
		Vector2 pixels = new Vector2(x, y) * GetWindow().Size;
		point = GetViewport().GetScreenTransform().AffineInverse() * pixels;
		return result;
	}

	private void EndHold() {
		pendingExpansion = null;
		held = null;
		HideHint();
		SetProcess(pencilHover != 0 && IsVisibleInTree());
	}

	private void HideHint() {
		shown = null;
		hint?.Hide();
	}

	public override void _Notification(int what) {
		if (what == NotificationApplicationPaused || what == NotificationApplicationFocusOut || what == NotificationWMWindowFocusOut)
			EndHold();
	}

	public override void _Input(InputEvent input) {
		if (held == null && !pendingExpansion.HasValue) return;
		// The emulated release can arrive before the cancellation or
		// without a final motion event reporting a slide off the button.
		if (pendingExpansion.HasValue && input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } up
				&& !more._HasPoint(more.GetGlobalTransformWithCanvas().AffineInverse() * up.Position))
			pendingExpansion = null;
		if (input is InputEventMouseButton { Canceled: true } or InputEventScreenTouch { Canceled: true }) {
			EndHold();
			return;
		}
		if (input is InputEventScreenTouch { Pressed: true, Index: > 0 }) {
			// A second finger cancels the press. Don't let it start a map order.
			GetViewport().SetInputAsHandled();
			EndHold();
			return;
		}
		if (held == null) return;
		if (input is InputEventScreenDrag drag) contact = drag.Position;
		else if (input is InputEventMouseMotion motion) contact = motion.Position;
		else return;
		dragged |= !held.button.GetGlobalRect().HasPoint(contact);
	}

	public override void _Process(double delta) {
		Vector2 point;
		if (held != null) {
			if (!held.button.IsVisibleInTree()) {
				EndHold();
				return;
			}
			if (Time.GetTicksMsec() - downAt < HoldMs) return;
			point = contact;
		} else if (!TryPencilPosition(out point)) {
			if (shown != null) HideHint();
			return;
		}

		if (!GetGlobalRect().HasPoint(point) || GetTree().CurrentScene is not Game game || game.HasVisibleModal()
				|| game.CurrentState != Game.GameState.PlayerTurn || game.CurrentlySelectedUnit != displayedUnit
				|| GetTree().HasGroup("touch_order_menu")) {
			HideHint();
			return;
		}
		foreach (var info in buttonMap.Values) {
			if (!info.button.IsVisibleInTree() || info.button.Disabled || !info.button.GetGlobalRect().HasPoint(point)) continue;
			if (info.button.GetParent() == moreOrders && !orderScroll.GetGlobalRect().HasPoint(point)) continue;
			if (shown != info) ShowHint(info);
			return;
		}
		HideHint();
	}

	private void ShowHint(ButtonAndTooltip info) {
		if (info.Tooltip.Length == 0) {
			HideHint();
			return;
		}
		shown = info;
		if (hint == null) {
			hint = new Label { Name = "OrderHint", MouseFilter = MouseFilterEnum.Ignore };
			var panel = TemporaryPopup.InfoStyleBox();
			panel.BgColor = new Color("fff1cd");
			panel.BorderColor = new Color("796337");
			panel.SetContentMarginAll(10);
			hint.AddThemeStyleboxOverride("normal", panel);
			hint.AddThemeColorOverride("font_color", new Color("352712"));
			hint.AddThemeFontSizeOverride("font_size", 17);
			GetParent().AddChild(hint);
		}
		hint.Text = info.job == null ? info.Tooltip : WorkerHint(displayedUnit, info.job, info.baseTooltip);
		hint.Show();
		hint.ResetSize();
		float x = info.button.GetGlobalRect().GetCenter().X - hint.Size.X / 2;
		hint.GlobalPosition = new Vector2(Mathf.Clamp(x, 8, GetViewportRect().Size.X - hint.Size.X - 8),
			GetGlobalRect().Position.Y - hint.Size.Y - 12);
	}

	private Dictionary<string, ButtonAndTooltip> buttonMap = new();

	// Orders Civ3 gives a button only with "Advanced Unit Action Buttons" on
	// in the preferences; their keys work either way.
	private static readonly HashSet<string> advancedActions = [
		C7Action.UnitSentryEnemyOnly,
		C7Action.UnitAutomatePollution,
	];

	[Export]
	HBoxContainer primaryControls;

	[Export]
	HBoxContainer specializedControls;

	[Export]
	HBoxContainer advancedControls;

	private GridContainer moreOrders;
	private ScrollContainer orderScroll;
	private const int ExtraWidth = 162, ExtraHeight = 48, Gap = 6;
	private Button more;
	private bool? pendingExpansion;
	private Button customize;
	private const string PinsSection = "IPadUnitShortcuts";
	private string PinsKey => displayedUnit.unitType.civilopediaEntry is { Length: > 0 } key ? key : displayedUnit.unitType.name;
	private IEnumerable<string> Pins() => C7Settings.GetSettingsValueOrDefault(PinsSection, PinsKey, "")
		.Split(',', System.StringSplitOptions.RemoveEmptyEntries).Where(buttonMap.ContainsKey).Where(TouchShortcuts.CanPin);
	private const string Convoy = "Convoy";

	// Five context-sensitive shortcuts. Keep Explore beside Move even
	// when the unit also has transport or combat orders.
	private static readonly string[] shortcuts = [
		Convoy, C7Action.UnitBuildCity,
		C7Action.UnitBuildRoad, C7Action.UnitBuildRailroad,
		C7Action.UnitBuildMine, C7Action.UnitIrrigate, C7Action.UnitBombard, C7Action.UnitBombing,
		C7Action.UnitRecon, C7Action.UnitLoad, C7Action.UnitUnload, C7Action.UnitWait,
		C7Action.UnitFortify, C7Action.UnitHold, C7Action.UnitSentry
	];

	private string Caption(string action) => Tr(action switch {
		Convoy => Convoy,
		C7Action.UnitGoto => "Move", C7Action.UnitBuildCity => "Found city",
		C7Action.UnitBuildRoad => "Road", C7Action.UnitBuildRailroad => "Rail",
		C7Action.UnitBuildMine => "Mine", C7Action.UnitIrrigate => "Irrigation",
		C7Action.UnitBuildFortress => "Fortress", C7Action.UnitBuildBarricade => "Barricade",
		C7Action.UnitBuildAirfield => "Airfield", C7Action.UnitBuildRadarTower => "Radar",
		C7Action.UnitBuildOutpost => "Outpost", C7Action.UnitAirlift => "Airlift unit",
		C7Action.UnitHurryBuilding => "Rush build", C7Action.UnitJoinCity => "Join population",
		C7Action.UnitAirSuperiority => "Air patrol", C7Action.UnitSentryEnemyOnly => "Enemy watch",
		C7Action.UnitAutomatePollution => "Auto cleanup",
		C7Action.UnitBombard => "Shell", C7Action.UnitBombing => "Air strike",
		C7Action.UnitRecon => "Scout area", C7Action.UnitHold => "Skip turn",
		C7Action.UnitAutomate => "Automation", C7Action.UnitSentry => "Guard",
		_ => C7Action.ToTooltip(action) ?? action
	});

	private Button TouchButton(string action = null, Button button = null) {
		button ??= new Button();
		button.FocusMode = FocusModeEnum.None;
		button.ClipText = true;
		button.Text = action == null ? Tr("More") : Caption(action);
		button.Icon = action is null or Convoy ? null : TextureLoader.Load("ui.unit_control." + action + ".normal");
		foreach (string state in new[] { "normal", "hover", "pressed" }) {
			var panel = new StyleBoxFlat {
				BgColor = new Color(state == "pressed" ? "a7d4cb" : state == "hover" ? "ffedb9" : "f9eac6"),
				BorderColor = new Color("856741")
			};
			panel.SetBorderWidthAll(2);
			panel.SetCornerRadiusAll(4);
			panel.SetContentMarginAll(3);
			button.AddThemeStyleboxOverride(state, panel);
			button.AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color",
				new Color(action is C7Action.UnitDisband or C7Action.UnitSacrifice ? "922d16" : "352712"));
		}
		button.AddThemeFontSizeOverride("font_size", 14);
		button.AddThemeConstantOverride("icon_max_width", 32);
		return button;
	}

	private static void FitCaption(Button button, int width) {
		var font = button.GetThemeFont("font");
		int size = 14;
		// Wrap phrases, keeping individual words like Explore on one line.
		while (size > 11 && (font.GetMultilineStringSize(button.Text, width: width, fontSize: size).Y > 40
				|| button.Text.Split(' ').Any(word => font.GetStringSize(word, fontSize: size).X > width))) size--;
		button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		button.AddThemeFontSizeOverride("font_size", size);
	}

	private void ExpandOrders(bool expanded) {
		EndHold();
		specializedControls.Visible = expanded;
		if (expanded) orderScroll.ScrollVertical = 0;
		more.Text = expanded ? Tr("Close") : Tr("More");
	}

	// Godot can deliver both native touch and emulated mouse events for
	// a single tap. Commit the requested state once, on the first release.
	private void BeginToggle() => pendingExpansion = !specializedControls.Visible;

	private void FinishToggle() {
		if (pendingExpansion is bool expanded) ExpandOrders(expanded);
	}

	private void HandleMoreTouch(InputEvent input) {
		if (input is not InputEventScreenTouch touch) return;
		more.AcceptEvent();
		if (touch.Index != 0 || touch.Canceled) return;
		if (touch.Pressed) BeginToggle();
		else if (more._HasPoint(touch.Position)) FinishToggle();
		else pendingExpansion = null;
	}

	private void LayoutOrders() {
		ExpandOrders(false);
		buttonMap[Convoy].button.Visible = TouchFleet.Ship(displayedUnit.owner, displayedUnit);
		var main = TouchShortcuts.MainRow(buttonMap.Keys.Where(key => buttonMap[key].button.Visible), Pins(), shortcuts);
		int extra = 0;
		foreach (var (key, item) in buttonMap) {
			if (!item.button.Visible) continue;
			var button = (Button)item.button;
			bool quick = main.Contains(key);
			Container row = quick ? primaryControls : moreOrders;
			if (button.GetParent() != row) button.Reparent(row, false);
			button.MouseFilter = quick ? MouseFilterEnum.Stop : MouseFilterEnum.Pass;
			button.CustomMinimumSize = quick ? new Vector2(78, 82) : new Vector2(ExtraWidth, ExtraHeight);
			button.IconAlignment = quick ? HorizontalAlignment.Center : HorizontalAlignment.Left;
			button.VerticalIconAlignment = quick ? VerticalAlignment.Top : VerticalAlignment.Center;
			button.Alignment = quick ? HorizontalAlignment.Center : HorizontalAlignment.Left;
			FitCaption(button, quick ? 70 : ExtraWidth - 44);
			if (!quick) extra++;
		}
		for (int i = 0; i < main.Count; i++) primaryControls.MoveChild(buttonMap[main[i]].button, i);
		customize.Visible = buttonMap.Any(p => p.Value.button.Visible && TouchShortcuts.CanPin(p.Key));
		more.Visible = extra > 0 || customize.Visible;
		int rows = (extra + (customize.Visible ? 1 : 0) + 1) / 2;
		// Leave room for the hint above the grid, even for late-game workers.
		orderScroll.CustomMinimumSize = new(348, Mathf.Clamp(rows, 1, 6) * (ExtraHeight + Gap) - Gap);
		primaryControls.MoveChild(more, -1);
		if (buttonMap[C7Action.UnitDisband].button is { Visible: true } disband)
			moreOrders.MoveChild(disband, -1);
	}

	private void Customize() {
		if (GetTree().CurrentScene is not Game game || !game.CanInspectMap || game.CurrentlySelectedUnit != displayedUnit
				|| GetTree().HasGroup("touch_order_menu")) return;
		ExpandOrders(false);
		var unit = displayedUnit;
		var key = PinsKey;
		var choices = buttonMap.Keys.Where(k => buttonMap[k].button.Visible && TouchShortcuts.CanPin(k));
		new ShortcutMenu(game, unit.GetDisplayName(), choices, Pins(), Caption, pins => {
			C7Settings.SetValue(PinsSection, key, string.Join(",", pins));
			C7Settings.SaveSettings();
			if (unit == displayedUnit && game.CurrentlySelectedUnit == unit) LayoutOrders();
		});
	}

	private static readonly string[] terraformOrder = [
		C7Action.UnitBuildRoad,
		C7Action.UnitBuildRailroad,
		C7Action.UnitBuildMine,
		C7Action.UnitIrrigate,
		C7Action.UnitClearForest,
		C7Action.UnitClearWetlands,
		C7Action.UnitBuildFortress,
		C7Action.UnitBuildBarricade,
		C7Action.UnitPlantForest,
		C7Action.UnitClearDamage,
		C7Action.UnitBuildAirfield,
		C7Action.UnitBuildRadarTower,
		C7Action.UnitBuildOutpost,
	];

	private void SetUpControlButtons() {
		if (TouchUI.Enabled) {
			if (OS.HasFeature("ios"))
				NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "OpenCiv3PencilHover", out pencilHover);
			VisibilityChanged += EndHold;
		}
		SetProcess(pencilHover != 0 && IsVisibleInTree());
		SetProcessInput(TouchUI.Enabled);
		AddNewButton(primaryControls, C7Action.UnitHold);
		AddNewButton(primaryControls, C7Action.UnitWait);
		AddNewButton(primaryControls, C7Action.UnitFortify);
		AddNewButton(primaryControls, C7Action.UnitDisband);
		AddNewButton(primaryControls, C7Action.UnitGoto);
		AddNewButton(primaryControls, C7Action.UnitExplore);
		AddNewButton(primaryControls, C7Action.UnitSentry);
		AddNewButton(primaryControls, C7Action.UnitSentryEnemyOnly);

		//   ******* SPECIALIZED CONTROLS *************
		AddNewButton(specializedControls, C7Action.UnitLoad);
		AddNewButton(specializedControls, C7Action.UnitUnload);
		// AddNewButton(specializedControls, "pillage");
		AddNewButton(specializedControls, C7Action.UnitPillage);
		AddNewButton(specializedControls, C7Action.UnitBombard);
		AddNewButton(specializedControls, C7Action.UnitBombing);
		AddNewButton(specializedControls, C7Action.UnitPrecisionBombing);
		AddNewButton(specializedControls, C7Action.UnitRecon);
		AddNewButton(specializedControls, C7Action.UnitAirSuperiority);
		AddNewButton(specializedControls, C7Action.UnitRebase);
		AddNewButton(specializedControls, C7Action.UnitAirlift);
		AddNewButton(specializedControls, C7Action.UnitAirdrop);
		// AddNewButton(specializedControls, "autobombard");
		//superfortify?
		AddNewButton(specializedControls, C7Action.UnitUpgrade);
		AddNewButton(specializedControls, C7Action.UnitBuildArmy);
		AddNewButton(specializedControls, C7Action.UnitHurryBuilding);
		AddNewButton(specializedControls, C7Action.UnitScienceAge);
		// AddNewButton(specializedControls, "upgrade");
		// AddNewButton(specializedControls, "sacrifice");
		AddNewButton(specializedControls, C7Action.UnitBuildColony);
		AddNewButton(specializedControls, C7Action.UnitBuildCity);
		AddNewButton(specializedControls, C7Action.UnitJoinCity);
		AddNewButton(specializedControls, C7Action.UnitSacrifice);

		SetUpTerraformButtons();

		AddNewButton(specializedControls, C7Action.UnitAutomate);
		AddNewButton(specializedControls, C7Action.UnitAutomatePollution);

		if (TouchUI.Enabled) {
			AddNewButton(primaryControls, Convoy);
			Alignment = AlignmentMode.End;
			OffsetBottom = -14;
			advancedControls.Hide();
			primaryControls.AddThemeConstantOverride("separation", Gap);
			orderScroll = new ScrollContainer {
				HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
				ScrollDeadzone = 8, MouseForcePassScrollEvents = false
			};
			specializedControls.AddChild(orderScroll);
			moreOrders = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
			moreOrders.AddThemeConstantOverride("h_separation", Gap);
			moreOrders.AddThemeConstantOverride("v_separation", Gap);
			orderScroll.AddChild(moreOrders);
			customize = TouchButton();
			customize.Text = Tr("Edit shortcuts");
			customize.CustomMinimumSize = new Vector2(ExtraWidth, ExtraHeight);
			customize.Pressed += Customize;
			moreOrders.AddChild(customize);
			FitCaption(customize, ExtraWidth - 8);
			more = TouchButton(button: new MoreOrdersButton());
			more.CustomMinimumSize = new Vector2(78, 82);
			more.ButtonDown += BeginToggle;
			more.Pressed += FinishToggle;
			more.GuiInput += HandleMoreTouch;
			primaryControls.AddChild(more);
			ExpandOrders(false);
		}
	}

	// More is the last shortcut. Extend into the empty bottom and right
	// margins without taking a hit from an adjacent order or the open grid.
	private partial class MoreOrdersButton : Button {
		public override bool _HasPoint(Vector2 point) =>
			new Rect2(Vector2.Zero, Size).GrowIndividual(0, 0, 10, 14).HasPoint(point);
	}

	private void SetUpTerraformButtons() {
		var terraformOrderMap = terraformOrder
			.Select((action, index) => new { action, index })
			.ToDictionary(x => x.action, x => x.index);

		var sortedTerraforms = EngineStorage.gameData.Terraforms
			.OrderBy(tf => terraformOrderMap.TryGetValue(tf.UIAction, out var idx) ? idx : int.MaxValue);

		foreach (Terraform tf in sortedTerraforms) {
			AddNewButton(specializedControls, tf.UIAction, tf);
		}
	}

	private void AddNewButton(HBoxContainer row, string action, Terraform job = null) {
		bool convoy = TouchUI.Enabled && action == Convoy;
		BaseButton button = TouchUI.Enabled ? TouchButton(action) : new TextureButton();
		button.Hide();
		if (button is TextureButton desktop) TextureLoader.SetButtonTextures(desktop, "ui.unit_control." + action);
		var tooltipText = convoy ? "Convoy orders" : C7Action.ToTooltip(action);
		var info = new ButtonAndTooltip(button, tooltipText == null ? "" : Tr(tooltipText), job);
		info.Tooltip = info.baseTooltip;
		if (TouchUI.Enabled) {
			button.ButtonDown += () => {
				EndHold();
				dragged = false;
				contact = button.GetGlobalRect().GetCenter();
				held = info;
				downAt = Time.GetTicksMsec();
				SetProcess(true);
			};
			button.ButtonUp += () => {
				if (held == info) EndHold();
			};
		}
		button.Pressed += () => {
			if (!TouchUI.Enabled || (held == info && !dragged && Time.GetTicksMsec() - downAt < HoldMs)) {
				if (TouchUI.Enabled) ExpandOrders(false);
				if (!convoy) EmitSignal(SignalName.ActionRequested, action);
				else if (GetTree().CurrentScene is Game game && game.CurrentlySelectedUnit == displayedUnit
						&& TouchFleet.Ship(game.controller, displayedUnit) && !GetTree().HasGroup("touch_order_menu"))
					TouchForcesMenu.OpenFleet(game, TouchRoster.Filter.Fleet, 0, displayedUnit.location);
			}
			button.ReleaseFocus();
		};

		// Add a tooltip to the button to explain what it does, and ensure that
		// the tooltip is readable.
		if (tooltipText != null && !TouchUI.Enabled) {
			var customTheme = new Theme();
			customTheme.SetStylebox("panel", "TooltipPanel", TemporaryPopup.InfoStyleBox());
			button.Theme = customTheme;
		}

		row.AddChild(button);
		buttonMap[action] = info;
	}

	private void OnNoMoreAutoselectableUnits() {
		EndHold();
		displayedUnit = null;
		this.Visible = false;
	}

	internal void SetTargeting(bool active) {
		if (active && !targeting) ExpandOrders(false);
		targeting = active;
		Visible = !active && displayedUnit?.CanBeActive() == true;
	}

	private void OnNewUnitSelected(ParameterWrapper<MapUnit> wrappedMapUnit) {
		UpdateButtons(wrappedMapUnit.Value);
	}

	private void OnUnitMoved(ParameterWrapper<MapUnit> wrappedMapUnit) {
		// Finishing another worker's animation must not replace the active orders.
		if (GetTree().CurrentScene is Game game && game.CurrentlySelectedUnit != wrappedMapUnit.Value) return;
		UpdateButtons(wrappedMapUnit.Value);
	}

	private void UpdateButtons(MapUnit unit) {
		EndHold();
		displayedUnit = unit;
		if (!unit.CanBeActive()) {
			if (TouchUI.Enabled) {
				ExpandOrders(false);
				Hide();
			}
			return;
		}
		// Reset the visibility and tooltip whenever the unit changes.
		foreach (ButtonAndTooltip btt in buttonMap.Values) {
			btt.button.Visible = false;
			btt.Tooltip = btt.baseTooltip;
		}

		bool advanced = C7.UIElements.PreferencesSettings.GetAdvancedUnitButtons();
		var unitActions = unit.GetAvailableActions().Select(C7Action.ToActionString)
			.Where(a => advanced || !advancedActions.Contains(a));

		// Mark all the buttons corresponding to the unit's available actions
		// as visible. We do this rather than using the unit prototype's actions
		// so that we don't display buttons that do nothing - we don't want to
		// show the "road" button if we can't build a road, etc.
		foreach (string actionKey in unitActions) {
			if (buttonMap.TryGetValue(actionKey, out ButtonAndTooltip value)) {
				value.button.Visible = true;
			} else {
				log.Warning("Could not find button " + actionKey);
			}
		}

		// The upgrade button says into what and for how much.
		if (buttonMap.TryGetValue(C7Action.UnitUpgrade, out ButtonAndTooltip upgradeButton) && upgradeButton.button.Visible) {
			UnitPrototype target = UnitUpgrade.Target(EngineStorage.gameData, unit);
			if (target != null) {
				int cost = UnitUpgrade.Cost(unit.owner, unit.unitType, target);
				upgradeButton.Tooltip = TrFormat("Upgrade to {0} ({1} gold)", Tr(target.name), cost);
			}
		}

		// On touch devices calculate the forecast only when a hint opens.
		// This also picks up work contributed by other units since selection.
		foreach (Terraform terraform in unit.GetAvailableTerraforms()) {
			string actionKey = terraform.UIAction;
			if (buttonMap.TryGetValue(actionKey, out ButtonAndTooltip value)) {
				value.button.Visible = true;
				if (!TouchUI.Enabled) value.Tooltip = WorkerHint(unit, terraform, value.baseTooltip);
			} else {
				log.Warning("Could not find button " + actionKey);
			}
		}

		if (TouchUI.Enabled) LayoutOrders();
		this.Visible = !targeting;
	}

	private string WorkerHint(MapUnit unit, Terraform job, string title) {
		var tile = unit.location;
		string text = TrPlural("{1} ({0} turn)", "{1} ({0} turns)", unit.TurnsToCompleteTerraform(job), title);
		if (job.PreviewYields(unit.owner, tile) is { } preview) {
			string terrain = TrName(tile.overlayTerrainType.DisplayName);
			if (tile.overlayTerrainType != preview.Terrain) terrain += " → " + TrName(preview.Terrain.DisplayName);
			text += "\n" + TrFormat("Tile yield per turn · {0}", terrain);
			var (before, after, _) = preview;
			string Change(int from, int to) => from == to ? $"{from} → {to}" : $"{from} → {to}  ({to - from:+0;-0})";
			text += "\n" + TrFormat("Food: {0}", Change(before.Food, after.Food));
			text += "\n" + TrFormat("Shields: {0}", Change(before.Shields, after.Shields));
			text += "\n" + TrFormat("Commerce: {0}", Change(before.Commerce, after.Commerce));
		}
		if (tile.overlays.GetReplacementTarget(job) is { } previous)
			text += "\n" + TrFormat("Replaces {0}", Tr(previous.key.Capitalize()));
		if (job.BuildsAirfield() || job.BuildsInstallation())
			text += "\n" + Tr("Consumes participating workers");
		return text;
	}
}

// Edit a local copy. No row in this menu dispatches a unit action.
public partial class ShortcutMenu : RightClickMenu {
	internal ShortcutMenu(Game game, string unit, IEnumerable<string> choices, IEnumerable<string> saved,
			System.Func<string, string> caption, System.Action<List<string>> apply) : base(game, pinActions: true) {
		var pins = saved.Distinct().Take(TouchShortcuts.Limit).ToList();
		var title = new Label {
			CustomMinimumSize = new Vector2(420, 52), HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center, ClipText = true
		};
		title.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color("eadfbe") });
		title.AddThemeColorOverride("font_color", new Color("513b1c"));
		fixedActions.AddChild(title);
		fixedActions.MoveChild(title, 0);
		var rows = new Dictionary<string, Button>();
		void UpdatePins() {
			title.Text = TrFormat("{0} · Shortcuts {1}/{2}", unit, pins.Count, TouchShortcuts.Limit);
			foreach (var (key, button) in rows) {
				int index = pins.IndexOf(key);
				button.Text = (index < 0 ? "+   " : $"{index + 1}.   ") + caption(key);
				button.AddThemeColorOverride("font_color", new Color(index < 0 ? "352712" : "075fa1"));
				button.Disabled = index < 0 && pins.Count >= TouchShortcuts.Limit;
			}
		}
		foreach (string key in pins.Concat(choices).Distinct()) {
			var row = AddItem("", () => {
				if (!pins.Remove(key) && pins.Count < TouchShortcuts.Limit) pins.Add(key);
				UpdatePins();
			});
			row.CustomMinimumSize = new Vector2(400, 48);
			row.MouseFilter = MouseFilterEnum.Pass;
			row.AddThemeStyleboxOverride("disabled", row.GetThemeStylebox("normal"));
			row.AddThemeColorOverride("font_disabled_color", new Color("776e60"));
			rows.Add(key, row);
		}
		var footer = new HBoxContainer();
		fixedActions.AddChild(footer);
		void AddCommand(string label, System.Action action) {
			var button = AddItem(Tr(label), action, parent: footer);
			button.CustomMinimumSize = new Vector2(0, 48);
			button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			button.Alignment = HorizontalAlignment.Center;
		}
		AddCommand("Cancel", CloseAndDelete);
		AddCommand("Reset", () => { pins.Clear(); UpdatePins(); });
		AddCommand("Apply", () => { apply(pins); CloseAndDelete(); });
		UpdatePins();
		var screen = GetViewportRect().Size;
		Open(new Vector2(screen.X / 2 - 210, screen.Y));
	}
}
