using System;
using System.IO;
using C7Engine;
using C7GameData;
using Godot;
using Serilog;

[GlobalClass]
public partial class Civ3FileDialog : FileDialog {
	// An object for passing information (like save file paths) between scenes.
	GlobalSingleton Global;
	private ILogger log;

	// If true, go to scenario setup after loading, for scenarios.
	public bool GoToScenarioSetupAfterLoading = false;

	public override void _Ready() {
		base._Ready();
		log = LogManager.ForContext<Civ3FileDialog>();

		FileMode = FileDialog.FileModeEnum.OpenFile;
		Access = AccessEnum.Filesystem;

		Global = GetNode<GlobalSingleton>("/root/GlobalSingleton");
		FileSelected += OnFileSelected;
	}

	public void SetDirectoryForLoading(string absoluteDir) {
		CurrentDir = absoluteDir;
		FileMode = FileDialog.FileModeEnum.OpenFile;
	}

	public void SetDirectoryForSaving(string absoluteDir) {
		CurrentDir = absoluteDir;
		FileMode = FileDialog.FileModeEnum.SaveFile;
	}

	public void PrefillFileName(string fileName) {
		if (!string.IsNullOrEmpty(fileName)) {
			CurrentFile = fileName;
		}
	}

	public void PrefillLoadWithLatestSave() {
		SetDirectoryForLoading(SavePaths.LatestSaveDirectory);
		PrefillFileName(SavePaths.LatestSaveFileName);
	}

	// Reads the save before the current game or menu is left, so that a file
	// we can't open doesn't cost the player the game in progress.
	private bool TryRead(string path) {
		string modPath = Util.ModPath;
		try {
			Global.LoadedSave = SaveManager.LoadSave(path, GamePaths.DefaultBicPath, Game.PediaIconsPath, Game.CivilopediaTextPath);
			return true;
		} catch (Exception ex) {
			log.Error(ex, "Could not read {Path}", path);
			Util.setModPath(modPath);
			var error = new AcceptDialog {
				Title = Tr("Load Error"),
				DialogText = ex is QueryCiv3.UnsupportedEditionException ? Tr(ex.Message)
					: Tr("Not a valid save file") + "\n" + Tr(ex.Message),
				DialogAutowrap = true,
				MinSize = new Vector2I(480, 0),
			};
			error.GetLabel().AddThemeColorOverride("font_color", Colors.White);
			error.Confirmed += error.QueueFree;
			error.Canceled += error.QueueFree;
			GetParent().AddChild(error);
			error.PopupCentered();
			return false;
		}
	}

	private void OnFileSelected(string path) {
		if (FileMode == FileDialog.FileModeEnum.OpenFile) {
			log.Information($"loading {path}");
			// The scenario setup reads the file itself and reports what is wrong.
			if (!GoToScenarioSetupAfterLoading && !TryRead(path)) return;
			Global.LoadGamePath = path;
			if (GoToScenarioSetupAfterLoading) {
				GetTree().ChangeSceneToFile("res://UIElements/NewGame/scenario_setup.tscn");
			} else {
				GetTree().ChangeSceneToFile("res://C7Game.tscn");
			}
		} else {
			if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) {
				path = path + ".json";
			}

			log.Information($"Saving game to {path}");
			EngineStorage.ReadGameData((GameData gameData) => SaveManager.Save(gameData, path));
			C7Settings.SetLatestSave(Path.GetFileName(path));
		}
	}
}
