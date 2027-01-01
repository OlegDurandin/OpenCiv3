using Godot;
using C7GameData;
using Serilog;
using C7Engine;
using static Localization;

[GlobalClass]
[Tool]
public partial class LowerRightInfoBox : Civ3TextureRect {
	private ILogger log = LogManager.ForContext<LowerRightInfoBox>();

	public Game game { get; set; }
	private readonly TouchStatusRefresh touchStatus = TouchUI.Enabled ? new() : null;

	internal void InvalidateStatus() => touchStatus?.Invalidate();

	private const int fontSize = 12;
	private const float offsetUnitThumbnailX = 14;
	private const float offsetUnitThumbnailY = 16;

	private TextureRect boxRightRectangle = new();
	private TextureButton boxRightRectangleButton = new();

	private TextureButton nextTurnButton = new Civ3TextureButton();
	private ImageTexture nextTurnOnTexture;
	private ImageTexture nextTurnOffTexture;
	private ImageTexture nextTurnBlinkTexture;

	private Label unitRank = new();
	private Label unitType = new();
	private Label attackDefenseMovement = new();
	private Label terrainType = new();

	private Label civAndGovt = new();
	private Label yearAndGold = new();
	private Label scienceProgress = new();

	private Label suggestion = new();
	private Button unitDetails;
	private MapUnit swipeUnit;
	private Vector2 swipeStart;
	private bool suppressClick;

	private readonly Sprite2D unitPlaceholder = new();
	private readonly Sprite2D unitTintPlaceholder = new();

	private Timer blinkingTimer = new Timer();
	private bool timerStarted = false;  //This "isStopped" returns false if it's never been started.  So we need this to know if we've ever started it.

	private float extraXOffset = 7;

	[Signal] public delegate void BlinkyEndTurnButtonPressedEventHandler();
	[Signal] public delegate void CenterCameraOnActiveUnitEventHandler();

	// Called when the node enters the scene tree for the first time.
	public override void _Ready() {
		unitRank.AddThemeFontSizeOverride("font_size", fontSize);
		unitType.AddThemeFontSizeOverride("font_size", fontSize);
		attackDefenseMovement.AddThemeFontSizeOverride("font_size", fontSize);
		terrainType.AddThemeFontSizeOverride("font_size", fontSize);
		civAndGovt.AddThemeFontSizeOverride("font_size", fontSize);
		yearAndGold.AddThemeFontSizeOverride("font_size", fontSize);
		scienceProgress.AddThemeFontSizeOverride("font_size", fontSize);
		suggestion.AddThemeFontSizeOverride("font_size", fontSize);

		this.CreateUI();
		PleaseWait();
	}

