using Godot;
using C7GameData;
using C7Engine;

[GlobalClass]
public partial class StatusMenu : Control {
	[Signal] public delegate void ShowGameViewEventHandler();
	[Signal] public delegate void ShowSpecificAdvisorEventHandler(string advisorType);

	[Export] ConsoleButton openDiplomacy;
	[Export] ConsoleButton openEspionage;
	[Export] ConsoleButton openPalaceScreen;
	[Export] ConsoleButton openVictoryStatus;
	[Export] Advisors advisors;

	[Export] PopupOverlay popupOverlay;

	// On a touch screen: the same buttons, named and finger-sized, in a row
	// above the camera shortcuts, with the end of the turn beside them.
	private Button touchDiplomacy, touchEspionage;

	private void AddTouchButtons() {
		Hide();
		var row = new HBoxContainer { Name = "TouchStatusMenu", MouseFilter = MouseFilterEnum.Ignore };
		row.AddThemeConstantOverride("separation", 6);
		touchDiplomacy = AddTouchButton(row, "Diplomacy", openDiplomacy);
		touchEspionage = AddTouchButton(row, "Espionage", openEspionage);
		AddTouchButton(row, "Palace", openPalaceScreen);
		AddTouchButton(row, "Victory", openVictoryStatus);
		var endTurn = AddTouchButton(row, "End Turn", null);
		endTurn.Pressed += () => GetParent().GetNode<LowerRightInfoBox>("LowerRightInfoBox").EndTurn();
		// The parent is still setting up its children.
		Callable.From(() => {
			GetParent().AddChild(row);
			row.GrowHorizontal = GrowDirection.Begin;
			row.OffsetLeft = row.OffsetRight = 280;
			row.OffsetTop = -108;
			row.OffsetBottom = -64;
		}).CallDeferred();
	}

	private static Button AddTouchButton(HBoxContainer row, string text, ConsoleButton original) {
		var button = new Button {
			Text = Localization.Tr(text), FocusMode = FocusModeEnum.None,
			CustomMinimumSize = new Vector2(64, 44),
		};
		button.AddThemeFontSizeOverride("font_size", 14);
		foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color" })
			button.AddThemeColorOverride(state, new Color("493c23"));
		foreach (string state in new[] { "normal", "hover", "pressed" }) {
			var style = new StyleBoxFlat {
				BgColor = new Color(state == "pressed" ? "a7d4cb" : "ffefc2"), BorderColor = new Color("856741"),
				ContentMarginLeft = 8, ContentMarginRight = 8,
			};
			style.SetCornerRadiusAll(6);
			style.SetBorderWidthAll(2);
			button.AddThemeStyleboxOverride(state, style);
		}
		if (original != null)
			button.Pressed += () => original.EmitSignal(ConsoleButton.SignalName.Pressed);
		row.AddChild(button);
		return button;
	}

	public override void _Ready() {
		if (TouchUI.Enabled) AddTouchButtons();
		openDiplomacy.Pressed += OpenDiplomacyPopup;
		openEspionage.Pressed += () => {
			EmitSignal(SignalName.ShowSpecificAdvisor, C7Action.ShowForeignAdvisor);
			advisors.foreignAdvisor.OpenEspionage();
		};
		openPalaceScreen.Pressed += () => {
			EmitSignal(SignalName.ShowGameView, C7Action.ShowPalaceView);
		};
		openVictoryStatus.Pressed += () => {
			EmitSignal(SignalName.ShowGameView, C7Action.ShowVictoryStatusView);
		};
	}

	public override void _Process(double delta) {
		EngineStorage.ReadGameData((GameData gD) => {
			if (gD.observerMode) {
				return;
			}

			Player player = gD.GetFirstHumanPlayer();

			// Only show the diplomacy button if we have civs to talk to.
			if (player.playerRelationships.Count > 0) {
				openDiplomacy.ShowButton();
			} else {
				// After meeting a civ and revealed the button,
				// if that civ gets destroyed and we don't have any more relationships
				// with other civs (haven't met them yet) we should hide the button again.
				// It will be shown again when we meet another civ.
				openDiplomacy.HideButton();
			}
			if (touchDiplomacy != null) {
				touchDiplomacy.Visible = player.playerRelationships.Count > 0;
				touchEspionage.Visible = ForeignAdvisor.EspionageAvailable(gD, player);
			}

			if (ForeignAdvisor.EspionageAvailable(gD, player)) {
				openEspionage.ShowButton();
			} else {
				openEspionage.HideButton();
			}

			// TODO: Don't show the palace button if the player can't start building the palace
			openPalaceScreen.ShowButton();
			openVictoryStatus.ShowButton();
		});
	}

	private void OpenDiplomacyPopup() {
		new MsgDiplomacyPopUp().send();
	}
}
