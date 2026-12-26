using C7Engine;
using C7GameData;
using Godot;
using System.Collections.Generic;
using System.Linq;
using static C7Engine.MsgChooseResearch;
using static C7GameData.EraUtils;

[GlobalClass]
[Tool]
public partial class ScienceAdvisor : Control {

	[Export] public TextureRect background;
	public event System.Action<Tech> TechnologyHelpRequested;

	private ImageTexture AncientBackground;
	private ImageTexture MiddleBackground;
	private ImageTexture IndustrialBackground;
	private ImageTexture ModernBackground;

	private TextureButton _close;
	private TextureRect _advisorHead;
	private TextureButton _dialogBox;
	private Label _dialogBoxLabel;

	private BaseButton nextEra;
	private BaseButton previousEra;
	private Button queueMode, helpMode;
	private List<TechBox> techBoxes = new();

	// Stored separately so we can modify this without mutating the player.
	private string eraName;

	// store the last opened era window so next time we open the advisor, it opens at the same era window
	private static string lastOpenedEra = string.Empty;

	public ScienceAdvisor() {
		MouseFilter = MouseFilterEnum.Stop;
	}

	public override void _Ready() {
		this.CreateUI();
	}

	private void CreateUI() {
		// science_industrial_new is used as the industrial tech tree is
		// different from vanilla civ3.
		AncientBackground = TextureLoader.Load("advisors.science.background.ancient");
		MiddleBackground = TextureLoader.Load("advisors.science.background.middle");
		IndustrialBackground = TextureLoader.Load("advisors.science.background.industrial");
		ModernBackground = TextureLoader.Load("advisors.science.background.modern");

		_advisorHead = AdvisorUtils.CreateAdvisorHead(background, AdvisorHead.Advisor.Science);
		_close = AdvisorUtils.CreateExitButton(background);
		_close.Pressed += () => { this.GetParent<Advisors>().OnHide(); };
		(_dialogBox, _dialogBoxLabel) = AdvisorUtils.CreateAdvisorDialogBox(background);

		AdvisorUtils.CreateAdvisorTitle(background, AncientBackground.GetWidth(), Tr("SCIENCE ADVISOR"));

		if (TouchUI.Enabled) CreateTouchControls();
		else {
			CreatePreviousEraButton();
			CreateNextEraButton();
		}
	}