	private void CreateUI() {
		ImageTexture boxRight = TextureLoader.Load("lower_right_infobox.box");
		boxRightRectangle.Texture = boxRight;
		boxRightRectangle.SetPosition(new Vector2(0, 0));
		AddChild(boxRightRectangle);

		// An "invisible" button covering the inside area of the box so we can register the click
		// and center the camera on the unit or end the turn
		boxRightRectangleButton.SetSize(new Vector2(228, 108));
		boxRightRectangleButton.SetPosition(new Vector2(40, 17));
		boxRightRectangleButton.FocusMode = FocusModeEnum.None;
		AddChild(boxRightRectangleButton);
		boxRightRectangleButton.Pressed += HandleBoxClick;
		if (TouchUI.Enabled) {
			boxRightRectangleButton.ButtonDown += () => {
				swipeUnit = game.CurrentlySelectedUnit;
				swipeStart = GetGlobalMousePosition();
				suppressClick = false;
				SetProcessInput(true);
			};
		}
		SetProcessInput(false);

		nextTurnOffTexture = TextureLoader.Load("lower_right_infobox.next_turn.off");
		nextTurnOnTexture = TextureLoader.Load("lower_right_infobox.next_turn.on");
		nextTurnBlinkTexture = TextureLoader.Load("lower_right_infobox.next_turn.blink");

		nextTurnButton.TextureNormal = nextTurnOffTexture;
		nextTurnButton.TextureHover = nextTurnOnTexture;
		nextTurnButton.SetPosition(new Vector2(0, 0));
		nextTurnButton.FocusMode = FocusModeEnum.None;
		AddChild(nextTurnButton);
		nextTurnButton.Pressed += TurnEnded;


		// Unit info
		unitType.Text = "Settler";
		unitType.HorizontalAlignment = HorizontalAlignment.Right;
		unitType.SetPosition(new Vector2(0, 18));
		unitType.AnchorRight = 1.0f;
		unitType.OffsetRight = -35;
		boxRightRectangle.AddChild(unitType);

		unitRank.Text = "Regular";
		unitRank.HorizontalAlignment = HorizontalAlignment.Right;
		unitRank.SetPosition(new Vector2(0, 32));
		unitRank.AnchorRight = 1.0f;
		unitRank.OffsetRight = -35;
		unitRank.Visible = false;
		boxRightRectangle.AddChild(unitRank);

		attackDefenseMovement.Text = "0.0. 1/1";
		attackDefenseMovement.HorizontalAlignment = HorizontalAlignment.Right;
		attackDefenseMovement.SetPosition(new Vector2(0, 32));
		attackDefenseMovement.AnchorRight = 1.0f;
		attackDefenseMovement.OffsetRight = -35;
		boxRightRectangle.AddChild(attackDefenseMovement);

		terrainType.Text = "Grassland";
		terrainType.HorizontalAlignment = HorizontalAlignment.Right;
		terrainType.SetPosition(new Vector2(0, 46));
		terrainType.AnchorRight = 1.0f;
		terrainType.OffsetRight = -35;
		boxRightRectangle.AddChild(terrainType);

		// Player info
		boxRightRectangle.AddChild(civAndGovt);
		civAndGovt.SetTextAndCenterLabel("Netherlands - Despotism (5.5.0)").AddXOffset(extraXOffset).AddYOffset(80);

		boxRightRectangle.AddChild(yearAndGold);
		yearAndGold.SetTextAndCenterLabel("Turn 0  10 Gold (+0 per turn)").AddXOffset(extraXOffset).AddYOffset(94);

		boxRightRectangle.AddChild(scienceProgress);
		scienceProgress.SetTextAndCenterLabel("").AddXOffset(extraXOffset).AddYOffset(108);

		// End of turn suggestions
		suggestion.HorizontalAlignment = HorizontalAlignment.Right;
		suggestion.SetPosition(new Vector2(0, 25));
		suggestion.AnchorRight = 1.0f;
		suggestion.OffsetRight = -45;
		// A long translation wraps rather than run out of the box.
		suggestion.OffsetLeft = 45;
		suggestion.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		boxRightRectangle.AddChild(suggestion);

		// Keep both sprites owned by the HUD throughout unit changes.
		var portrait = boxRight.GetSize() / 2 - new Vector2(offsetUnitThumbnailX, offsetUnitThumbnailY);
		unitPlaceholder.Position = unitTintPlaceholder.Position = portrait;
		AddChild(unitPlaceholder);
		AddChild(unitTintPlaceholder);
		if (TouchUI.Enabled) {
			unitDetails = new Button {
				Name = "UnitDetails", Visible = false, Text = "i", Position = new(42, 24),
				Size = new(48, 48), FocusMode = FocusModeEnum.None, TooltipText = Tr("Unit details")
			};
			unitDetails.AddThemeFontSizeOverride("font_size", 22);
			unitDetails.AddThemeColorOverride("font_color", new Color("165743"));
			foreach (string state in new[] { "normal", "hover", "pressed" }) {
				var style = new StyleBoxFlat {
					BgColor = new Color(state == "pressed" ? "a7d4cb" : "ffefc2"), BorderColor = new Color("856741")
				};
				style.SetCornerRadiusAll(22);
				style.SetBorderWidthAll(2);
				unitDetails.AddThemeStyleboxOverride(state, style);
			}
			unitDetails.Pressed += () => game.ShowTouchUnitDetails(unitDetails.GlobalPosition - new Vector2(365, 290));
			AddChild(unitDetails);
		}

		//Setup up, but do not start, the timer.
		blinkingTimer.OneShot = false;
		blinkingTimer.WaitTime = 0.6f;
		blinkingTimer.Timeout += toggleEndTurnButton;
		AddChild(blinkingTimer);
	}

