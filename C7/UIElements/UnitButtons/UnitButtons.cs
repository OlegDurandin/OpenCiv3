using Godot;
using System.Collections.Generic;
using C7Engine;
using C7GameData;
using Serilog;
using System.Linq;
using static Localization;

/*
 UnitButtons contains the buttons at the bottom of the game UI when viewing the
 map, and control unit actions. Clicking buttons triggers Input.ActionPress
 calls which are checked and handled in Game.processActions.
*/

public partial class UnitButtons : VBoxContainer {
	[Signal] public delegate void ActionRequestedEventHandler(string action);

	private ILogger log = LogManager.ForContext<UnitButtons>();

	// A record holding a button and the base tooltip (without any indication
	// of how many turns an action might take).
	public record ButtonAndTooltip(TextureButton button, string baseTooltip) {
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

	private void EndHold() {
		held = null;
		hint?.Hide();
		SetProcess(false);
	}

	public override void _Process(double delta) {
		if (held == null || !held.button.IsVisibleInTree() || !held.button.ButtonPressed) {
			EndHold();
			return;
		}
		if (Time.GetTicksMsec() - downAt < HoldMs || hint?.Visible == true || held.Tooltip.Length == 0) return;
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
		hint.Text = held.Tooltip;
		hint.Show();
		hint.ResetSize();
		float x = held.button.GetGlobalRect().GetCenter().X - hint.Size.X / 2;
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
		SetProcess(false);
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
			AddNewButton(specializedControls, tf.UIAction);
		}
	}

	private void AddNewButton(HBoxContainer row, string action) {
		TextureButton button = new();
		button.Hide();
		TextureLoader.SetButtonTextures(button, "ui.unit_control." + action);
		var tooltipText = C7Action.ToTooltip(action);
		var info = new ButtonAndTooltip(button, tooltipText == null ? "" : Tr(tooltipText));
		info.Tooltip = info.baseTooltip;
		bool suppress = false;
		if (TouchUI.Enabled) {
			button.CustomMinimumSize = new Vector2(42, 44);
			button.StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered;
			button.ButtonDown += () => {
				EndHold();
				suppress = false;
				held = info;
				downAt = Time.GetTicksMsec();
				SetProcess(true);
			};
			button.ButtonUp += () => {
				// Remember the hold until the next press, including releases
				// between frames and presses interrupted by a selection change.
				suppress = held != info || Time.GetTicksMsec() - downAt >= HoldMs;
				if (held == info) EndHold();
			};
		}
		button.Pressed += () => {
			if (!suppress && (held != info || Time.GetTicksMsec() - downAt < HoldMs))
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
		this.Visible = false;
	}

	private void OnNewUnitSelected(ParameterWrapper<MapUnit> wrappedMapUnit) {
		UpdateButtons(wrappedMapUnit.Value);
	}

	private void OnUnitMoved(ParameterWrapper<MapUnit> wrappedMapUnit) {
		UpdateButtons(wrappedMapUnit.Value);
	}

	private void UpdateButtons(MapUnit unit) {
		EndHold();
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

		// Do the same thing for each available terraform, but update the button
		// tooltip to include how many turns it will take.
		foreach (Terraform terraform in unit.GetAvailableTerraforms()) {
			string actionKey = terraform.UIAction;
			if (buttonMap.TryGetValue(actionKey, out ButtonAndTooltip value)) {
				value.button.Visible = true;
				int turns = unit.TurnsToCompleteTerraform(terraform);
				value.Tooltip = TrPlural("{1} ({0} turn)", "{1} ({0} turns)", turns, value.baseTooltip);
			} else {
				log.Warning("Could not find button " + actionKey);
			}
		}

		this.Visible = true;
	}
}
