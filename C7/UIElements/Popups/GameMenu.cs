using System;
using System.Linq;
using Godot;
using Serilog;

public partial class GameMenu : Popup {
	public GameMenu() {
		alignment = BoxContainer.AlignmentMode.Center;
		margins = new Margins(top: 100);
	}

	public override void _Ready() {
		base._Ready();

		AddTexture(370, 300);
		AddBackground(370, 300);

		AddHeader(Tr("Main Menu"), 10);

		// Note: Enable buttons as the features are implemented

		Tuple<string, Action>[] buttons = [
			new(Tr("Map"), ShowMap),
			new(Tr("Load Game"), Load),
			// new("New Game (Ctrl-Shift-Q)", NewGame),
			// TODO: Quick Start?
			new(Tr("Preferences (Ctrl-P)"), OpenPreferences),
			new(Tr("Retire"), Retire),
			new(Tr("Save Game"), Save),
			new(Tr("Quit Game (ESC)"), Quit)
		];

		int verticalOffset = 60;
		int rowHeight = 25;

		var indexedButtons = buttons.Select((x, i) =>
			new { Label = x.Item1, Func = x.Item2, Idx = i });

		foreach (var button in indexedButtons) {
			AddButton(button.Label, verticalOffset + button.Idx * rowHeight, button.Func);
		}
	}

	private void Load() {
		GetParent().EmitSignal(PopupOverlay.SignalName.LoadGame);
	}

	private void Save() {
		GetParent().EmitSignal(PopupOverlay.SignalName.SaveGame);
	}


	private void ShowMap() { // i.e., Cancel: return from menu to game
		GetParent().EmitSignal(PopupOverlay.SignalName.HidePopup);
	}

	private void Retire() {
		GetParent().EmitSignal(PopupOverlay.SignalName.Retire);
	}

	private void Quit() {
		GetParent().EmitSignal(PopupOverlay.SignalName.Quit);
	}

	private void NewGame() {
		// TODO: Wire to a NewGame scene
	}

	private void OpenPreferences() {
		GetParent().EmitSignal(PopupOverlay.SignalName.OpenPreferences);
	}
}
