using Godot;
using System;
using System.IO;
using System.Linq;
using C7Engine;
using Serilog;

public partial class MainMenu : Node {
	private ILogger log;

	[Export]
	Civ3FileDialog LoadDialog;
	[Export]
	Control NoCiv3Options;
	[Export]
	FileDialog SetCiv3HomeDialog;
	[Export]
	Civ3FileDialog LoadScenarioDialog;
	[Export]
	MenuButtonContainer ButtonContainer;
	[Export]
	Preferences preferences;

	GlobalSingleton Global;

	public override void _EnterTree() {
		GlobalAudio.manager = GetNode<AudioManager>("/root/GlobalAudioManager");

		base._EnterTree();
	}

	public override void _Ready() {
		log = LogManager.ForContext<MainMenu>();
		log.Debug("enter MainMenu._Ready");

		// Log where we're loading data from and whether the original
		// Civilization III media was found. This makes path-related problems
		// (missing C7.ini, an unset civ3InstallDir) diagnosable from the log
		// instead of only showing up as missing or placeholder graphics.
		log.Information("Data dir: {GameDir}; settings: {SettingsFile}; civ3 install: {Civ3Root}; standalone media: {Standalone}, classic media available: {Classic}",
			GamePaths.BaseDir, C7Settings.SettingsFilePath, Util.Civ3Root,
			C7Settings.UseStandaloneMode(), ClassicGraphicsAvailable());

		DisplayServer.WindowSetTitle((string)ProjectSettings.GetSetting("application/config/name"));

		try {
			if (OS.HasFeature("ios")) {
				NoCiv3Options.Visible = false;
				ButtonContainer.Visible = false;
			}
			ConnectButtonSignals();
			AddLanguagePicker();
			DisplayTitleScreen();
			if (OS.HasFeature("ios"))
				log.Information("Main menu ready. Scenario selection visible: {Visible}", ButtonContainer.LoadScenario.IsVisibleInTree());
			PlayMusic();
		} catch (Exception ex) {
			log.Error(ex, "Could not set up the main menu");
			if (OS.HasFeature("ios") && !ButtonContainer.IsVisibleInTree()) {
				foreach (var child in NoCiv3Options.GetChildren().OfType<Control>())
					child.Hide();
				NoCiv3Options.AddChild(new Label { Text = Tr("Could not open the main menu.") + "\nOpenCiv3 / log.txt" });
				NoCiv3Options.Show();
			}
		}
	}

	private void AddLanguagePicker() {
		var row = new HBoxContainer { Name = "Languages" };
		GetNode<Control>("Control").AddChild(row);
		row.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
		row.GrowHorizontal = Control.GrowDirection.Begin;
		row.OffsetRight = -24;
		row.OffsetTop = 24;
		row.AddThemeConstantOverride("separation", 4);
		var group = new ButtonGroup();
		var normal = new StyleBoxFlat {
			BgColor = new Color("ffefc8"), BorderColor = new Color("8a683c")
		};
		normal.SetBorderWidthAll(2);
		normal.SetCornerRadiusAll(6);
		var selected = (StyleBoxFlat)normal.Duplicate();
		selected.BgColor = new Color("155639");
		selected.BorderColor = new Color("eed59d");
		foreach (string language in new[] { Localization.SourceLanguage, "ru" }) {
			var button = new Button {
				Name = language, Text = Localization.LanguageName(language),
				AutoTranslateMode = AutoTranslateModeEnum.Disabled,
				CustomMinimumSize = new Vector2(104, 46),
				ToggleMode = true, ButtonGroup = group
			};
			button.AddThemeFontSizeOverride("font_size", 17);
			button.AddThemeColorOverride("font_color", new Color("392610"));
			button.AddThemeColorOverride("font_hover_color", new Color("155639"));
			button.AddThemeColorOverride("font_focus_color", new Color("392610"));
			button.AddThemeStyleboxOverride("normal", normal);
			button.AddThemeStyleboxOverride("hover", normal);
			foreach (string state in new[] { "pressed", "hover_pressed" }) {
				button.AddThemeStyleboxOverride(state, selected);
				button.AddThemeColorOverride($"font_{state}_color", Colors.White);
			}
			button.Pressed += () => preferences.ChooseLanguage(language);
			row.AddChild(button);
		}
		void SyncSelection() {
			string current = TranslationServer.GetLocale().StartsWith("ru") ? "ru" : Localization.SourceLanguage;
			row.GetNode<Button>(current).ButtonPressed = true;
		}
		preferences.LanguageChanged += SyncSelection;
		SyncSelection();
	}

	private void DisplayTitleScreen() {
		// To pass data between scenes, putting path string in a global singleton and reading it later in createGame
		Global = GetNode<GlobalSingleton>("/root/GlobalSingleton");
		if (Global.StartupError != null)
			throw new InvalidOperationException("Could not load the game rules", Global.StartupError);
		Global.ResetLoadGameFields();

		if (!OS.HasFeature("ios"))
			LoadScenarioDialog.SetDirectoryForLoading(Path.Combine(Util.Civ3Root, "Conquests", "Scenarios"));
		LoadScenarioDialog.GoToScenarioSetupAfterLoading = true;

		if (!C7Settings.UseStandaloneMode() && !ClassicGraphicsAvailable()) {
			NoCiv3Options.Visible = true;
			ButtonContainer.Visible = false;
			return;
		}

		ButtonContainer.Visible = true;

		// TODO: enable buttons as features are implemented
		if (OS.HasFeature("ios")) {
			ButtonContainer.Exit.Visible = false;
			ButtonContainer.LoadScenario.Visible = !C7Settings.UseStandaloneMode() && ClassicGraphicsAvailable();
			SavePaths.EnsureSaveFolderExists();
			string checkpoint = Autosave.LatestCheckpoint(SavePaths.AutosaveFolder);
			if (checkpoint != null) {
				var resume = new Civ3MenuButton { Text = "Continue game" };
				resume.Pressed += () => {
					PlayButtonPressedSound();
					Global.ContinueCampaign = true;
					Global.LoadGamePath = checkpoint;
					GetTree().ChangeSceneToFile("res://C7Game.tscn");
				};
				ButtonContainer.AddChild(resume);
				ButtonContainer.MoveChild(resume, 0);
			}
		}
		ButtonContainer.Tutorial.Visible = false;

		SetToggleGraphicsText();

		// We can't toggle to using civ3 graphics in standalone mode.
		if (C7Settings.UseStandaloneMode() && !ClassicGraphicsAvailable()) {
			ButtonContainer.ToggleGraphics.Visible = false;
		}

		// Hide if valid path is present as proven by reaching this point in code
		NoCiv3Options.Visible = false;
	}