	private void SetEndOfTurnStatus() {
		HideUnitInfo();
		suggestion.Text = Tr(TouchUI.Enabled ? "Tap here for the next turn" : "ENTER or SPACEBAR for next turn");
		suggestion.Visible = true;

		toggleEndTurnButton();

		if (!timerStarted) {
			blinkingTimer.Start();
			log.Debug("Started a timer for blinking");

			timerStarted = true;
		}
	}

	private void toggleEndTurnButton() {
		if (nextTurnButton.TextureNormal == nextTurnOnTexture) {
			nextTurnButton.TextureNormal = nextTurnBlinkTexture;
			suggestion.Visible = true;
		} else {
			nextTurnButton.TextureNormal = nextTurnOnTexture;
			suggestion.Visible = false;
		}
	}

	private void StopToggling() {
		nextTurnButton.TextureNormal = nextTurnOffTexture;
		blinkingTimer.Stop();
		timerStarted = false;
		suggestion.Visible = false;
	}

	private void PleaseWait() {
		HideUnitInfo();
		suggestion.Text = Tr("Please wait...");
		suggestion.Visible = true;
	}

	internal void EndTurn() => TurnEnded();

	private void TurnEnded() {
		log.Debug("Emitting the blinky button pressed signal");
		EmitSignal(SignalName.BlinkyEndTurnButtonPressed);
	}

	private void UpdateUnitInfo(MapUnit unit, TerrainType terrain) {
		if (!unit.CanBeActive()) return;

		bool showRank = false;

		terrainType.Text = TrName(terrain.DisplayName);
		if (unit.location.HasCity() && unit.owner == unit.location.cityAtTile.owner) {
			terrainType.Text = unit.location.cityAtTile.name;
		}
		if (unit.IsCombatUnit()) {
			showRank = true;
			unitRank.Text = TrName(unit.experienceLevel.displayName);
			attackDefenseMovement.SetPosition(new Vector2(0, 46));
			terrainType.SetPosition(new Vector2(0, 60));
		} else {
			attackDefenseMovement.SetPosition(new Vector2(0, 32));
			terrainType.SetPosition(new Vector2(0, 46));
		}
		unitType.Text = unit.GetDisplayName();
		string movementPointsRemaining = unit.movementPoints.canMove ? "" + $"{(unit.movementPoints.getMixedNumber())}" : "0";
		string bombardText = "";
		if (unit.unitType.bombard > 0) {
			bombardText = $"({unit.unitType.bombard})";
		}
		attackDefenseMovement.Text = $"{unit.unitType.attack}{bombardText}.{unit.unitType.defense} {movementPointsRemaining}/{unit.MaxMovementPoints()}";

		suggestion.Visible = false;

		ShowUnitInfo(showRank);
	}

	internal void HideUnitInfo() {
		unitDetails?.Hide();
		terrainType.Visible = false;
		unitType.Visible = false;
		unitRank.Visible = false;
		attackDefenseMovement.Visible = false;
		unitPlaceholder.Visible = false;
		unitTintPlaceholder.Visible = false;
	}
	private void ShowUnitInfo(bool showRank) {
		unitDetails?.Show();
		terrainType.Visible = true;
		unitType.Visible = true;
		unitRank.Visible = showRank;
		attackDefenseMovement.Visible = true;
		unitPlaceholder.Visible = true;
		unitTintPlaceholder.Visible = true;
	}

