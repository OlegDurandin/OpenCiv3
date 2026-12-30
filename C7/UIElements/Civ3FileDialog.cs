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
	private TouchFilePicker picker;
	internal bool IsOpen => Visible || picker != null;
	internal event Action Resolved;

	// If true, go to scenario setup after loading, for scenarios.
	public bool GoToScenarioSetupAfterLoading = false;

	public override void _Ready() {
		base._Ready();
		log = LogManager.ForContext<Civ3FileDialog>();

		FileMode = FileDialog.FileModeEnum.OpenFile;
		Access = AccessEnum.Filesystem;

		Global = GetNode<GlobalSingleton>("/root/GlobalSingleton");
		FileSelected += OnFileSelected;
		Canceled += Resolve;
	}

	public void ShowPicker(bool saving = false, string suggestedName = null) {
		if (IsOpen) return;
		FileMode = saving ? FileModeEnum.SaveFile : FileModeEnum.OpenFile;
		if (!TouchUI.Enabled) {
			if (saving) SavePaths.EnsureSaveFolderExists();
			if (!GoToScenarioSetupAfterLoading) {
				CurrentDir = saving ? SavePaths.SaveFolder : SavePaths.LatestSaveDirectory;
				string name = saving ? suggestedName : SavePaths.LatestSaveFileName;
				if (!string.IsNullOrEmpty(name)) CurrentFile = name;
			}
			Popup();
			return;
		}

		picker = new TouchFilePicker();
		picker.Canceled += Resolve;
		picker.Chosen += OnFileSelected;
		GetParent().AddChild(picker);
		picker.Open(GoToScenarioSetupAfterLoading ? Path.Combine(Util.Civ3Root, "Conquests") : SavePaths.SaveFolder,
			saving, GoToScenarioSetupAfterLoading, suggestedName);
	}

	private void Resolve() {
		picker?.QueueFree();
		picker = null;
		Resolved?.Invoke();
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
			if (picker != null) {
				picker.ShowError(ex is QueryCiv3.UnsupportedEditionException ? Tr(ex.Message) : Tr("Not a valid save file"));
				return false;
			}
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
			if (!GoToScenarioSetupAfterLoading && !TryRead(path)) {
				if (picker == null) Resolve();
				return;
			}
			Resolve();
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
			try {
				EngineStorage.ReadGameData((GameData gameData) => SaveManager.Save(gameData, path));
				C7Settings.SetLatestSave(Path.GetFileName(path));
			} catch (Exception ex) when (picker != null) {
				log.Error(ex, "Could not save {Path}", path);
				picker.ShowError(Tr("Could not save the game. Check the name and available space."));
				return;
			}
			Resolve();
		}
	}
}