	private void ConnectButtonSignals() {
		ButtonContainer.NewGame.Pressed += GoToWorldSetup;
		ButtonContainer.QuickStart.Pressed += QuickStartGame;
		ButtonContainer.Tutorial.Pressed += QuickStartGame;
		ButtonContainer.LoadGame.Pressed += LoadGame;
		ButtonContainer.LoadScenario.Pressed += LoadScenario;
		ButtonContainer.HallOfFame.Pressed += HallOfFame;
		ButtonContainer.Preferences.Pressed += ShowPreferences;
		ButtonContainer.Credits.Pressed += showCredits;
		ButtonContainer.Exit.Pressed += _on_Exit_pressed;
		ButtonContainer.ToggleGraphics.Pressed += ToggleGraphicsPressed;
	}

	private void ToggleGraphicsPressed() {
		Global.ToggleStandaloneMode();
		GetTree().ChangeSceneToFile("res://UIElements/MainMenu/main_menu.tscn");
	}

	private bool ClassicGraphicsAvailable() {
		if (OS.HasFeature("ios"))
			return GamePaths.HasImportedMedia();

		if (string.IsNullOrEmpty(Util.Civ3Root)) {
			return false;
		}

		string[] basePaths = ["Conquests", "civ3PTW", ""];
		foreach (string basePath in basePaths) {
			string relPath = string.IsNullOrEmpty(basePath) ? "Art/buttonsFINAL.pcx" : $"{basePath}/Art/buttonsFINAL.pcx";
			if (Util.FileExistsIgnoringCase(Util.Civ3Root, relPath) != null) {
				return true;
			}
		}

		return false;
	}

	private void SetToggleGraphicsText() {
		if (C7Settings.UseStandaloneMode()) {
			ButtonContainer.ToggleGraphics.Text = "Use Civilization III Media";
		} else {
			ButtonContainer.ToggleGraphics.Text = "Use OpenCiv3 Media";
		}
	}

	public void GoToWorldSetup() {
		PlayButtonPressedSound();
		GetTree().ChangeSceneToFile("res://UIElements/NewGame/world_setup.tscn");
	}

	public void QuickStartGame() {
		log.Information("start game button pressed");
		PlayButtonPressedSound();
		QuickStartSetup.Init(Global);
		GetTree().ChangeSceneToFile("res://C7Game.tscn");
	}

	public void LoadGame() {
		log.Information("load game button pressed");
		PlayButtonPressedSound();
		LoadDialog.PrefillLoadWithLatestSave();
		LoadDialog.Popup();
	}

	public void LoadScenario() {
		log.Information("load scenario button pressed");
		PlayButtonPressedSound();
		if (OS.HasFeature("ios")) {
			string root = Path.Combine(Util.Civ3Root, "Conquests");
			string campaigns = Path.Combine(root, "Conquests");
			string custom = Path.Combine(root, "Scenarios");
			Directory.CreateDirectory(custom);
			LoadScenarioDialog.RootSubfolder = root;
			LoadScenarioDialog.Filters = ["*.biq,*.BIQ ; Civilization III"];
			LoadScenarioDialog.SetDirectoryForLoading(Directory.Exists(campaigns) ? campaigns : custom);
			LoadScenarioDialog.PopupCenteredRatio(0.82f);
			return;
		}
		LoadScenarioDialog.Popup();
	}

	public void showCredits() {
		log.Information("credits button pressed");
		GetTree().ChangeSceneToFile("res://UIElements/Credits/Credits.tscn");
	}

	public void HallOfFame() {
		PlayButtonPressedSound();
		var layer = new CanvasLayer();
		layer.AddChild(new HallOfFameView());
		AddChild(layer);
	}

	public void ShowPreferences() {
		PlayButtonPressedSound();
		preferences.ShowPreferences();
	}

	public void _on_Exit_pressed() {
		GetTree().Quit(); // no need to notify the scene tree
	}

	private void _on_SetCiv3Home_pressed() {
		SetCiv3HomeDialog.Popup();
	}

	private void _on_SetCiv3HomeDialog_dir_selected(string path) {
		Util.Civ3Root = path;
		C7Settings.SetValue(C7Settings.Locations.SectionName, C7Settings.Locations.Civ3InstallDir, path);
		C7Settings.SaveSettings();
		// This function should only be reachable if DisplayTitleScreen failed on previous runs, so should be OK to run here
		DisplayTitleScreen();
	}

	private void UseStandaloneModePressed() {
		Global.ActivateGameMode(GamePaths.standalone);
		DisplayTitleScreen();
	}

	private void PlayMusic() {
		GlobalAudio.manager.PlayMusic("menu.main_menu_1");
	}

	private void PlayButtonPressedSound() {
		GlobalAudio.manager.PlayUIAudio("buttons.button_1");
	}
}
