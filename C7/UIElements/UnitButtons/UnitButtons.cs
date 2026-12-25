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
	public record ButtonAndTooltip(TextureButton button, string baseTooltip, Terraform job = null) {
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

	// The iPad host reports hover only. It never injects a tap, changes the
	// pointer position, or issues orders. Older exports can still use holds.
	private unsafe bool TryPencilPosition(out Vector2 point) {
		point = default;
		if (pencilHover == 0) return false;
		float x, y;
		var read = (delegate* unmanaged[Cdecl]<float*, float*, int>)pencilHover;
		if (read(&x, &y) == 0) return false;
		Vector2 pixels = new Vector2(x, y) * GetWindow().Size;
		point = GetViewport().GetScreenTransform().AffineInverse() * pixels;
		return true;
	}

	private void EndHold() {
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
		if (held == null) return;
		// Godot dispatches the emulated mouse release before the original
		// touch cancellation. Invalidate the press before the GUI sees it.
		if (input is InputEventMouseButton { Canceled: true } or InputEventScreenTouch { Canceled: true }
				or InputEventScreenTouch { Pressed: true, Index: > 0 }) {
			EndHold();
			return;
		}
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
			if (!info.button.Visible || info.button.Disabled || !info.button.GetGlobalRect().HasPoint(point)) continue;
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

		SetUpTerraformButtons();

		AddNewButton(specializedControls, C7Action.UnitAutomate);
		AddNewButton(specializedControls, C7Action.UnitAutomatePollution);

		// Row index 4 and later not yet added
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
		TextureButton button = new();
		button.Hide();
		TextureLoader.SetButtonTextures(button, "ui.unit_control." + action);
		var tooltipText = C7Action.ToTooltip(action);
		var info = new ButtonAndTooltip(button, tooltipText == null ? "" : Tr(tooltipText), job);
		info.Tooltip = info.baseTooltip;
		if (TouchUI.Enabled) {
			button.CustomMinimumSize = new Vector2(42, 44);
			button.StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered;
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
			if (!TouchUI.Enabled || (held == info && !dragged && Time.GetTicksMsec() - downAt < HoldMs))
				EmitSignal(SignalName.ActionRequested, action);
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
		if (!unit.CanBeActive()) return;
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
