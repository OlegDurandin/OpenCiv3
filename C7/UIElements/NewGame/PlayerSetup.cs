using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using C7GameData;
using C7Engine;
using C7Engine.Lua;
using C7GameData.Save;
using Serilog;
using static Localization;

public partial class PlayerSetup : Control {
	private static readonly ILogger log = LogManager.ForContext<PlayerSetup>();

	[Export] TextureRect background;

	[Export] GridContainer playerListContainer;
	ButtonGroup playerListButtonGroup = new();
	TextureRect leaderHead = new();
	Label country = new();
	Label details = new();
	Button descriptionButton;
	Button limitsButton;
	int aggressionOffset = GameSetup.AggressionFromSettings();
	[Export] Label civLabel;

	[Export] GridContainer opponentListContainer;
	List<OptionButton> opponentSelectors = new();

	[Export] GridContainer rulesContainer;

	[Export] GridContainer difficultyContainer;

	ButtonGroup difficultyButtonGroup = new();

	[Export] TextureButton confirm;
	[Export] TextureButton cancel;

	[Export] Label loadingLabel;

	SaveGame save;

	Civilization selectedCivilization;
	Difficulty selectedDifficulty;
	VictoryConditions victoryConditions;

	// Called when the node enters the scene tree for the first time.
	public override void _Ready() {
		GlobalSingleton global = GetNode<GlobalSingleton>("/root/GlobalSingleton");
		save = global.SaveGame;

		FitBackground();
		Resized += FitBackground;
		playerListContainer.Columns = 2;
		var choices = new List<Civ3MenuButton>();
		string fallbackCiv = save.Civilizations.Any(x => x.name == "Netherlands") ? "Netherlands" : save.Civilizations[1].name;
		string lastCiv = C7Settings.GetSettingsValueOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.Civilization, fallbackCiv);
		string initiallySelectedCiv = save.Civilizations.Any(x => x.name == lastCiv) ? lastCiv : fallbackCiv;
		foreach (Civilization civ in save.Civilizations) {
			if (civ.isBarbarian) {
				continue;
			}

			Civ3MenuButton button = new() {
				Text = civ.name,
				FontSize = 14,
				textPosition = Civ3MenuButton.TextPosition.TextLeftOfIcon,
				ButtonGroup = playerListButtonGroup,
				ToggleMode = true,
			};
			button.Pressed += () => {
				selectedCivilization = civ;
				UpdateOpponentSelectors();
				DisplaySelectedLeader();
			};
			playerListContainer.AddChild(button);
			choices.Add(button);

			if (civ.name == initiallySelectedCiv) {
				button.ButtonPressed = true;
				selectedCivilization = civ;
			}
		}
		var random = new Civ3MenuButton(Civ3MenuButton.TextPosition.TextLeftOfIcon) {
			Text = Tr("Random"), FontSize = 14, TooltipText = Tr("Pick a random civilization"),
		};
		random.Pressed += () => {
			var rivals = CollectSelectedOpponents().Select(o => o.Name).ToHashSet();
			var available = choices.Where(b => !rivals.Contains(b.Text) && !b.ButtonPressed).ToList();
			if (available.Count > 0) {
				var pick = available[Random.Shared.Next(available.Count)];
				pick.ButtonPressed = true;
				pick.EmitSignal(BaseButton.SignalName.Pressed);
			}
		};
		playerListContainer.AddChild(random);
		foreach (var choice in choices.Append(random)) {
			FitName(choice, 155);
		}
		AddPortraitPanel();
		DisplaySelectedLeader();

		// Set up the options for opponents.
		AddOpponentSelectors(global.WorldCharacteristics.worldSize.numberOfCivs);

		// Set up game rules
		AddRules();
		AddAggressionButtons();

