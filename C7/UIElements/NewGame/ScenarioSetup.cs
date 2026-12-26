using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using C7Engine;
using C7GameData.Save;
using Serilog;
using static Localization;

public partial class ScenarioSetup : Control {
	private static ILogger log = LogManager.ForContext<ScenarioSetup>();

	[Export] TextureRect background;

	[Export] GridContainer playerListContainer;
	List<Civilization> civilizations = new();
	Civilization civilization = null;
	ButtonGroup playerListButtonGroup = new();
	TextureRect leaderHead = new();
	[Export] Label civLabel;

	[Export] GridContainer difficultyContainer;

	Difficulty difficulty = null;
	ButtonGroup difficultyButtonGroup = new();

	[Export] TextureButton confirm;
	[Export] TextureButton cancel;

	[Export] Label loadingLabel;
	private SaveGame scenario;

	// Called when the node enters the scene tree for the first time.
	public override void _Ready() {
		cancel.Pressed += BackToMainMenu;
		if (OS.HasFeature("ios")) {
			confirm.Position = new Vector2(893, 713);
			cancel.Position = new Vector2(957, 713);
			confirm.Scale = cancel.Scale = Vector2.One * 2.25f;
		}
		try {
			scenario = GetSave();
			if (scenario.Map.tiles.Count == 0) {
				var global = GetNode<GlobalSingleton>("/root/GlobalSingleton");
				global.ResetLoadGameFields();
				global.PendingScenarioRules = scenario;
				CallDeferred(MethodName.OpenWorldSetup);
				return;
			}
			if (!scenario.Players.Any(p => p.canBePicked) || scenario.Difficulties.Count == 0)
				throw new InvalidOperationException("Scenario has no playable leaders or difficulties");
			SetUpChoices(scenario);
		} catch (Exception ex) {
			log.Error(ex, "Unable to load scenario");
			confirm.Disabled = true;
			var error = new AcceptDialog {
				Title = Tr("Load Scenario"),
				DialogText = Tr("Cannot open this scenario. Check that the BIQ contains a map and its media is installed.") + "\n" + Tr(ex.Message),
				DialogAutowrap = true,
				MinSize = new Vector2I(480, 0),
			};
			error.GetLabel().AddThemeColorOverride("font_color", Colors.White);
			error.Confirmed += BackToMainMenu;
			error.Canceled += BackToMainMenu;
			AddChild(error);
			error.PopupCentered();
		}
	}

	private void SetUpChoices(SaveGame save) {
		// Set up buttons for the civs the player can play as.
		civilizations = save.Civilizations;
		playerListContainer.Columns = (int)Math.Ceiling(civilizations.Count / 12.0);

		List<SavePlayer> pickablePlayers = save.Players.Where(p => p.canBePicked).ToList();
		string initiallySelectedCiv = pickablePlayers.First(p => p.canBePicked).civilization;

		foreach (SavePlayer player in pickablePlayers) {
			Civilization civ = civilizations.Find(c => c.name == player.civilization);

			Civ3MenuButton button = new() {
				Text = civ.name,
				FontSize = 12,
				textPosition = Civ3MenuButton.TextPosition.TextLeftOfIcon,
				ButtonGroup = playerListButtonGroup,
				ToggleMode = true,
			};
			button.Pressed += () => {
				this.civilization = civ;
				DisplaySelectedLeader();
			};
			playerListContainer.AddChild(button);

			if (civ.name == initiallySelectedCiv) {
				button.ButtonPressed = true;
				this.civilization = civ;
			}
		}
		background.AddChild(leaderHead);
		DisplaySelectedLeader();

		// Set up the difficulty buttons
		difficultyContainer.Columns = save.Difficulties.Count;
		// Regent, the third level; by name only in the English edition.
		string initiallySelectedDifficulty = save.Difficulties.Any(x => x.Name == "Regent") ? "Regent"
			: save.Difficulties[Math.Min(2, save.Difficulties.Count - 1)].Name;
		foreach (Difficulty difficulty in save.Difficulties) {
			CenterContainer container = new();
			difficultyContainer.AddChild(container);

			Civ3MenuButton button = new(Civ3MenuButton.TextPosition.TextAboveIcon) {
				Text = difficulty.Name,
				ButtonGroup = difficultyButtonGroup,
				ToggleMode = true,
			};
			button.Pressed += () => { this.difficulty = difficulty; };
			container.AddChild(button);
			if (difficulty.Name == initiallySelectedDifficulty) {
				button.ButtonPressed = true;
				this.difficulty = difficulty;
			}
			container.CustomMinimumSize = new Vector2(843.0f / difficultyContainer.Columns, 0);
		}

		confirm.Pressed += CreateGame;
	}

	private void BackToMainMenu() {
		Util.setModPath("");
		GetTree().ChangeSceneToFile("res://UIElements/MainMenu/main_menu.tscn");
	}

	private void DisplaySelectedLeader() {
		leaderHead.Texture = TextureLoader.Load("leader_heads", civilization);
		leaderHead.Scale = new Vector2(1.7f, 1.7f);
		leaderHead.SetPosition(new Vector2(414, 46));

		string traits = string.Join(", ", civilization.traits.Select(t => Tr(t.ToString())));
		civLabel.Text = TrFormat("{0} of the {1}\n({2})", TrName(civilization.leader), TrNoun(civilization), traits);
	}

	private void OpenWorldSetup() {
		GetTree().ChangeSceneToFile("res://UIElements/NewGame/world_setup.tscn");
	}

	private SaveGame GetSave() {
		string loadGamePath = GetNode<GlobalSingleton>("/root/GlobalSingleton").LoadGamePath;
		return ImportCiv3.ImportBiq(loadGamePath,
									GamePaths.DefaultBicPath,
									(string scenarioSearchPath) => {
										// See corresponding logic in Game.cs
										Util.setModPath(scenarioSearchPath);
										log.Debug("RelativeModPath ", scenarioSearchPath);
										return Util.Civ3MediaPath("Text/PediaIcons.txt");
									},
									(string scenarioSearchPath) => {
										Util.setModPath(scenarioSearchPath);
										return Util.Civ3MediaPath("Text/Civilopedia.txt");
									}, allowWorldGeneration: true);
	}

	private void CreateGame() {
		GlobalSingleton global = GetNode<GlobalSingleton>("/root/GlobalSingleton");
		loadingLabel.Visible = true;
		confirm.Disabled = cancel.Disabled = true;
		foreach (SavePlayer sp in scenario.Players) {
			sp.human = sp.civilization == this.civilization.name;
		}
		scenario.GameDifficulty = difficulty;
		global.SaveGame = scenario;

		log.Information("opening map");
		CallDeferred("StartGame");
	}

	private void StartGame() {
		GetTree().ChangeSceneToFile("res://C7Game.tscn");
	}
}