	private void CreateTouchControls() {
		var modes = new ButtonGroup();
		Button Tab(string text, int x, int width, string tip = null) {
			var button = new Button {
				Position = new(x, 720), Size = new(width, 44), Text = text,
				FocusMode = FocusModeEnum.None, ClipText = true, ToggleMode = tip != null
			};
			if (tip != null) {
				button.ButtonGroup = modes;
				button.Toggled += active => { if (active) _dialogBoxLabel.Text = tip; };
			}
			button.AddThemeFontSizeOverride("font_size", 15);
			foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed" }) {
				bool selected = state.EndsWith("pressed");
				var style = new StyleBoxFlat {
					BgColor = new(selected ? "155635" : state == "hover" ? "f2dfb6" : "fff1cf"), BorderColor = new("886639")
				};
				style.SetBorderWidthAll(1);
				button.AddThemeStyleboxOverride(state, style);
				button.AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color", selected ? Colors.White : new("392610"));
			}
			background.AddChild(button);
			return button;
		}
		previousEra = Tab("← " + Tr("Previous Era"), 8, 166);
		previousEra.Pressed += () => ChangeEraAndDrawTree(-1);
		var research = Tab(Tr("Research"), 180, 103, Tr("Tap to research. Hold a technology for help."));
		queueMode = Tab(Tr("+ Queue"), 289, 114, Tr("Tap to add to the queue. Hold a technology for help."));
		helpMode = Tab(Tr("Technology help"), 409, 126, Tr("Tap a technology to read its effects."));
		linksMode = Tab(Tr("Links"), 541, 86, LinkPrompt);
		linksMode.Toggled += active => { if (!active) ClearLinks(); };
		planButton = Tab(Tr("Research plan"), 633, 144);
		planButton.Pressed += OpenPlan;
		Hidden += () => { ClosePlan(); ClearLinks(); };
		nextEra = Tab(Tr("Next Era") + " →", 783, 149);
		nextEra.Pressed += () => ChangeEraAndDrawTree(1);
		research.ButtonPressed = true;
	}

	private void CreatePreviousEraButton() {
		var button = new TextureButton();
		previousEra = button;
		TextureLoader.SetButtonTextures(button, "advisors.science.navigation.button");
		previousEra.SetPosition(new Vector2(512 - 128 - 100, 720));
		background.AddChild(previousEra);
		previousEra.Pressed += () => { ChangeEraAndDrawTree(-1); };

		TextureRect leftArrow = new() {
			Texture = TextureLoader.Load("advisors.science.navigation.arrow_previous")
		};
		previousEra.AddChild(leftArrow);
		leftArrow.SetPosition(new Vector2(-44, 13));

		Label previousEraLabel = new();
		previousEra.AddChild(previousEraLabel);
		previousEraLabel.SetTextAndCenterLabel(Tr("Previous Era"));
		previousEraLabel.Position += new Vector2(0, 7);
	}

	private void CreateNextEraButton() {
		var button = new TextureButton();
		nextEra = button;
		TextureLoader.SetButtonTextures(button, "advisors.science.navigation.button");
		nextEra.SetPosition(new Vector2(512 + 100, 720));
		background.AddChild(nextEra);
		nextEra.Pressed += () => { ChangeEraAndDrawTree(1); };

		TextureRect rightArrow = new() {
			Texture = TextureLoader.Load("advisors.science.navigation.arrow_next")
		};
		nextEra.AddChild(rightArrow);
		rightArrow.SetPosition(new Vector2(129, 13));

		Label nextEraLabel = new();
		nextEra.AddChild(nextEraLabel);
		nextEraLabel.SetTextAndCenterLabel(Tr("Next Era"));
		nextEraLabel.Position += new Vector2(0, 7);
	}

	private void LoadTechTree() {
		EngineStorage.ReadGameData((GameData gameData) => {
			List<Tech> allTechs = gameData.techs;
			Player player = gameData.GetFirstHumanPlayer();
			eraName = string.IsNullOrEmpty(lastOpenedEra) ? player.eraCivilopediaName : lastOpenedEra;
			this.DrawTechTree(eraName, player, allTechs, player.GetAvailableTechsToResearch(allTechs));
		});
	}

	void DrawTechTree(string eraName, Player player, List<Tech> allTechs, List<Tech> availableTechsToResearch) {
		ClearLinks();
		// clear all tech-box items so we don't draw new ones over the old ones
		foreach (TechBox tb in techBoxes) {
			background.RemoveChild(tb);
			tb.QueueFree();
		}
		techBoxes.Clear();

		HashSet<ID> knownTechs = player.knownTechs;
		previousEra.Show();
		nextEra.Show();

		lastOpenedEra = eraName;

		Queue<Tech> queue = player.ResearchQueue;
		if (planButton != null) {
			ClosePlan();
			planButton.Text = $"{Tr("Research plan")} · {queue.Count}";
			planButton.Disabled = queue.Count == 0;
		}

		// Set the tech background based on the player's era.
		if (eraName == ANCIENT_TIMES_CVLPD) {
			previousEra.Hide();
			background.Texture = AncientBackground;
		} else if (eraName == MIDDLE_AGES_CVLPD) {
			background.Texture = MiddleBackground;
		} else if (eraName == INDUSTRIAL_AGE_CVLPD) {
			background.Texture = IndustrialBackground;
		} else if (eraName == MODERN_ERA_CVLPD) {
			background.Texture = ModernBackground;
			nextEra.Hide();
		}
		_advisorHead.Texture = AdvisorHead.GetPopupImage(AdvisorHead.Advisor.Science, AdvisorHead.Mood.Happy, player.EraIndex());

		foreach (Tech tech in allTechs) {
			if (tech.EraCivilopediaName != eraName) {
				continue;
			}

			TechBox.TechState techState = TechBox.TechState.kBlocked;
			if (knownTechs.Contains(tech.id)) {
				techState = TechBox.TechState.kKnown;
			} else if (player.currentlyResearchedTech == tech.id) {
				techState = TechBox.TechState.kInProgress;
			} else if (queue.Count > 0 && queue.Contains(tech)) {
				techState = TechBox.TechState.kQueued;
			} else if (availableTechsToResearch.Contains(tech)) {
				techState = TechBox.TechState.kPossible;
			} else {
				techState = TechBox.TechState.kBlocked;
			}

			int queueNumber = queue.ToList().IndexOf(tech) + 1;

			TechBox techButton = new(tech, techState, queueNumber);
			techButton.SetPosition(new Vector2(tech.X, tech.Y));
			// Use a single release event so a hold never also selects research.
			ulong pressedAt = 0;
			bool inspect = helpMode != null && (techState == TechBox.TechState.kKnown
				|| GetEraIndex(tech.EraCivilopediaName) > player.EraIndex());
			if (queueMode != null)
				techButton.ButtonDown += () => pressedAt = Time.GetTicksMsec();
			techButton.GuiInput += input => {
				if (input is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }) {
					techButton.AcceptEvent();
					TechnologyHelpRequested?.Invoke(tech);
				}
			};
			techButton.Pressed += () => {
				bool held = pressedAt != 0 && Time.GetTicksMsec() - pressedAt >= 500;
				if (!held && linksMode?.ButtonPressed == true) {
					TraceLinks(tech, knownTechs);
					return;
				}
				if (inspect || helpMode?.ButtonPressed == true || held) {
					TechnologyHelpRequested?.Invoke(tech);
					return;
				}
				bool append = queueMode?.ButtonPressed == true || Input.IsKeyPressed(Key.Shift);
				SelectionMode selection = append ? SelectionMode.Multi : SelectionMode.Single;
				new MsgChooseResearch(tech, AdvisorState.Show, selection).send();
			};
			background.AddChild(techButton);
			techBoxes.Add(techButton);
		}
	}

	private void ChangeEraAndDrawTree(int delta) {
		EngineStorage.ReadGameData((GameData gameData) => {
			List<Tech> allTechs = gameData.techs;
			Player player = gameData.GetFirstHumanPlayer();
			eraName = string.IsNullOrEmpty(lastOpenedEra)
				? EraIndexToEra(GetEraIndex(eraName) + delta)
				: EraIndexToEra(GetEraIndex(lastOpenedEra) + delta);
			DrawTechTree(eraName, player, allTechs, player.GetAvailableTechsToResearch(allTechs));
		});
	}


	public void ShowAdvisor() {
		LoadTechTree();

		Show();

		EngineStorage.ReadGameData((GameData gameData) => {
			Player player = gameData.GetFirstHumanPlayer();

			// TODO: Choose advisor head
			// _advisorHead.Texture = AdvisorHead.GetPopupImage(AdvisorHead.Advisor.Science, AdvisorHead.Mood.Happy, player.EraIndex());
		});
	}
}