	public override void _Process(double delta) {
		if (Engine.IsEditorHint())
			return;

		EngineStorage.ReadGameData((GameData gD) => {
			if (touchStatus != null && !IsVisibleInTree()) {
				touchStatus.Invalidate();
				return;
			}
			Player player = gD.GetFirstHumanPlayer();
			if (touchStatus != null && !touchStatus.ShouldRefresh(player, gD.turn, delta, game?.FramePacing?.Resting == true)) return;

			// Gold per turn and turn indicator.
			{
				int turnNumber = TurnHandling.GetTurnNumber();
				int gold = player.gold;
				int goldPerTurn = player.CalculateGoldPerTurn();

				var turnText = gD.timeOptions.GetDisplayTime(turnNumber);
				var gptText = $"{(goldPerTurn >= 0 ? "+" : "")}{goldPerTurn}";
				yearAndGold.SetTextAndCenterLabel(TrFormat("{0}  {1} Gold ({2} per turn)", turnText, gold, gptText)).AddXOffset(extraXOffset);
			}

			// Tech progress, prefixed with the golden age duration while one lasts. A golden age ends on the turn
			// player.goldenAgeEnds, so that turn is not part of it.
			string goldenAgePrefix = "";
			if (player.IsInGA) {
				int goldenAgeTurnsLeft = player.goldenAgeEnds - gD.turn;
				goldenAgePrefix = TrFormat("Golden Age ({0}) - ", goldenAgeTurnsLeft);
			}
			if (player.IsInScienceAge) {
				goldenAgePrefix += TrFormat("Age of Science ({0}) - ", player.scienceAgeEnds - gD.turn);
			}
			scienceProgress.SetTextAndCenterLabel(goldenAgePrefix + AdvisorUtils.SummarizeScience(player, gD)).AddXOffset(extraXOffset);

			// Civ and government.
			civAndGovt.SetTextAndCenterLabel($"{TrName(player.civilization.name)} - {TrName(player.government.name)} (5.5.0)").AddXOffset(extraXOffset);
		});

		base._Process(delta);
	}

	private void OnNewUnitSelected(ParameterWrapper<MapUnit> wrappedMapUnit) {
		MapUnit unit = wrappedMapUnit.Value;
		log.Information("Selected unit: " + unit + " at " + unit.location);
		StopToggling();
		SpriteUtils.UpdateUnitSprites(game, unit, unitPlaceholder, unitTintPlaceholder);
		UpdateUnitInfo(unit, unit.location.overlayTerrainType);
	}

	public override void _Input(InputEvent input) {
		if (input is InputEventScreenTouch { Index: > 0, Pressed: true } or InputEventScreenTouch { Canceled: true }
				or InputEventMouseButton { Canceled: true }) {
			suppressClick = true;
			SetProcessInput(false);
			return;
		}
		if (input is not InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } up) return;
		SetProcessInput(false);
		var delta = up.Position - swipeStart;
		suppressClick = delta.Length() >= 16 || swipeUnit != game.CurrentlySelectedUnit;
		if (Mathf.Abs(delta.X) < 52 || Mathf.Abs(delta.X) < 2 * Mathf.Abs(delta.Y)
				|| swipeUnit != game.CurrentlySelectedUnit || !MapUnit.IsMapUnitValid(swipeUnit)
				|| !game.CanInspectMap || GetTree().HasGroup("touch_order_menu") || EngineStorage.HasPendingAnimations()) return;
		var next = TouchRoster.Cycle(game.controller, swipeUnit, delta.X < 0 ? 1 : -1);
		if (next != null) game.SelectUnit(next);
	}

	private void HandleBoxClick() {
		if (suppressClick) return;
		// When the turn can be ended, the click on the box is like clicking on the blinky button
		if (timerStarted) {
			TurnEnded();
			return;
		}
		// Otherwise we can center the camera to the unit currently active
		EmitSignal(SignalName.CenterCameraOnActiveUnit);
	}

	private void OnUnitMoved(ParameterWrapper<MapUnit> wrappedMapUnit) {
		MapUnit unit = wrappedMapUnit.Value;
		// The box describes the selected unit, portrait included.
		if (unit != game.CurrentlySelectedUnit) return;
		UpdateUnitInfo(unit, unit.location.overlayTerrainType);
	}
}