		// Set up the difficulty buttons
		difficultyContainer.Columns = save.Difficulties.Count;
		string fallbackDifficulty = save.Difficulties.Any(x => x.Name == "Regent") ? "Regent" : save.Difficulties[0].Name;
		string lastDifficulty = C7Settings.GetSettingsValueOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.Difficulty, fallbackDifficulty);
		string initiallySelectedDifficulty = save.Difficulties.Any(x => x.Name == lastDifficulty) ? lastDifficulty : fallbackDifficulty;
		foreach (Difficulty difficulty in save.Difficulties) {
			CenterContainer container = new();
			difficultyContainer.AddChild(container);

			Civ3MenuButton button = new(Civ3MenuButton.TextPosition.TextAboveIcon) {
				Text = difficulty.Name,
				FontSize = 14,
				ButtonGroup = difficultyButtonGroup,
				ToggleMode = true,
			};
			button.Pressed += () => { selectedDifficulty = difficulty; };
			container.AddChild(button);
			if (difficulty.Name == initiallySelectedDifficulty) {
				button.ButtonPressed = true;
				selectedDifficulty = difficulty;
			}
			container.CustomMinimumSize = new Vector2(856 / difficultyContainer.Columns, 0);
		}

		confirm.Pressed += CreateGame;
		cancel.Pressed += BackToMainMenu;
	}

	private void FitBackground() {
		float scale = Math.Min(Size.X / background.Size.X, Size.Y / background.Size.Y);
		if (scale <= 0) return;
		// Avoid resampling the original artwork for just a few extra pixels.
		if (scale >= 1 && scale < 1.08f) scale = 1;
		background.Scale = Vector2.One * scale;
		background.Position = ((Size - background.Size * scale) / 2).Round();
	}

	private void AddRules() {
		victoryConditions = save.ScenarioSearchPath != null ? save.VictoryConditions : VictoryConditions.FromSettings();
		rulesContainer.AddThemeConstantOverride("v_separation", 0);
		var defaults = new List<(Civ3Checkbox button, bool enabled)>();
		var standard = new Civ3MenuButton {
			Text = Tr("Standard rules"), Position = new Vector2(286, 472), FontSize = 13, ToggleMode = true,
		};
		background.AddChild(standard);

		void UpdateStandard() {
			standard.ButtonPressed = defaults.All(x => x.button.ButtonPressed == x.enabled);
		}

		Civ3Checkbox Rule(string name, bool enabled, System.Action<bool> apply, bool defaultOn = false) {
			var button = new Civ3Checkbox { Text = Tr(name), ButtonPressed = enabled };
			rulesContainer.AddChild(button);
			button.FontSize = 13;
			button.CustomMinimumSize = new Vector2(301, 18);
			defaults.Add((button, defaultOn));
			button.Toggled += state => {
				apply(state);
				UpdateStandard();
			};
			return button;
		}

		var rules = victoryConditions;
		Rule("Allow Domination Victory", rules.AllowDominationVictory, v => rules.AllowDominationVictory = v, true);
		Rule("Elimination", rules.CityElimination, v => rules.CityElimination = v);
		Rule("Allow Space Race Victory", rules.AllowSpaceRaceVictory, v => rules.AllowSpaceRaceVictory = v, true);
		var regicide = Rule("Regicide", rules.Regicide, v => rules.Regicide = v);
		Rule("Allow Diplomatic Victory", rules.AllowDiplomaticVictory, v => rules.AllowDiplomaticVictory = v, true);
		var massRegicide = Rule("Mass Regicide", rules.MassRegicide, v => rules.MassRegicide = v);
		regicide.Toggled += on => { if (on) massRegicide.ButtonPressed = false; };
		massRegicide.Toggled += on => { if (on) regicide.ButtonPressed = false; };
		Rule("Allow Conquest Victory", rules.AllowConquestVictory, v => rules.AllowConquestVictory = v, true);
		Rule("Victory Point Scoring", rules.VictoryLocations, v => rules.VictoryLocations = v);
		Rule("Allow Cultural Victory", rules.AllowCulturalVictory, v => rules.AllowCulturalVictory = v, true);
		Rule("Respawn AI Players", rules.RespawnAI, v => rules.RespawnAI = v);
		Rule("Allow Wonder Victory", rules.AllowWonderVictory, v => rules.AllowWonderVictory = v, true);
		Rule("Preserve Random Seed", rules.PreserveRandomSeed, v => rules.PreserveRandomSeed = v, true);
		rulesContainer.AddChild(new Control { MouseFilter = MouseFilterEnum.Ignore });
		Rule("Culturally Linked Starts", rules.CulturallyLinkedStart, v => rules.CulturallyLinkedStart = v);
		// The two-column rules grid is full. Use the free space in its header.
		bool fast = save.ScenarioSearchPath != null ? save.Rules.AcceleratedProduction == true : C7Settings.GetBoolOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AcceleratedProduction, false);
		save.Rules.AcceleratedProduction = fast;
		var speed = new Civ3Checkbox {
			Text = Tr("Accelerated production"), ButtonPressed = fast,
			Position = new Vector2(477, 472)
		};
		background.AddChild(speed);
		speed.FontSize = 13;
		speed.CustomMinimumSize = new Vector2(224, 20);
		defaults.Add((speed, false));
		speed.Toggled += enabled => {
			save.Rules.AcceleratedProduction = enabled;
			UpdateStandard();
		};
		standard.Pressed += () => {
			foreach (var (button, enabled) in defaults) button.ButtonPressed = enabled;
			UpdateStandard();
		};
		UpdateStandard();
	}

	private void AddAggressionButtons() {
		var title = new Label {
			Text = Tr("AI aggression"), Position = new Vector2(774, 471), Size = new Vector2(186, 21),
			HorizontalAlignment = HorizontalAlignment.Center,
		};
		title.AddThemeFontSizeOverride("font_size", 15);
		background.AddChild(title);
		var group = new ButtonGroup();
		string[] levels = ["Least aggressive", "Less aggressive", "Normal", "More aggressive", "Most aggressive"];
		for (int i = 0; i < levels.Length; ++i) {
			int offset = i - 2;
			var choice = new Civ3MenuButton {
				Text = Tr(levels[i]), Position = new Vector2(789, 510 + 23 * i),
				FontSize = 13, ToggleMode = true, ButtonGroup = group, ButtonPressed = aggressionOffset == offset,
			};
			choice.Pressed += () => aggressionOffset = offset;
			background.AddChild(choice);
		}
	}

	private void BackToMainMenu() {
		if (save.ScenarioSearchPath != null) Util.setModPath("");
		GetTree().ChangeSceneToFile("res://UIElements/MainMenu/main_menu.tscn");
	}

	private void AddOpponentSelectors(int numberOfCivs) {
		int numOpponents = numberOfCivs - 1;
		// Two columns on larger maps, like the original game; Standard's
		// 7 rivals and fewer stay in a single column.
		int columns = numOpponents > 7 ? 2 : 1;
		opponentListContainer.Columns = columns;
		int rows = (numOpponents + columns - 1) / columns;
		List<SelectedOpponent> lastOpponents = GameSetup.OpponentsFromSettings(save.Civilizations, numOpponents);

		for (int i = 0; i < numOpponents; ++i) {
			var optionButton = new OptionButton {
				Alignment = HorizontalAlignment.Center, FitToLongestItem = false,
				ClipText = true, MouseDefaultCursorShape = CursorShape.PointingHand,
			};
			var popup = optionButton.GetPopup();
			StyleRivalSelector(optionButton, columns);
			popup.MaxSize = new Vector2I(popup.MaxSize.X, 300);
			popup.SetTransparentBackground(false);
			opponentSelectors.Add(optionButton);

			CenterContainer container = new();
			opponentListContainer.AddChild(container);
			container.AddChild(optionButton);

			container.CustomMinimumSize = new Vector2(312 / columns, Math.Max(28, 312 / rows));
			// A finger needs the whole row, or as much of it as there is.
			float height = TouchUI.Enabled ? Math.Min(44, container.CustomMinimumSize.Y - 3) : 24;
			optionButton.CustomMinimumSize = new Vector2(columns == 1 ? 252 : 150, height);

			optionButton.AddItem(SelectedOpponent.NONE);
			optionButton.AddItem(SelectedOpponent.RANDOM);
			foreach (Civilization civ in save.Civilizations) {
				if (civ.isBarbarian) {
					continue;
				}
				optionButton.AddItem(civ.name);
			}

			// Restore the selection of the last game, defaulting to Random.
			SelectedOpponent opponent = lastOpponents[i];
			string itemName = opponent switch {
				{ isNone: true } => SelectedOpponent.NONE,
				{ isRandom: true } => SelectedOpponent.RANDOM,
				_ => opponent.Name
			};
			int itemIndex = ItemIndexOf(optionButton, itemName);
			optionButton.Select(itemIndex >= 0 ? itemIndex : ItemIndexOf(optionButton, SelectedOpponent.RANDOM));

			for (int k = 0; k < popup.ItemCount; ++k) {
				popup.SetItemAsRadioCheckable(k, false);
				popup.SetItemAsCheckable(k, false);
			}

			optionButton.ItemSelected += _ => UpdateOpponentSelectors();
		}

		AddOpponentQuickButtons();
		UpdateOpponentSelectors();
	}

	private static void StyleRivalSelector(OptionButton button, int columns) {
		static StyleBoxFlat Frame(string fill, string dark, string light) {
			var frame = new StyleBoxFlat {
				BgColor = new Color(fill), BorderColor = new Color(dark),
				ContentMarginLeft = 5, ContentMarginRight = 5, ContentMarginTop = 1, ContentMarginBottom = 1,
				ShadowColor = new Color(light), ShadowSize = 1, ShadowOffset = Vector2.One,
			};
			frame.SetBorderWidthAll(1);
			return frame;
		}
		// Inset fields with a shaded top edge, like the surrounding parchment.
		static StyleBoxTexture Inset(string fill) {
			var texture = new GradientTexture2D {
				Width = 8, Height = 24, FillTo = Vector2.Down,
				Gradient = new Gradient {
					Offsets = [0f, .08f, .24f, .90f, 1f],
					Colors = [new Color("554c38"), new Color("afa588"), new Color(fill),
						new Color(fill), new Color("fff7de")],
				},
			};
			return new StyleBoxTexture {
				Texture = texture, ContentMarginLeft = 5, ContentMarginRight = 5,
				ContentMarginTop = 1, ContentMarginBottom = 1,
			};
		}
		var normal = Inset("e6ddbf");
		var hover = Inset("fff1c8");
		button.AddThemeStyleboxOverride("normal", normal);
		foreach (string state in new[] { "pressed", "hover", "hover_pressed", "focus" })
			button.AddThemeStyleboxOverride(state, hover);
		foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color" })
			button.AddThemeColorOverride(state, new Color("302515"));
		button.AddThemeFontSizeOverride("font_size", columns == 1 ? 14 : 12);
		button.AddThemeConstantOverride("modulate_arrow", 1);
		button.Draw += () => {
			float h = button.Size.Y;
			button.DrawLine(Vector2.Zero, new Vector2(0, h), new Color("8d8164"));
			button.DrawLine(new Vector2(button.Size.X, 0), button.Size, new Color("8d8164"));
			var arrow = new Rect2(button.Size.X - 21, (h - 18) / 2, 18, 18);
			button.DrawRect(arrow, new Color("706850"));
			button.DrawRect(arrow, new Color("b9aa81"), false);
			var center = arrow.GetCenter();
			button.DrawColoredPolygon([center + new Vector2(-6, -2), center + new Vector2(6, -2),
				center + new Vector2(0, 4)], new Color("302719"));
		};

		var menu = button.GetPopup();
		menu.AddThemeStyleboxOverride("panel", Frame("fff5d8", "806b44", "352b20"));
		menu.AddThemeStyleboxOverride("hover", Frame("e6cf96", "9c783e", "fff5d8"));
		menu.AddThemeColorOverride("font_color", new Color("332a18"));
		menu.AddThemeColorOverride("font_hover_color", new Color("074f79"));
		menu.AddThemeColorOverride("font_disabled_color", new Color("998e74"));
		menu.AddThemeFontSizeOverride("font_size", 14);
	}

	private void AddOpponentQuickButtons() {
		HBoxContainer container = new() {
			Position = new Vector2(630, 433),
			Size = new Vector2(321, 24),
			Alignment = BoxContainer.AlignmentMode.Center,
		};
		container.AddThemeConstantOverride("separation", 18);
		background.AddChild(container);

		Civ3MenuButton allNone = new() { Text = Tr("All NONE"), FontSize = 13 };
		allNone.Pressed += () => SetAllOpponents(SelectedOpponent.NONE);
		container.AddChild(allNone);

		Civ3MenuButton allRandom = new() { Text = Tr("All Random"), FontSize = 13 };
		allRandom.Pressed += () => SetAllOpponents(SelectedOpponent.RANDOM);
		container.AddChild(allRandom);
	}

	private void SetAllOpponents(string name) {
		foreach (OptionButton ob in opponentSelectors) {
			ob.Select(ItemIndexOf(ob, name));
		}
		UpdateOpponentSelectors();
	}

	private static int ItemIndexOf(OptionButton ob, string text) {
		for (int i = 0; i < ob.ItemCount; ++i) {
			if (ob.GetItemText(i) == text) {
				return i;
			}
		}
		return -1;
	}

	private void UpdateOpponentSelectors() {
		HashSet<string> taken = [selectedCivilization.name];
		foreach (var selector in opponentSelectors) {
			string name = selector.GetItemText(selector.Selected);
			if (name != SelectedOpponent.NONE && name != SelectedOpponent.RANDOM && !taken.Add(name)) {
				selector.Select(ItemIndexOf(selector, SelectedOpponent.RANDOM));
			}
		}
		foreach (var selector in opponentSelectors) {
			for (int i = 0; i < selector.ItemCount; ++i) {
				selector.SetItemDisabled(i, i != selector.Selected && taken.Contains(selector.GetItemText(i)));
			}
			selector.TooltipText = Tr(selector.GetItemText(selector.Selected));
		}
	}

	// Fit only the long translated names. Every other row keeps the full font size.
	private void FitName(Civ3MenuButton button, int width) {
		var font = GetThemeFont("font", "Label");
		while (button.FontSize > 10 && font.GetStringSize(Tr(button.Text), fontSize: button.FontSize).X > width - 25) {
			button.FontSize--;
		}
		button.CustomMinimumSize = new Vector2(width, 20);
	}

	private void AddPortraitPanel() {
		var frame = Popup.CreateBackground(200, 240);
		frame.Position = new Vector2(414, 25);
		background.AddChild(frame);

		var medallion = new Control { Size = new Vector2(200, 210) };
		frame.AddChild(medallion);
		medallion.Draw += () => {
			Vector2 center = new(100, 106);
			medallion.DrawCircle(center + new Vector2(0, 2), 97, new Color("57472f"), true, -1, true);
			medallion.DrawCircle(center, 96, new Color("d3b46e"), true, -1, true);
			medallion.DrawCircle(center, 94, new Color("735a30"), true, -1, true);
			medallion.DrawCircle(center, 92, new Color("ffedb9"), true, -1, true);
			medallion.DrawCircle(center, 91, new Color("31271b"), true, -1, true);
		};
		leaderHead.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
		leaderHead.Size = new Vector2(180, 180);
		leaderHead.Position = new Vector2(10, 16);
		leaderHead.TextureFilter = TextureFilterEnum.Linear;
		medallion.AddChild(leaderHead);
		country.Position = new Vector2(4, 206);
		country.Size = new Vector2(192, 28);
		country.HorizontalAlignment = HorizontalAlignment.Center;
		country.VerticalAlignment = VerticalAlignment.Center;
		country.AddThemeFontSizeOverride("font_size", 16);
		country.AddThemeColorOverride("font_color", new Color("49351b"));
		medallion.AddChild(country);

		var scroll = new ScrollContainer {
			Position = new Vector2(10, 10), Size = new Vector2(180, 220),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, Visible = false,
		};
		frame.AddChild(scroll);
		details.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		details.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		details.SizeFlagsVertical = SizeFlags.ShrinkCenter;
		details.HorizontalAlignment = HorizontalAlignment.Center;
		details.AddThemeFontSizeOverride("font_size", 13);
		details.AddThemeConstantOverride("line_spacing", -2);
		scroll.AddChild(details);

		var tabs = new ButtonGroup { AllowUnpress = true };
		Button Tab(string caption, int y) {
			var button = new Button {
				Text = Tr(caption), ButtonGroup = tabs, ToggleMode = true,
				Position = new Vector2(461, y), Size = new Vector2(104, 20),
				MouseDefaultCursorShape = CursorShape.PointingHand,
			};
			if (TouchUI.Enabled) {
				// The painted plates are 37 apart: share the space between them.
				button.Position -= new Vector2(8, 8);
				button.Size = new Vector2(120, 36);
				foreach (string state in new[] { "normal", "hover", "focus" }) button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
			}
			button.AddThemeStyleboxOverride("pressed", new StyleBoxEmpty());
			button.AddThemeFontSizeOverride("font_size", 13);
			button.Pressed += () => {
				bool showDetails = tabs.GetPressedButton() != null;
				medallion.Visible = !showDetails;
				scroll.Visible = showDetails;
				scroll.ScrollVertical = 0;
				DisplaySelectedLeader();
			};
			background.AddChild(button);
			return button;
		}
		descriptionButton = Tab("Description", 384);
		limitsButton = Tab("Limits", 421);
	}

	private void DisplaySelectedLeader() {
		var civ = selectedCivilization;
		leaderHead.Texture = TextureLoader.Load("leader_heads", civ, useCache: true);
		country.Text = TrName(civ.name);
		string traits = string.Join(", ", civ.traits.Select(t => Tr(t.ToString())));
		civLabel.Text = TrFormat("{0} of the {1}\n({2})", TrName(civ.leader), TrNoun(civ), traits);

		if (descriptionButton.ButtonPressed) {
			var techs = save.Techs.Where(t => civ.startingTechs.Contains(t.id)).Select(t => TrName(t.Name));
			var units = save.UnitPrototypes.Where(u => u.flags.Contains(SaveUnitPrototype.Flag.StartsGoldenAge)
				&& u.producibleBy.Contains(civ.name)).Select(u => TrName(u.name));
			details.Text = string.Join("\n\n", new[] {
				TrName(civ.name),
				Tr("Capital") + "\n" + TrName(civ.cityNames.FirstOrDefault()),
				Tr("Starting technologies") + "\n" + string.Join(", ", techs),
				Tr("Unique unit") + "\n" + string.Join(", ", units),
			});
		} else if (limitsButton.ButtonPressed) {
			var rules = save.Rules;
			int width = GetNode<GlobalSingleton>("/root/GlobalSingleton").WorldCharacteristics.worldSize.width;
			long culture = (long)rules.AllCitiesCultureWin * width / CulturalVictory.StandardMapWidth;
			details.Text = string.Join("\n\n", new[] {
				TrFormat("Turn limit — {0}", save.TimeOptions.turnLimit),
				TrFormat("Domination\n{0}% of land, {1}% of population", rules.DominationTerrainPercent, rules.DominationPopulationPercent),
				TrFormat("Culture\n{0} in one city\n{1} nationwide", rules.OneCityCultureWin, culture),
				TrFormat("Victory points — {0}", rules.VictoryPointLimit),
			});
		}
	}

	private List<SelectedOpponent> CollectSelectedOpponents() {
		List<SelectedOpponent> opponents = [];

		foreach (OptionButton ob in opponentSelectors) {
			string selectedName = ob.GetItemText(ob.Selected);

			opponents.Add(selectedName switch {
				SelectedOpponent.NONE => new SelectedOpponent { isNone = true },
				SelectedOpponent.RANDOM => new SelectedOpponent { isRandom = true },
				_ => new SelectedOpponent { Name = selectedName },
			});
		}

		return opponents;
	}

	private void CreateGame() {
		List<SelectedOpponent> opponents = CollectSelectedOpponents();

		loadingLabel.Text = Tr("Loading...");
		loadingLabel.Visible = true;
		loadingLabel.MoveToFront();
		confirm.Disabled = cancel.Disabled = true;

		GlobalSingleton global = GetNode<GlobalSingleton>("/root/GlobalSingleton");

		GameSetup gameSetup = new() {
			playerCivilization = selectedCivilization,
			difficulty = selectedDifficulty,
			worldCharacteristics = global.WorldCharacteristics,
			opponents = opponents,
			aggressionOffset = aggressionOffset,
			victoryConditions = victoryConditions
		};

		if (save.ScenarioSearchPath == null) PersistGameSettings(gameSetup);

		// World generation can take a bit of time if multiple attempts are
		// needed, so we don't want to tie up the UI thread.
		Thread thread = new(() => {
			gameSetup.Populate(save);

			log.Information("opening map");
			CallDeferred(nameof(StartGame));
		});
		thread.Start();
	}

	private void PersistGameSettings(GameSetup gameSetup) {
		try {
			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.WorldSize, gameSetup.worldCharacteristics.worldSize.name);
			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.Landform, gameSetup.worldCharacteristics.landform.ToString());
			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.OceanCoverage, gameSetup.worldCharacteristics.oceanCoverage.ToString());
			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.Climate, gameSetup.worldCharacteristics.climate.ToString());
			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.Temperature, gameSetup.worldCharacteristics.temperature.ToString());
			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.Age, gameSetup.worldCharacteristics.age.ToString());
			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.Civilization, gameSetup.playerCivilization.name);
			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.Difficulty, gameSetup.difficulty.Name);

			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.BarbarianActivity, save.BarbarianInfo.barbarianActivity.ToString());

			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.Aggression, gameSetup.aggressionOffset.ToString());
			List<SelectedOpponent> ops = gameSetup.opponents;
			string opponentsValue = string.Join("|", ops.Select(o => o switch {
				{ isNone: true } => SelectedOpponent.NONE,
				{ isRandom: true } => SelectedOpponent.RANDOM,
				_ => o.Name
			}));
			C7Settings.SetValue(C7Settings.LastGame.SectionName, C7Settings.LastGame.Opponents, opponentsValue);

			C7Settings.SetBool(C7Settings.Rules.SectionName, C7Settings.Rules.AcceleratedProduction, save.Rules.AcceleratedProduction == true);
			PersistVictoryConditions(gameSetup.victoryConditions);

			C7Settings.SaveSettings();
		} catch (Exception e) {
			log.Error(e, "Failed to persist game settings to C7.ini");
		}
	}

	private void PersistVictoryConditions(VictoryConditions vcs) {
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.AllowDominationVictory, vcs.AllowDominationVictory.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.AllowConquestVictory, vcs.AllowConquestVictory.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.AllowDiplomaticVictory, vcs.AllowDiplomaticVictory.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.AllowSpaceRaceVictory, vcs.AllowSpaceRaceVictory.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.AllowCulturalVictory, vcs.AllowCulturalVictory.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.AllowWonderVictory, vcs.AllowWonderVictory.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.Regicide, vcs.Regicide.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.MassRegicide, vcs.MassRegicide.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.CityElimination, vcs.CityElimination.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.VictoryPointScoring, vcs.VictoryLocations.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.RespawnAIPlayers, vcs.RespawnAI.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.CulturallyLinkedStart, vcs.CulturallyLinkedStart.ToString());
		C7Settings.SetValue(C7Settings.Rules.SectionName, C7Settings.Rules.PreserveRandomSeed, vcs.PreserveRandomSeed.ToString());
	}

	private void StartGame() {
		GetTree().ChangeSceneToFile("res://C7Game.tscn");
	}
}
