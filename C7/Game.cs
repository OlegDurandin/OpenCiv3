using Godot;
using C7.Map;
using System;
using System.Diagnostics;
using C7Engine;
using C7GameData;
using Serilog;
using C7.UIElements;
using C7Engine.Pathing;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7.UIElements.Popups;
using static AdvisorHead;
using static C7GameData.MapUnit;
using static Localization;

public class GotoInfo {
	public Tile destinationTile = null;
	public int moveCost = -1;
	public TilePath path = null;
	public HashSet<System.Numerics.Vector2> pathCoords;
	public bool attackingMove = false;
	public Player requiresWarDeclarationOnPlayer = null;
	public Intent intent = Intent.Disabled;
};

public class TileInfo {
	public Tile targetTile;
	public HashSet<Tile> coveredTiles = [];
	public HashSet<Tile> cityLabelsToHide = [];

	public TileInfo(Tile tile) {
		targetTile = tile;

		List<TileDirection> coverage = [TileDirection.SOUTHWEST, TileDirection.SOUTH, TileDirection.SOUTHEAST];
		foreach (var dir in coverage)
			if (TryNeighbor(tile, dir, out var neighbor))
				coveredTiles.Add(neighbor);

		List<TileDirection> labelCoverage = [TileDirection.NORTHWEST, TileDirection.NORTH, TileDirection.NORTHEAST];
		foreach (var dir in labelCoverage)
			if (TryNeighbor(tile, dir, out var neighbor))
				cityLabelsToHide.Add(neighbor);
	}

	private bool TryNeighbor(Tile tile, TileDirection dir, out Tile neighbor) {
		neighbor = tile.neighbors[dir];
		return neighbor != Tile.NONE;
	}

	public bool IsCovered(Tile tile) => tile == targetTile || coveredTiles.Contains(tile);

	public bool HasCityLabelToCover(Tile tile) => cityLabelsToHide.Contains(tile);
};

// Picking the target of a bombardment, or of a plane's mission.
public class BombardInfo {
	public MapUnit bombardingUnit;
	public Tile mouseTile;
	public MapUnit.BombardTarget bombardTarget = MapUnit.BombardTarget.None;
	public UnitAction mission;

	public BombardInfo(MapUnit bombardingUnit, UnitAction mission = UnitAction.Bombard) {
		this.bombardingUnit = bombardingUnit;
		this.mission = mission;
	}

	public bool IsBombing => mission == UnitAction.Bombard || mission == UnitAction.Bombing;

	// How far the unit reaches for this mission.
	public int Range => mission switch {
		_ when bombardingUnit.unitType.icbm => 0,
		UnitAction.Bombard => bombardingUnit.IsAirUnit() ? bombardingUnit.unitType.operationalRange : bombardingUnit.unitType.bombardRange,
		UnitAction.Rebase => MapUnit.RebaseRangeFactor * bombardingUnit.unitType.operationalRange,
		UnitAction.Airlift => 0,
		_ => bombardingUnit.unitType.operationalRange,
	};

	// Rebasing, airlifts and ICBMs reach too far to outline every square in
	// range; only the bases, or the square under the mouse, are marked.
	public bool OutlinesRange => mission is not (UnitAction.Rebase or UnitAction.Airlift) && !bombardingUnit.unitType.icbm;

	internal TouchAir.Wing Wing { get; set; }
	internal TouchAir.Plan Flight { get; set; }
	internal HashSet<Tile> FlightTargets { get; set; }

	public bool CanTarget(Tile tile) => mission switch {
		UnitAction.Bombard or UnitAction.Bombing => bombardingUnit.CanBombardTile(tile),
		UnitAction.PrecisionBombing => bombardingUnit.CanPrecisionBombTile(tile),
		UnitAction.Recon => bombardingUnit.CanReconTile(tile),
		UnitAction.Rebase => bombardingUnit.CanRebaseTo(tile),
		UnitAction.Airlift => bombardingUnit.CanAirliftTo(tile),
		UnitAction.Airdrop => bombardingUnit.CanAirdropTo(tile),
		_ => false,
	};

	// The squares worth checking as targets.
	public IEnumerable<Tile> Candidates(IEnumerable<Tile> inRange) {
		if (bombardingUnit.unitType.icbm) {
			return mouseTile == null ? [] : [mouseTile];
		}
		if (mission == UnitAction.Airlift) {
			return bombardingUnit.owner.cities.Select(c => c.location);
		}
		return inRange;
	}

	public bool RequiresWarDeclaration(Tile tile, out Player player) {
		player = null;

		var bombarder = bombardingUnit.owner;

		if (bombardTarget == MapUnit.BombardTarget.None)
			return false;

		if (bombardTarget is MapUnit.BombardTarget.City or MapUnit.BombardTarget.Unit or MapUnit.BombardTarget.Improvement) {
			player = bombardingUnit.BombardVictim(tile, bombardTarget);
			return player != null && player != bombarder && bombarder.IsAtPeaceWith(player);
		}

		// A nuclear strike is war on everyone it hits; the engine declares
		// it on the others once the first is agreed to.
		if (bombardTarget == MapUnit.BombardTarget.Nuclear) {
			player = NuclearStrike.Victims(bombarder, tile).FirstOrDefault(bombarder.IsAtPeaceWith);
			return player != null;
		}

		throw new NotImplementedException($"A case is missing here. {tile} | {player} | {bombardTarget}");
	}
};

public partial class Game : Node {
	private ILogger log = LogManager.ForContext<Game>();

	[Signal] public delegate void TurnEndedEventHandler();
	[Signal] public delegate void ShowSpecificAdvisorEventHandler();
	[Signal] public delegate void ShowGameViewEventHandler();
	[Signal] public delegate void ShowCityScreenEventHandler();

	[Signal] public delegate void PlayerTurnStartEventHandler();
	[Signal] public delegate void PlayerTurnEndEventHandler();
	[Signal] public delegate void GameInitializedEventHandler();
	[Signal] public delegate void InteractivePopUpEventHandler();

	[Signal] public delegate void UnitMovedEventHandler();

	[Export]
	Control Toolbar;
	private bool IsMovingCamera;
	private Vector2 OldPosition;
	private const float CameraScrollSpeed = 600f;
	private const float ScrollEdgeWidth = 10f;
	private readonly HashSet<Key> cameraKeys = [];
	private Vector2? mapPointer;

	[Export]
	private PopupOverlay popupOverlay;
	private readonly Queue<MsgWonderCompleted> celebrations = new();
	private GovernmentNotices governmentNotices;
	private bool pendingResearchPrompt, announcingRevolution;

	internal void OpenCityView(City city) {
		if (city == null || HasOtherModal()) return;
		popupOverlay.ShowPopup(new CityPanorama(city), PopupOverlay.PopupCategory.Info);
	}
	[Export]
	private CityScreen cityScreen;
	[Export]
	private Advisors advisor;
	[Export]
	private GameViews gameViews;
	[Export]
	private Diplomacy diplomacy;
	[Export]
	private Preferences preferences;
	[Export]
	private InteractablePopUpController interactablePopUpController;
	[Export]
	private DoubleClickHandler doubleClickHandler;
	[Export]
	public AnimationController animationController;
	[Export]
	public UnitSelector unitSelector;

	Stopwatch loadTimer = new Stopwatch();

	GlobalSingleton Global;
	Civ3FileDialog FileDialog;

	public Player controller; // Player that's controlling the UI.

	private MapView mapView;

	public enum GameState {
		PlayerTurn,
		ComputerTurn
	}
	public GameState CurrentState { get; private set; } = GameState.PlayerTurn;

	public MapUnit CurrentlySelectedUnit => unitSelector.CurrentlySelectedUnit;
	private bool HasCurrentlySelectedUnit() => CurrentlySelectedUnit != MapUnit.NONE;

	// When the game is in "goto" mode, the current destination and the cost of getting
	// there, in turns.
	//
	// Otherwise null.
	public GotoInfo gotoInfo = null;

	public BombardInfo bombardInfo = null;

	public TileInfo tileInfo = null;

	// When in observer mode, the number of turns to play before prompting the
	// user to advance the turn manually. This allows for more rapid debugging
	// without pressing the spacebar repeatedly.
	public int turnsLeftToFastForward = 0;

	bool errorOnLoad = false;

	internal TouchFramePacing FramePacing { get; private set; }

	public override void _EnterTree() {
		loadTimer.Start();
		if (TouchUI.Enabled) {
			FramePacing = new(Engine.MaxFps, limit => Engine.MaxFps = limit);
			FramePacing.SetBatterySaver(PreferencesSettings.GetBatterySaver());
			preferences.BatterySaverChanged += FramePacing.SetBatterySaver;
		}
	}

	public override void _ExitTree() {
		if (FramePacing == null) return;
		preferences.BatterySaverChanged -= FramePacing.SetBatterySaver;
		FramePacing.Restore();
		FramePacing = null;
	}

	// Called when the node enters the scene tree for the first time.
	// The catch should always catch any error, as it's the general catch
	// that gives an error if we fail to load for some reason.
	public override async void _Ready() {
		Global = GetNode<GlobalSingleton>("/root/GlobalSingleton");

		FileDialog = GetNode<Civ3FileDialog>("%LoadDialog");
		FileDialog.Resolved += OnResolved;

		advisor.VisibilityChanged += OnAdvisorVisibilityChanged;
		advisor.CityRequested += VisitAdvisorCity;
		advisor.TileRequested += tile => {
			advisor.Hide();
			mapView.centerCameraOnTile(tile);
		};
		if (TouchUI.Enabled) {
			advisor.UnitsRequested += VisitAdvisorUnits;
		}

		try {
			await InitializeGame();
			await StartGame();
			if (TouchUI.Enabled) GetNode("CanvasLayer").AddChild(new TouchPencil(this));
		} catch (Exception ex) {
			errorOnLoad = true;
			string message = Tr(ex.Message);
			string[] stack = (ex is QueryCiv3.UnsupportedEditionException) ? [] : ex.StackTrace.Split("\r\n");   //for some reason it is returned with \r\n in the string as one line.  let's make it readable!
			foreach (string line in stack) {
				message = message + "\r\n" + line;
			}

			popupOverlay.ShowPopup(new ErrorMessage(message), PopupOverlay.PopupCategory.Advisor);
			log.Error(ex, "Unexpected error in Game.cs _Ready");
		}
	}

	private async Task InitializeGame() {
		// Ensure we clear out our image caches, as scenarios and games will
		// use the same filenames but have different content for them.
		Util.ClearCaches();

		GameParams options = CreateGameParams();

		await CreateGameAndAssignPlayerController(options);

		foreach (var gameDataPlayer in EngineStorage.gameData.players) {
			if (TurnHandling.GetTurnNumber() == 0)
				if (gameDataPlayer.SitsOutFirstTurn())
					TurnHandling.InitTurnData(gameDataPlayer, true);
				else if (Global.SaveGame != null)
					TurnHandling.InitTurnData(gameDataPlayer, false);
		}

		InitializeMapView();
		InitializeAudio();
	}

	private void InitializeAudio() {
		diplomacy.Hidden += PlayEraMusic;
		PlayEraMusic();
	}

	private void PlayEraMusic() {
		if (!GlobalAudio.manager.PlayScenarioMusic())
			GlobalAudio.manager.PlayEraMusic(controller.EraIndex(), controller.civilization.cultureGroup?.name);
	}

	private async Task StartGame() {
		log.Information("Now in game!");

		TurnHandling.OnBeginTurn();

		loadTimer.Stop();
		TimeSpan stopwatchElapsed = loadTimer.Elapsed;
		log.Information("Game scene load time: " + Convert.ToInt32(stopwatchElapsed.TotalMilliseconds) + " ms");

		EmitSignal(SignalName.GameInitialized);

		campaignFolder = Autosave.CampaignFolder(SavePaths.AutosaveFolder, recoveredCheckpoint ? null : Global.LoadGamePath, controller);
		if (TouchUI.Enabled) {
			Atlas = new();
			Atlas.Load(campaignFolder, EngineStorage.gameData.map, controller);
		}
		if (!System.IO.Directory.Exists(campaignFolder)) {
			if (OS.HasFeature("ios") && Global.LoadGamePath != null)
				SaveForResume();
			else
				PerformAutosave(EngineStorage.gameData);
		}

		if (Global.LoadGamePath == null) {
			new MsgNewGame(controller.id).send();
			await EngineStorage.WaitForMessageToEngine<MsgUiDisengaged>();
		}

		Global.ResetLoadGameFields();
		if (recoveredCheckpoint) {
			EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
				new InformationPopup(controller.id, Tr("Game recovered"),
					TrFormat("The latest save could not be read. Restored turn {0} in a separate campaign.", TurnHandling.GetTurnNumber()),
					Advisor.None, Mood.None)));
		}
	}

	private string campaignFolder;
	private bool recoveredCheckpoint;
	internal TouchAtlas Atlas { get; private set; }
	private bool savedOnFocusLoss;

	private bool SaveForResume() {
		return OS.HasFeature("ios") && campaignFolder != null && CurrentState == GameState.PlayerTurn
			&& !EngineStorage.HasPendingAnimations() && Autosave.Suspend(EngineStorage.gameData, campaignFolder);
	}

	private void PerformAutosave(GameData gameData) {
		Autosave.Perform(gameData, controller, PreferencesSettings.GetAutosaveTurns(), campaignFolder);
	}

	// When the game loading logic tries to load the PediaIcons file, set the
	// scenario search path and then use our Civ3MediaPath searching logic to
	// find the correct version of the file.
	//
	// This weird bit of indirection is necessary because the C7GameData project
	// can't depend on the C7 project without a circular dependency, and the
	// search logic has a Godot dependency, so it doesn't make sense to live
	// in the C7GameData project.
	//
	// This also helps ensure the weird stateful behavior of the Util class works,
	// since the search path/mod path is a static global variable - we want to
	// be sure it is always set properly, so doing it during game creation
	// is reasonable.
	internal static string PediaIconsPath(string scenarioSearchPath) {
		Util.setModPath(scenarioSearchPath);
		return Util.Civ3MediaPath("Text/PediaIcons.txt");
	}

	internal static string CivilopediaTextPath(string scenarioSearchPath) {
		Util.setModPath(scenarioSearchPath);
		return Util.Civ3MediaPath("Text/Civilopedia.txt");
	}

	private GameParams CreateGameParams() {
		C7Engine.Lua.GameMode rules = null;
		return new(GamePaths.DefaultBicPath) {
			GetPediaIconsPath = PediaIconsPath,
			GetCivilopediaTextPath = CivilopediaTextPath,
			GameModeLoader = (config) => {
				// Loading an earlier iPad save must not undo the menu's media
				// selection. Its rules and any save migrations still use its own mode.
				if (OS.HasFeature("ios") && config.baseModeDir == "civ3"
						&& config.addonPaths.All(addon => addon == "standalone")
						&& config.addonPaths.Contains("standalone") != C7Settings.UseStandaloneMode()) {
					Util.ClearCaches();
					rules = C7Engine.Lua.GameMode.Load(GamePaths.GameModesDir, config);
				} else {
					Global.ActivateGameMode(config);
					rules = Global.GameMode;
				}
				return rules.behaviors;
			},
			RulesetLoader = (_) => rules.Ruleset,
		};
	}

	private async Task CreateGameAndAssignPlayerController(GameParams options) {
		// Initializes the game data and returns the "human" player
		if (Global.SaveGame != null) {
			controller = await CreateGame.createGame(Global.SaveGame, options.GameModeLoader, options.RulesetLoader);
		} else if (TouchUI.Enabled && Global.ContinueCampaign) {
			var (path, save) = Autosave.ReadForContinue(SavePaths.AutosaveFolder, Global.LoadGamePath);
			recoveredCheckpoint = path != Global.LoadGamePath;
			Global.LoadGamePath = path;
			// A missing scenario asset is not a reason to roll back another turn.
			save.LoadScenarioMedia(options.GetPediaIconsPath, options.GetCivilopediaTextPath);
			controller = await CreateGame.createGame(save, options.GameModeLoader, options.RulesetLoader);
		} else if (Global.LoadGamePath != null) {
			var loaded = Global.LoadedSave;
			Global.LoadedSave = null;
			controller = loaded != null
				? await CreateGame.createGame(loaded, options.GameModeLoader, options.RulesetLoader)
				: await CreateGame.createGame(Global.LoadGamePath, options);
		} else {
			throw new InvalidOperationException("Save data was not set");
		}

		governmentNotices = new GovernmentNotices(controller);

		// Native rulesets are loaded from JSON, which doesn't carry the
		// Civilopedia text, and legacy imports only populate it when a scenario
		// search path is present. Load it here so the Codex always has prose.
		EngineStorage.ReadGameData((GameData gameData) => {
			if (OS.HasFeature("ios")) {
				Global.GameMode.ApplyUnitMedia(gameData);
				log.Information("Game media: {Mode}, settler art: {Art}",
					C7Settings.UseStandaloneMode() ? "OpenCiv3" : "Civilization III",
					gameData.unitPrototypes.Find(unit => unit.name == "Settler")?.art.mainArt.defaultName);
			}
			try {
				gameData.pediaIcons ??= new PediaIcons(options.GetPediaIconsPath(gameData.scenarioSearchPath ?? ""));
			} catch (Exception ex) {
				log.Warning(ex, "Could not locate the PediaIcons file; the Codex will fall back to in-game icons");
			}

			if (gameData.Codex is { Entries.Count: > 0 }) {
				return;
			}

			try {
				gameData.Codex = new Codex(options.GetCivilopediaTextPath(gameData.scenarioSearchPath ?? ""));
			} catch (Exception ex) {
				log.Warning(ex, "Could not locate the Civilopedia text; the Codex will show generated stats only");
			}
		});
	}

	private void InitializeMapView() {
		EngineStorage.ReadGameData((GameData gameData) => {
			GameMap map = gameData.map;

			Vector2? cameraLocation = null;
			if (mapView != null) {
				cameraLocation = mapView.cameraLocation;
				RemoveChild(mapView);
			}

			mapView = new MapView(this, map.numTilesWide, map.numTilesTall, map.wrapHorizontally, map.wrapVertically);
			AddChild(mapView);

			mapView.cameraZoom = (float)1.0;
			mapView.gridLayer.visible = PreferencesSettings.GetShowGrid();
			mapView.ApplyCleanMapPreferences();

			if (!cameraLocation.HasValue) {
				// Set initial camera location. If the UI controller has any cities, focus on their capital. Otherwise, focus on their
				// starting settler.
				if (controller.cities.Count > 0) {
					City capital = controller.cities.Find(c => c.IsCapital());
					if (capital != null)
						mapView.centerCameraOnTile(capital.location);
				} else {
					MapUnit startingSettler =
						controller.units.Find(u => u.unitType.actions.Contains(UnitAction.BuildCity));
					if (startingSettler != null)
						mapView.centerCameraOnTile(startingSettler.location);
				}
			} else {
				mapView.cameraLocation = cameraLocation.Value;
			}

			// Allow the city screen to control whether tile assignments
			// are visible and map UI locations back to map locations.
			cityScreen.tileAssignmentLayer = mapView.tileAssignmentLayer;
			cityScreen.mapView = mapView;

			// Allow the advisors to trigger popups.
			advisor.domesticAdvisor.SetPopupOverlay(popupOverlay);
			advisor.scienceAdvisor.TechnologyHelpRequested += popupOverlay.ShowTechnology;
		});
	}

	public void HandleEngineMessage(MessageToUI msg) {
		GameData gameData = EngineStorage.gameData;
		if (msg is MsgTerrainChanged or MsgCityCreated or MsgCityDestroyed or MsgCityRaised
				or MsgCityFlipped or MsgCityCaptureOrDestroy or MsgBarbarianCampDispersed or MsgGoodyHutPopped or MsgStartTurn)
			mapView?.InvalidateTerrain();

		switch (msg) {
			case MsgNewGame mNGP:
				EmitDawnOfCivilizationSignal(mNGP);
				break;
			case MsgStartTurn mST:
				OnPlayerStartTurn();
				break;
			case MsgGameMainMenu mMM:
				EmitGameMainMenuSignal();
				break;
			case MsgDiplomacyPopUp mDP:
				EmitDiplomacyPopUpSignal();
				break;
			case MsgScienceGuidance mSG:
				EmitScienceGuidanceSignal();
				break;
			case MsgShowCityScreen mSCS:
				ShowCityScreenForCity(gameData, mSCS.city);
				break;
			case MsgCityCreated mCC:
				if (mCC.city.owner == controller) Atlas?.Record(gameData.turn, TrFormat("Founded {0}", mCC.city.name), mCC.city.location);
				ShowCityScreenForCity(gameData, mCC.city);
				break;
			case MsgCityDestroyed mCD:
				if (mCD.city.owner.id == controller.id)
					this.ensureLocationIsInView(mCD.city.location);
				this.mapView.cityLayer.UpdateAfterCityDestruction(mCD.city);
				break;
			case MsgCityRaised mCR:
				if (mCR.city.owner.id == controller.id)
					this.ensureLocationIsInView(mCR.city.location);
				this.mapView.cityLayer.UpdateAfterCityDestruction(mCR.city);
				this.EmitCityRaisedSignal(mCR);
				break;
			case MsgCityCaptureOrDestroy mCCD:
				if (mCCD.city.owner.id == controller.id || mCCD.controllerId == controller.id)
					this.ensureLocationIsInView(mCCD.city.location);
				this.EmitCityCaptureOrDestroySignal(mCCD);
				InterestingEvent();
				break;
			case MsgConfirmCancelAgreement mCCA:
				EmitConfirmCancelAgreementSignal(mCCA);
				break;
			case MsgCityRansacked mCRS:
				if (mCRS.city.owner.id == controller.id)
					this.ensureLocationIsInView(mCRS.city.location);
				this.EmitCityRansackedSignal(mCRS);
				break;
			case MsgCivilizationDestroyed mCivD:
				this.EmitCivilizationDestroyedSignal(mCivD);
				InterestingEvent();
				break;
			case MsgCivilizationReborn mCivR:
				this.EmitCivilizationRebornSignal(mCivR);
				InterestingEvent();
				break;
			case MsgBarbarianCampDispersed mBCD:
				if (mBCD.controllerId == controller.id)
					this.EmitBarbarianCampDispersedSignal(mBCD);
				break;
			case MsgGreatLeaderAppeared mGLA:
				if (mGLA.controllerId != this.controller.id) return;
				if (EngineStorage.gameData.observerMode) return;
				string leaderMessage = mGLA.scientific
					? TrFormat("A great scientist, {0}, has come to our capital!", mGLA.leaderName)
					: TrFormat("A great leader, {0}, has emerged from our victory!", mGLA.leaderName);
				TemporaryPopup.Show(this.mapView, this, leaderMessage, mGLA.location);
				break;
			case MsgUnitEnslaved mUE:
				if (mUE.controllerId != this.controller.id) return;
				if (EngineStorage.gameData.observerMode) return;
				TemporaryPopup.Show(this.mapView, this,
					TrFormat("Our {0} has enslaved the enemy, creating a new {1}!", TrName(mUE.captorName), TrName(mUE.slaveName)), mUE.location);
				break;
			case MsgCityFlipped mCF:
				if (mCF.controllerId != this.controller.id) return;
				if (EngineStorage.gameData.observerMode) return;
				string flipMessage = mCF.gained
					? TrFormat("The citizens of {0} have left {1} to join our civilization!", mCF.cityName, TrName(mCF.otherCivName))
					: TrFormat("The citizens of {0} have defected to {1}!", mCF.cityName, TrName(mCF.otherCivName));
				this.ensureLocationIsInView(mCF.location);
				TemporaryPopup.Show(this.mapView, this, flipMessage, mCF.location);
				break;
			case MsgCityWantsToJoin mCWJ:
				if (mCWJ.humanPlayer.id != controller.id) return;
				this.ensureLocationIsInView(mCWJ.location);
				EmitCityWantsToJoin(mCWJ);
				break;
			case MsgCityFlipRefused mCFR:
				if (mCFR.controllerId != this.controller.id) return;
				if (EngineStorage.gameData.observerMode) return;
				this.ensureLocationIsInView(mCFR.location);
				TemporaryPopup.Show(this.mapView, this,
					TrFormat("The citizens of {0} rose up to join {1}, which turned them down. The city is ours again.",
						mCFR.cityName, TrName(mCFR.otherCivName)), mCFR.location);
				break;
			case MsgUnitLostAtSea mULAS:
				if (mULAS.controllerId != this.controller.id) return;
				if (EngineStorage.gameData.observerMode) return;
				TemporaryPopup.Show(this.mapView, this, TrFormat("Our {0} has been lost at sea!", TrName(mULAS.unitName)), mULAS.location);
				break;
			case MsgScienceAgeStarted mSAS:
				if (mSAS.controllerId == controller.id)
					this.EmitScienceAgeSignal(started: true);
				break;
			case MsgScienceAgeEnded mSAE:
				if (mSAE.controllerId == controller.id)
					this.EmitScienceAgeSignal(started: false);
				break;
			case MsgGoldenAgeStarted mGAS:
				if (mGAS.controllerId == controller.id)
					this.EmitGoldenAgeStartedSignal();
				break;
			case MsgGoldenAgeEnded mGAE:
				if (mGAE.controllerId == controller.id)
					this.EmitGoldenAgeEndedSignal();
				break;
			case MsgGoodyHutPopped mGHP:
				if (mGHP.controllerId == controller.id)
					this.EmitGoodyHutPoppedSignal(mGHP);
				break;
			case MsgPlayerDefeated mPD:
				this.EmitDefeatSignal(mPD.playerId);
				InterestingEvent();
				break;
			case MsgShowScienceAdvisor mSSA:
				EmitSignal(SignalName.ShowSpecificAdvisor, C7Action.ShowScienceAdvisor);
				break;
			case MsgPromptResearch:
				pendingResearchPrompt = true;
				break;
			case MsgUpdateUiAfterDomesticChange mUUASC:
				// Ensure the citizen moods are correct before displaying them.
				foreach (City c in controller.cities) {
					c.RecalculateCitizenMoods(gameData);
				}
				if (announcingRevolution && controller.government.transitionType) {
					announcingRevolution = false;
					ShowGovernments();
				}
				// A delayed budget update should not reopen a dismissed report.
				if (advisor.domesticAdvisor.IsVisibleInTree())
					EmitSignal(SignalName.ShowSpecificAdvisor, C7Action.ShowDomesticAdvisor);
				break;
			case MsgDealsEnded mDE:
				if (mDE.humanPlayer.id == controller.id) {
					EmitDealsEnded(mDE);
				}
				break;
			case MsgAgreementCancelled mAC:
				if (mAC.humanPlayer.id == controller.id) {
					EmitAgreementCancelled(mAC);
				}
				break;
			case MsgUNCallElection mUCE:
				EmitUNCallElection(mUCE);
				InterestingEvent();
				break;
			case MsgUNVote mUV:
				EmitUNVote(mUV);
				InterestingEvent();
				break;
			case MsgUNElectionResult mUER:
				if (mUER.humanPlayer.id == controller.id) {
					EmitUNElectionResult(mUER);
				}
				break;
			case MsgEspionageIncident mEI:
				if (mEI.humanPlayer.id == controller.id) {
					EmitEspionageIncident(mEI);
				}
				break;
			case MsgLeaveTerritoryDemand mLTD:
				this.ensureLocationIsInView(mLTD.location);
				EmitLeaveTerritoryDemand(mLTD);
				InterestingEvent();
				break;
			case MsgTributeDemand mTD:
				EmitTributeDemand(mTD);
				InterestingEvent();
				break;
			case MsgShowTradeOffer mSTO:
				diplomacy.ShowProposal(mSTO);
				break;
			case MsgProductionHurried hurried:
				cityScreen.RefreshCity(gameData, hurried.City);
				break;
			case MsgDisplayHurryProductionPopup mDHPP:
				EmitHurryProductionSignal(mDHPP);
				break;
			case MsgDisplayStopWorkerActionPopup mDSWA:
				EmitConfirmStopWorkerActionSignal(mDSWA);
				break;
			// this should come before MsgWarDeclarationConfirmation
			// as this message class inherits from it
			// and otherwise MsgWarDeclarationConfirmation
			// will catch both before reaching this
			case MsgDiplomacyWarDeclarationConfirmation mDWDC:
				EmitDiplomaticWarDeclarationConfirmationSignal(mDWDC);
				InterestingEvent();
				break;
			case MsgWarDeclarationNotification mWDN:
				EmitWarDeclarationNotificationSignal(mWDN);
				InterestingEvent();
				break;
			case MsgWarDeclarationConfirmation mWD:
				EmitWarDeclarationConfirmationSignal(mWD);
				InterestingEvent();
				break;
			case MsgRefuseContact mRC:
				EmitRefuseContactSignal(mRC);
				break;
			case MsgCityRiotWarning mRW:
				if (mRW.city.owner == controller) Atlas?.Record(gameData.turn, TrFormat("Unrest in {0}", mRW.city.name), mRW.city.location);
				if (mRW.city.owner.id == controller.id)
					this.ensureLocationIsInView(mRW.city.location);
				EmitCityRiotWarningSignal(mRW);
				break;
			case MsgSelectGovernment mSG:
				EmitSelectGovernmentSignal(mSG);
				break;
			case MsgSelectTransport mSelT:
				EmitSelectTransportSignal(mSelT);
				break;
			case DomesticAdvisor.ConfirmMobilization request:
				if (request.ruler == controller) ConfirmMobilization();
				break;
			case MsgConfirmStartRevolution mSR:
				if (mSR.controllerId == controller.id) ShowGovernments();
				break;
			case MsgDescendIntoAnarchy mDIA:
				EmitDescendIntoAnarchySignal(mDIA);
				break;
			case MsgAlreadyInRevolution mAIR:
				EmitAlreadyInRevolutionSignal(mAIR);
				break;
			// The engine sends English text: fixed messages are translated
			// here, messages with game data in them are shown as sent.
			case MsgWonderCompleted wonder when TouchUI.Enabled:
				if (wonder.controllerId == controller.id && !EngineStorage.gameData.observerMode) {
					celebrations.Enqueue(wonder);
					InterestingEvent();
				}
				break;
			case MsgWonderStarted when !PreferencesSettings.WonderStarts.Value:
				break;
			case MsgFinalYears final:
				EmitFinalYears(final);
				break;
			case MsgShowTemporaryPopup mSTP:
				if (mSTP.controllerId != this.controller.id) return;
				if (EngineStorage.gameData.observerMode) return; // TODO: make configurable
				TemporaryPopup.Show(this.mapView, this, Tr(mSTP.message), mSTP.location);
				break;
			case MsgTerrainChanged mTC:
				foreach (Tile changed in mTC.tiles) {
					TextureLoader.Forget("terrain.base", changed);
					foreach (Tile neighbor in changed.neighbors.Values) {
						TextureLoader.Forget("terrain.base", neighbor);
					}
				}
				break;
			case MsgUnitMoved mUUAAB:
				EmitSignal(SignalName.UnitMoved, new ParameterWrapper<MapUnit>(mUUAAB.Unit));
				break;
			case MsgTransportUnloaded mTU:
				// UnitMoved is enough to refresh UI
				EmitSignal(SignalName.UnitMoved, new ParameterWrapper<MapUnit>(mTU.Unit));
				break;
			case MsgDisplayAbandonCityPopup mDACP:
				if (mDACP.city.owner.id == controller.id)
					this.ensureLocationIsInView(mDACP.city.location);
				EmitConfirmAbandonCitySignal(mDACP);
				break;
			case MsgNameCity mNC:
				EmitNameCitySignal(mNC);
				break;
			case MsgDisbandUnitConfirmation mDUC:
				EmitDisbandUnitConfirmationSignal(mDUC);
				break;
			case MsgReplaceTerrainImprovementConfirmation mRTIC:
				EmitTerrainImprovementReplacementConfirmationSignal(mRTIC);
				break;
			case MsgSpaceshipPartBuilt mSPB:
				EmitSpaceshipPartBuilt(mSPB);
				break;
			case MsgSpaceshipDestroyed mSD:
				EmitSpaceshipDestroyed(mSD);
				break;
			case MsgVictory mV:
				EmitVictorySignal(mV);
				InterestingEvent();
				break;
		}
	}

	private void InterestingEvent() {
		// Break out of fast forward mode after interesting events.
		turnsLeftToFastForward = 0;
	}

	public override void _Process(double delta) {
		if (orderUnit != null && !TouchOrderValid())
			CancelTouchOrder();
		ProcessActions();
		ProcessCameraScrolling(delta);
		if (rallyCity != null && (HasVisibleModal() || CurrentState != GameState.PlayerTurn || rallyCity.owner != controller))
			CancelRallyPoint();
		EndIdleTurn();

		if (!EngineStorage.HasPendingAnimations())
			EngineStorage.ProcessNextMessageToEngine();

		FramePacing?.Update(delta, CurrentState == GameState.ComputerTurn || mapGesture.HasContacts
			|| IsMovingCamera || cameraKeys.Count != 0 || EngineStorage.HasPendingAnimations()
			|| EngineStorage.HasPendingMessagesToUI());

		if (CurrentState == GameState.ComputerTurn && TouchUI.Enabled) {
			if (EngineStorage.HasPendingMessagesToUI()) TouchTurnInbox.Process(controller.id, HandleEngineMessage);
		} else if (EngineStorage.TryDequeueNextMessageToUI(out MessageToUI msg))
			HandleEngineMessage(msg);
		else if (governmentNotices != null && CurrentState == GameState.PlayerTurn
				&& (pendingResearchPrompt || governmentNotices.Changed(controller))) {
			ProcessPlayerDecisions();
		} else if (celebrations.Count > 0 && CurrentState == GameState.PlayerTurn && !HasVisibleModal()) {
			// Give pending decisions priority. Show one wonder at a time.
			var notice = celebrations.Dequeue();
			if (notice.controllerId == controller.id)
				popupOverlay.ShowPopup(new WonderCelebration(notice), PopupOverlay.PopupCategory.Info);
		}
	}

	private void ProcessPlayerDecisions() {
		if (HasVisibleModal() || EngineStorage.HasPendingAnimations()) return;
		if (TouchUI.Enabled && (!CanInspectMap || GetTree().HasGroup("touch_order_menu"))) return;
		var data = EngineStorage.gameData;
		var unlocked = governmentNotices.Collect(data, controller);
		if (!data.observerMode && (GovernmentNotices.MustChoose(data, controller) || unlocked.Length > 0))
			ShowGovernments(unlocked);
		else if (pendingResearchPrompt) {
			pendingResearchPrompt = false;
			PromptForResearchIfNeeded();
		}
	}

	// If "location" is not already near the center of the screen, moves the camera to bring it into view.
	public void ensureLocationIsInView(Tile location) {
		if (WouldMoveCameraTo(location))
			mapView.centerCameraOnTile(location);
	}

	// Whether ensureLocationIsInView would move the camera to show the tile.
	public bool WouldMoveCameraTo(Tile location) {
		if (EngineStorage.gameData.observerMode)
			return false;
		if (!controller.tileKnowledge.isActiveTile(location) || location == Tile.NONE)
			return false;
		Vector2 relativeScreenLocation = mapView.screenLocationOfTile(location, true) / mapView.getVisibleAreaSize();
		return relativeScreenLocation.DistanceTo(new Vector2((float)0.5, (float)0.5)) > 0.30
			&& mapView.wouldCenteringMoveCamera(location);
	}

	private void _onEndTurnButtonPressed() {
		if (CurrentState == GameState.PlayerTurn) {
			OnPlayerEndTurn();
		} else {
			log.Information("It's not your turn!");
		}
	}

	// Runs any action a popup deferred until an advisor screen was closed.
	private void OnAdvisorVisibilityChanged() {
		if (!advisor.Visible) {
			popupOverlay.OnAdvisorClosed();
		}
	}

	// Prompts for a tech to research, or auto-picks one if prompts are disabled.
	private void PromptForResearchIfNeeded() {
		if (controller.cities.Count == 0 || popupOverlay.ShowingPopup) {
			return;
		}
		if (controller.GetAvailableTechsToResearch(EngineStorage.gameData.techs).Count == 0) {
			return;
		}

		if (controller.freeTechsRemaining > 0) {
			popupOverlay.ShowPopup(new ScienceSelection(controller, claimingFreeTech: true), PopupOverlay.PopupCategory.Info);
			return;
		}

		if (controller.currentlyResearchedTech != null) {
			return;
		}

		bool promptForResearch = PreferencesSettings.GetPromptForResearch();

		if (promptForResearch) {
			popupOverlay.ShowPopup(new ScienceSelection(controller), PopupOverlay.PopupCategory.Info);
		} else {
			PlayerAI.MaybePickTechToResearch(controller, EngineStorage.gameData.techs);
		}
	}

	private void OnPlayerStartTurn() {
		PlayEraMusic();
		EngineStorage.ReadGameData((GameData gameData) => {
			log.Information("Starting player turn");
			PerformAutosave(gameData);

			// Resolve any government choice before the next research prompt.
			if (!gameData.observerMode) pendingResearchPrompt = true;
			else PromptForResearchIfNeeded();

			// Allow fast forwarding in observer mode.
			if (gameData.observerMode && turnsLeftToFastForward > 0) {
				--turnsLeftToFastForward;
				new MsgEndTurn().send();
				return;
			}

			CurrentState = GameState.PlayerTurn;
		});

		if (TouchUI.Enabled) ContinueWorkPlans();
		EmitSignal(SignalName.PlayerTurnStart);
	}

	private int idleTurnEnded = -1;

	// With "Always wait at end of turn" off, a turn with nothing left to move
	// ends by itself: once, so that a riot warning leaves the turn to the player.
	private void EndIdleTurn() {
		if (PreferencesSettings.WaitAtEndOfTurn.Value || CurrentState != GameState.PlayerTurn || unitSelector?.NothingLeftToMove != true
				|| HasVisibleModal() || celebrations.Count > 0 || pendingResearchPrompt || EngineStorage.HasPendingAnimations()
				|| EngineStorage.HasPendingMessagesToUI() || EngineStorage.gameData.observerMode || idleTurnEnded == EngineStorage.gameData.turn) return;
		idleTurnEnded = EngineStorage.gameData.turn;
		OnPlayerEndTurn();
	}

	private void OnPlayerEndTurn() {
		if (CurrentState != GameState.PlayerTurn) {
			return;
		}

		// Prompt the user if they would have a city riot when the turn ended.
		bool doEndTurn = true;
		EngineStorage.ReadGameData((GameData gameData) => {
			if (controller.isHuman && PreferencesSettings.DisorderWarnings.Value) {
				foreach (City city in controller.cities) {
					City.Mood cityMood = city.RecalculateCitizenMoods(gameData);
					if (cityMood == City.Mood.Unhappy) {
						new MsgCityRiotWarning(this.controller.id, city).send();
						doEndTurn = false;
						return;
					}
				}
			}
		});
		if (doEndTurn) {
			DoActualEndTurn();
		}
	}

	private void DoActualEndTurn() {
		log.Information("Ending player turn");
		EmitSignal(SignalName.TurnEnded);
		log.Information("Starting computer turn");
		CurrentState = GameState.ComputerTurn;
		new MsgEndTurn {
			ResumeFolder = TouchUI.Enabled && PreferencesSettings.GetAutosaveTurns() > 0 ? campaignFolder : null
		}.send();
		EmitSignal(SignalName.PlayerTurnEnd);
	}

	// Keeps the finished game in the Hall of Fame. A nation that fell has its
	// entry already when a rival wins later.
	private void EnterHallOfFame(IVictory victory) {
		if (victory != null && controller.defeated) return;
		EngineStorage.ReadGameData(gameData =>
			new HallOfFame(GamePaths.HallOfFamePath).Add(HallOfFame.EntryFor(gameData, controller, victory)));
	}

	public void OnRetire() {
		SaveForResume();
		ReturnToMainMenu();
	}

	private void ReturnToMainMenu() {
		var error = GetTree().ChangeSceneToFile("res://UIElements/MainMenu/main_menu.tscn");
		if (error != Error.Ok) {
			log.Error("Could not return to main menu: {Error}", error);
			EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
				new InformationPopup(controller.id, Tr("Main Menu"), Tr("Could not open the main menu."), Advisor.None, Mood.None)));
		}
	}

	public void OnSaveGame() {
		FileDialog.ShowPicker(true, SaveNameGenerator.GenerateSaveFileName(EngineStorage.gameData, controller));
	}

	public void OnLoadGame() {
		FileDialog.ShowPicker();
	}

	public void OnOpenPreferences() {
		popupOverlay.OnHidePopup();
		if (preferences.Visible) {
			preferences.HidePreferences();
		} else {
			preferences.ShowPreferences();
		}
	}

	public void OnResolved() {
		popupOverlay.OnHidePopup();
	}

	public void _on_Zoom_value_changed(float value) {
		mapView.setCameraZoomFromMiddle(value);
	}

	public override void _Notification(int what) {
		if (what == NotificationApplicationFocusIn || what == NotificationApplicationResumed) {
			FramePacing?.Wake();
			savedOnFocusLoss = false;
		}
		if (!savedOnFocusLoss && (what == NotificationApplicationFocusOut || what == NotificationApplicationPaused))
			savedOnFocusLoss = SaveForResume();
		if (what == NotificationWMMouseExit || what == NotificationWMWindowFocusOut)
			mapPointer = null;
		if (what == NotificationWMWindowFocusOut || what == NotificationApplicationPaused
				|| (TouchUI.Enabled && what == NotificationApplicationFocusOut)) {
			if (mapGesture.IsRouting) CancelTouchOrder();
			mapGesture.Cancel();
			cameraKeys.Clear();
			IsMovingCamera = false;
		}
	}

	private void ProcessCameraScrolling(double delta) {
		if (mapGesture.IsRouting) {
			if (CurrentState != GameState.PlayerTurn || HasVisibleModal() || dragUnit != CurrentlySelectedUnit
					|| !CanDragUnit(dragUnit) || dragUnit.location != dragOrigin) {
				mapGesture.Cancel();
				CancelTouchOrder();
				return;
			}
			var size = GetViewport().GetVisibleRect().Size;
			var offset = mapGesture.RouteScroll(new(size.X, size.Y), delta);
			if (offset == System.Numerics.Vector2.Zero) return;
			var previous = mapView.cameraLocation;
			mapView.moveCamera(new Vector2(offset.X, offset.Y));
			if (mapView.cameraLocation != previous)
				DragTouchOrder(new Vector2(mapGesture.RoutePoint.X, mapGesture.RoutePoint.Y));
			return;
		}
		if (mapPointer == null && cameraKeys.Count == 0)
			return;

		Viewport viewport = GetViewport();
		if (CurrentState != GameState.PlayerTurn || HasVisibleModal() || !GetWindow().HasFocus()
				|| viewport.GuiGetFocusOwner() is LineEdit or TextEdit) {
			cameraKeys.Clear();
			mapPointer = null;
			return;
		}

		if (IsMovingCamera || Input.GetMouseButtonMask() != 0)
			return;

		Vector2 pointer = mapPointer ?? viewport.GetMousePosition();
		Vector2 direction = Vector2.Zero;
		if (cameraKeys.Count > 0) {
			if (cameraKeys.Contains(Key.Left)) direction.X--;
			if (cameraKeys.Contains(Key.Right)) direction.X++;
			if (cameraKeys.Contains(Key.Up)) direction.Y--;
			if (cameraKeys.Contains(Key.Down)) direction.Y++;
		} else {
			Rect2 bounds = viewport.GetVisibleRect();
			if (!bounds.HasPoint(pointer))
				return;
			if (pointer.X < bounds.Position.X + ScrollEdgeWidth) direction.X--;
			if (pointer.X >= bounds.End.X - ScrollEdgeWidth) direction.X++;
			if (pointer.Y < bounds.Position.Y + ScrollEdgeWidth) direction.Y--;
			if (pointer.Y >= bounds.End.Y - ScrollEdgeWidth) direction.Y++;
		}

		if (direction == Vector2.Zero)
			return;

		Vector2 before = mapView.cameraLocation;
		mapView.moveCamera(direction.Normalized() * CameraScrollSpeed * (float)Math.Min(delta, 0.05));
		if (before != mapView.cameraLocation)
			UpdatePointerTarget(pointer);
	}

	private readonly MapGesture mapGesture = new();

	// The GUI gets first refusal on contact down. Once a drag starts on the
	// map, keep tracking it even when the finger crosses the HUD.
	private void ContinueMapGesture(InputEvent input) {
		if (CurrentState != GameState.PlayerTurn || HasVisibleModal()) {
			if (mapGesture.IsRouting) CancelTouchOrder();
			mapGesture.Cancel();
			return;
		}
		if (input is InputEventScreenTouch { Pressed: true } second && mapGesture.IsRouting) {
			CancelTouchOrder();
			mapGesture.Begin(second.Index, new(second.Position.X, second.Position.Y), Time.GetTicksMsec());
			GetViewport().SetInputAsHandled();
			return;
		}
		if (input is InputEventScreenDrag drag && mapGesture.Owns(drag.Index)) {
			GetViewport().SetInputAsHandled();
			if (mapGesture.Drag(drag.Index, new(drag.Position.X, drag.Position.Y), Time.GetTicksMsec()) is { } motion) {
				mapView.moveCamera(new Vector2(motion.Pan.X, motion.Pan.Y));
				if (motion.Scale != 1)
					mapView.setCameraZoom(mapView.cameraZoom * motion.Scale, new Vector2(motion.Anchor.X, motion.Anchor.Y));
			} else if (mapGesture.IsRouting)
				DragTouchOrder(drag.Position);
		} else if (input is InputEventScreenTouch { Pressed: false } up && mapGesture.Owns(up.Index)) {
			GetViewport().SetInputAsHandled();
			if (up.Canceled && mapGesture.IsRouting) CancelTouchOrder();
			var command = mapGesture.End(up.Index, new(up.Position.X, up.Position.Y), Time.GetTicksMsec(), up.Canceled);
			if (command == MapGesture.Command.Preview) {
				DragTouchOrder(new Vector2(mapGesture.RoutePoint.X, mapGesture.RoutePoint.Y));
				return;
			}
			if (command == MapGesture.Command.None)
				return;
			Tile tile = PositionToTile(up.Position);
			if (!Tile.IsTileValid(tile))
				return;
			if (command == MapGesture.Command.Context) {
				if (orderUnit != null) {
					CancelTouchOrder();
					return;
				}
				HandleRightMouseButton(new InputEventMouseButton { Position = up.Position, ButtonIndex = MouseButton.Right });
			} else if (TouchUI.Enabled && rallyCity == null) {
				if (orderUnit != null) {
					// Drifting onto the previous target can adjust a preview,
					// but must not accidentally issue a move.
					var down = mapGesture.TapStart;
					PreviewTouchOrder(tile, confirmRepeatedTap: tile == orderTarget && PositionToTile(new(down.X, down.Y)) == tile);
				} else if (tile.cityAtTile?.owner == controller)
					doubleClickHandler.Accept(new InputEventMouseButton { Position = up.Position, Device = (int)InputEvent.DeviceIdEmulation });
				else
					TouchSelectTile(tile, up.Position);
			} else if (command == MapGesture.Command.Tap) {
				// There is no hover event before a touch order.
				UpdatePointerTarget(up.Position);
				HandleLeftMouseButton(new InputEventMouseButton { Position = up.Position, ButtonIndex = MouseButton.Left, Pressed = true });
				IsMovingCamera = false;
			}
		}
	}

	public override void _Input(InputEvent @event) {
		FramePacing?.Wake();
		if (@event is InputEventScreenTouch or InputEventScreenDrag) {
			mapPointer = null;
			ContinueMapGesture(@event);
			return;
		}
		// Only motion that reaches the map in _UnhandledInput can start edge scrolling.
		if (@event is InputEventMouseMotion)
			mapPointer = null;
		if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
			IsMovingCamera = false;
		if (@event is InputEventKey { Pressed: false } released)
			cameraKeys.Remove(released.Keycode);

		if ((HasVisibleModal() && !IsModalSwitchEvent(@event)) || CurrentState == GameState.ComputerTurn) {
			return;
		}

		if (@event is InputEventKey e && e.Pressed && !e.IsAction(C7Action.UnitGoto)) {
			if (e.Keycode is Key.Left or Key.Right or Key.Up or Key.Down
					&& !e.ShiftPressed && !e.CtrlPressed && !e.AltPressed && !e.MetaPressed) {
				if (GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit)) {
					if (!e.Echo)
						cameraKeys.Add(e.Keycode);
					GetViewport().SetInputAsHandled();
				}
				return;
			}
			if (orderUnit == null)
				this.SetGotoMode(false);
		}
	}

	public override void _UnhandledInput(InputEvent @event) {
		// Don't handle if there's an open modal, or if it's the AI's turn
		if ((HasVisibleModal() && !IsModalSwitchEvent(@event)) || CurrentState == GameState.ComputerTurn) {
			IsMovingCamera = false;
			return;
		}

		// If a text input has focus, don't send keys/mouse actions to the game
		if (@event is InputEventKey || @event is InputEventMouseButton) {
			Control focusOwner = GetViewport().GuiGetFocusOwner();
			if (focusOwner is LineEdit || focusOwner is TextEdit) {
				return;
			}
		}

		// Godot also creates mouse events for GUI controls. Do not execute
		// the same command twice or start desktop edge scrolling from a tap.
		if (@event is InputEventMouse && @event.Device == InputEvent.DeviceIdEmulation)
			return;
		if (@event is InputEventScreenTouch { Pressed: true, Canceled: false } down) {
			if (TouchUI.Enabled && TouchUI.NearButton(GetViewport(), down.Position)) {
				GetViewport().SetInputAsHandled();
				return;
			}
			if (GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit)) {
				dragUnit = CurrentlySelectedUnit;
				dragOrigin = CanDragUnit(dragUnit) ? dragUnit.location : null;
				dragCell = null;
				mapGesture.Begin(down.Index, new(down.Position.X, down.Position.Y), Time.GetTicksMsec(),
					dragOrigin != null && PositionToTile(down.Position) == dragOrigin);
				GetViewport().SetInputAsHandled();
			}
			return;
		}

		// Control node must not be in the way and/or have mouse pass enabled
		if (@event is InputEventMouseButton eventMouseButton) {
			HandleMouseButtonInput(eventMouseButton);
		} else if (@event is InputEventMouseMotion eventMouseMotion) {
			mapPointer = eventMouseMotion.Position;
			HandleMouseMotionInput(eventMouseMotion);
		} else if (@event is InputEventKey eventKeyDown && eventKeyDown.Pressed) {
			HandleKeyboardInput(eventKeyDown);
		} else if (@event is InputEventMagnifyGesture magnifyGesture) {
			HandleMagnifyGesture(magnifyGesture);
		}
	}

	private void HandleMouseButtonInput(InputEventMouseButton eventMouseButton) {
		if (CurrentState == GameState.ComputerTurn) return;
		if (eventMouseButton.ButtonIndex == MouseButton.Left) {
			HandleLeftMouseButton(eventMouseButton);
		} else if (eventMouseButton.ButtonIndex == MouseButton.Right && !eventMouseButton.IsPressed()) {
			HandleRightMouseButton(eventMouseButton);
		} else if (eventMouseButton.ButtonIndex == MouseButton.WheelUp) {
			AdjustZoom(0.1f);
		} else if (eventMouseButton.ButtonIndex == MouseButton.WheelDown) {
			AdjustZoom(-0.1f);
		}
	}

	private void AdjustZoom(float delta) {
		if (interactablePopUpController.Visible) return;

		float newScale = mapView.cameraZoom + delta;
		mapView.setCameraZoom(newScale, GetViewport().GetMousePosition());
		GetViewport().SetInputAsHandled();
	}

	private void HandleLeftMouseButton(InputEventMouseButton eventMouseButton) {
		GetViewport().SetInputAsHandled();
		if (orderUnit != null) {
			Tile target = PositionToTile(eventMouseButton.Position);
			if (eventMouseButton.Pressed && Tile.IsTileValid(target)) PreviewTouchOrder(target);
			return;
		}
		if (rallyCity != null) {
			if (eventMouseButton.Pressed) {
				Tile target = PositionToTile(eventMouseButton.Position);
				if (Tile.IsTileValid(target) && rallyCity.SetRallyPoint(target, rallyContinent)) {
					new MsgShowTemporaryPopup(controller.id, Tr("Rally point set"), target).send();
					CancelRallyPoint();
				} else {
					rallyHint.Text = Tr("Choose a known friendly or neutral tile. Esc cancels.");
				}
			}
			return;
		}
		Control uiHover = GetViewport().GuiGetHoveredControl();
		// Can't drag the map when the mouse is over a ui element
		if (eventMouseButton.IsPressed() && uiHover is not TextureButton) {
			OldPosition = eventMouseButton.Position;
			IsMovingCamera = true;

			if (CanDoubleClick(eventMouseButton)) {
				doubleClickHandler.Accept(eventMouseButton);
			} else {
				OnSingleLeftMouseButtonClick(eventMouseButton);
			}
		} else {
			IsMovingCamera = false;
		}
	}

	private Tile PositionToTile(Vector2 position) {
		Tile tile = null;
		EngineStorage.ReadGameData((GameData gameData) => {
			tile = mapView.tileOnScreenAt(gameData.map, position);
		});
		return tile;
	}

	private bool CanDoubleClick(InputEventMouseButton eventMouseButton) {
		Tile tile = PositionToTile(eventMouseButton.Position);

		return gotoInfo == null && tile?.cityAtTile?.owner == controller;
	}

	private void OnSingleLeftMouseButtonClick(InputEventMouseButton eventMouseButton) {
		if (eventMouseButton.Device == InputEvent.DeviceIdEmulation) {
			// A delayed city tap must never confirm a subsequent order.
			Tile city = PositionToTile(eventMouseButton.Position);
			if (orderUnit == null && !HasVisibleModal() && city?.cityAtTile?.owner == controller)
				TouchSelectTile(city, eventMouseButton.Position);
		} else if (gotoInfo != null) {
			this.ResolveMovement(gotoInfo);
			this.SetGotoMode(false);
		} else if (bombardInfo != null) {
			Tile tile = PositionToTile(eventMouseButton.Position);
			ResolveMission(bombardInfo, tile);
			setBombard(null);
		} else {
			// Select unit on tile at mouse location
			HandleUnitSelectionTileClick(eventMouseButton);
		}
	}

	private void OnDoubleLeftMouseButtonClick(InputEventMouseButton eventMouseButton) {
		Tile tile = PositionToTile(eventMouseButton.Position);
		if (tile?.cityAtTile?.owner == controller) {
			EngineStorage.ReadGameData((GameData gameData) => {
				ShowCityScreenForCity(gameData, tile.cityAtTile);
			});
		}
	}

	private void HandleUnitSelectionTileClick(InputEventMouseButton eventMouseButton) {
		Tile tile = PositionToTile(eventMouseButton.Position);
		if (tile == null) {
			return;
		}

		// TODO: This should really be the top unit.
		MapUnit unit = tile.unitsOnTile.FirstOrDefault();
		if (unit == null || unit.owner != controller) {
			return;
		}

		SelectUnit(unit, eventMouseButton.Position);
	}

	private void SelectUnit(MapUnit unit, Vector2 screenPosition) {
		bool canMove = unitSelector.SetSelectedUnit(unit);

		if (unit.WorkerJob != null) {
			return;
		}

		Tile tile = PositionToTile(screenPosition);

		if (!canMove) {
			new MsgShowTemporaryPopup(controller.id, Tr("This unit has already moved."), tile).send();
		}
	}

	public void SelectUnit(MapUnit unit) {
		var screenPos = mapView.screenLocationOfTile(unit.location);
		SelectUnit(unit, screenPos);
	}

	private City rallyCity;
	private bool rallyContinent;
	private Label rallyHint;

	public void ShowCityOrders(City city) {
		ShowCityScreenForCity(EngineStorage.gameData, city);
		cityScreen.ShowProductionMenu();
	}

	public void PickRallyPoint(City city, bool continent) {
		CancelRallyPoint();
		SetGotoMode(false);
		setBombard(null);
		IsMovingCamera = false;
		rallyCity = city;
		rallyContinent = continent;
		rallyHint = new Label {
			Text = continent ? Tr("Choose a rally point for this continent. Esc cancels.")
				: TrFormat("Choose a rally point for {0}. Esc cancels.", city.name),
			HorizontalAlignment = HorizontalAlignment.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore
		};
		var box = new StyleBoxFlat { BgColor = new Color("fff0cb"), BorderColor = new Color("8c794f") };
		box.SetBorderWidthAll(2);
		box.SetContentMarginAll(8);
		rallyHint.AddThemeStyleboxOverride("normal", box);
		rallyHint.AddThemeColorOverride("font_color", new Color("372c1e"));
		GetNode("CanvasLayer").AddChild(rallyHint);
		rallyHint.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
		rallyHint.GrowHorizontal = Control.GrowDirection.Both;
		rallyHint.Position += new Vector2(0, 68);
	}

	private void CancelRallyPoint() {
		rallyCity = null;
		rallyHint?.QueueFree();
		rallyHint = null;
	}

	private void HandleRightMouseButton(InputEventMouseButton eventMouseButton) {
		if (rallyCity != null) {
			CancelRallyPoint();
			return;
		}
		this.SetGotoMode(false);

		Tile tile = PositionToTile(eventMouseButton.Position);
		if (Tile.IsTileValid(tile)) {
			HandleRightClickOnTile(tile, eventMouseButton);
		} else {
			log.Debug("Didn't click on any tile");
		}
	}

	private void HandleRightClickOnTile(Tile tile, InputEventMouseButton eventMouseButton) {
		bool shiftDown = Input.IsKeyPressed(Godot.Key.Shift);

		var activeTile = controller.tileKnowledge.isActiveTile(tile);

		if (bombardInfo != null)
			setBombard(null);
		// Handle the shortcut of shift+right clicking a city to get the change production menu.
		else if (shiftDown && activeTile && tile.cityAtTile?.owner == controller)
			new RightClickChooseProductionMenu(this, tile.cityAtTile).Open(eventMouseButton.Position);
		else if (!shiftDown && activeTile && tile.unitsOnTile.Count > 0)
			// There are units on this title, so open that menu.
			new RightClickTileMenu(this, tile).Open(eventMouseButton.Position);
		else if (!shiftDown && activeTile && tile.cityAtTile?.owner == controller)
			// There are no units, but this is the player's city.
			new RightClickCityMenu(this, tile).Open(eventMouseButton.Position);
		else
			ShowTileInfo(tile);

		LogTileDetails(tile);
	}

	public void ShowTileInfo(Tile tile) {
		tileInfo = new TileInfo(tile);
		var zoom = mapView.cameraZoom;
		var tileCenter = mapView.screenLocationOfTileAbsolute(tile, true);
		var tileInfoPopup = new TileInfoPopup(this, tile, tileCenter, zoom);
		popupOverlay.ShowPopup(tileInfoPopup, PopupOverlay.PopupCategory.TileInfo);
	}

	public void HideTileInfo() {
		tileInfo = null;
		popupOverlay.OnHidePopup();
	}

	private void LogTileDetails(Tile tile) {
		string yield = tile.YieldString(controller);
		log.Debug($"({tile.XCoordinate}, {tile.YCoordinate}): {tile.overlayTerrainType.DisplayName} {yield}");

		if (tile.cityAtTile != null) {
			LogCityDetails(tile.cityAtTile);
		}

		if (tile.unitsOnTile.Count > 0) {
			LogUnitDetails(tile.unitsOnTile);
		}
	}

	private void LogCityDetails(City city) {
		log.Debug($"  {city.name}, production {city.shieldsStored} of {city.owner.ShieldCost(city.itemBeingProduced)}");
		foreach (CityResident resident in city.residents) {
			log.Debug($"  Resident working at {resident.tileWorked}");
		}
	}

	private void LogUnitDetails(List<MapUnit> unitsOnTile) {
		foreach (MapUnit unit in unitsOnTile) {
			log.Debug("  Unit on tile: " + unit);
			if (unit.currentAI != null) {
				log.Debug("  Strategy: " + unit.currentAI.SummarizePlan());
			}
		}
	}

	private void HandleMouseMotionInput(InputEventMouseMotion eventMouseMotion) {
		if (IsMovingCamera) {
			GetViewport().SetInputAsHandled();
			mapView.cameraLocation += OldPosition - eventMouseMotion.Position;
			OldPosition = eventMouseMotion.Position;
		} else {
			UpdatePointerTarget(eventMouseMotion.Position);
		}
	}

	private void UpdatePointerTarget(Vector2 position) {
		if (orderUnit != null) return;
		if (gotoInfo != null) {
			gotoInfo = GetGotoInfo(position);
		} else if (bombardInfo != null) {
			bombardInfo.mouseTile = PositionToTile(position);
		}
	}

	private void HandleKeyboardInput(InputEventKey eventKeyDown) {
		if (interactablePopUpController.Visible)
			return;

		if (eventKeyDown.Keycode == Godot.Key.O && eventKeyDown.ShiftPressed && eventKeyDown.IsCommandOrControlPressed() && eventKeyDown.AltPressed) {
			ToggleObserverMode();
		}

		if (eventKeyDown.Keycode == Godot.Key.M && eventKeyDown.ShiftPressed && eventKeyDown.IsCommandOrControlPressed() && eventKeyDown.AltPressed) {
			ToggleRevealMap();
			return;
		}

		if (eventKeyDown.Keycode == Godot.Key.P && eventKeyDown.IsCommandOrControlPressed()) {
			if (preferences.Visible) {
				preferences.HidePreferences();
			} else {
				preferences.ShowPreferences();
			}
			return;
		}

		if (eventKeyDown.Keycode == Godot.Key.M
			&& eventKeyDown.IsCommandOrControlPressed()
			&& eventKeyDown.ShiftPressed
			&& !eventKeyDown.AltPressed) {
			ToggleCleanMap();
			return;
		}

		if (eventKeyDown.Keycode == Godot.Key.N
			&& eventKeyDown.IsCommandOrControlPressed()
			&& eventKeyDown.ShiftPressed
			&& !eventKeyDown.AltPressed) {
			EmitCleanMapPreferencesSignal();
			return;
		}

		// Civ3's Shift+N.
		if (eventKeyDown.Keycode == Godot.Key.N && eventKeyDown.ShiftPressed && !eventKeyDown.IsCommandOrControlPressed()
				&& !eventKeyDown.AltPressed && CurrentState == GameState.PlayerTurn && HasCurrentlySelectedUnit() && !HasVisibleModal()) {
			AskUnitName(CurrentlySelectedUnit);
			return;
		}

		if (eventKeyDown.Keycode == Godot.Key.F1) {
			EmitSignal(SignalName.ShowSpecificAdvisor, C7Action.ShowDomesticAdvisor);
		}
		if (eventKeyDown.Keycode == Godot.Key.F2) {
			EmitSignal(SignalName.ShowSpecificAdvisor, C7Action.ShowTradeAdvisor);
		}
		if (eventKeyDown.Keycode == Godot.Key.F3) {
			EmitSignal(SignalName.ShowSpecificAdvisor, C7Action.ShowMilitaryAdvisor);
		}
		if (eventKeyDown.Keycode == Godot.Key.F4) {
			EmitSignal(SignalName.ShowSpecificAdvisor, C7Action.ShowForeignAdvisor);
		}
		if (eventKeyDown.Keycode == Godot.Key.F5) {
			EmitSignal(SignalName.ShowSpecificAdvisor, C7Action.ShowCulturalAdvisor);
		}
		if (eventKeyDown.Keycode == Godot.Key.F6) {
			EmitSignal(SignalName.ShowSpecificAdvisor, C7Action.ShowScienceAdvisor);
		}

		if (eventKeyDown.Keycode == Godot.Key.F7) {
			EmitSignal(SignalName.ShowGameView, C7Action.ShowWondersView);
		}
		if (eventKeyDown.Keycode == Godot.Key.F8) {
			EmitSignal(SignalName.ShowGameView, C7Action.ShowVictoryStatusView);
		}
		if (eventKeyDown.Keycode == Godot.Key.F9) {
			EmitSignal(SignalName.ShowGameView, C7Action.ShowPalaceView);
		}
		if (eventKeyDown.Keycode == Godot.Key.F10) {
			EmitSignal(SignalName.ShowGameView, C7Action.ShowSpaceRaceView);
		}
		if (eventKeyDown.Keycode == Godot.Key.F11) {
			EmitSignal(SignalName.ShowGameView, C7Action.ShowDemographicsView);
		}

		if (eventKeyDown.Keycode == Godot.Key.C) {
			CenterScreenOnActiveUnit();
		}
		if (eventKeyDown.Keycode == Godot.Key.H) {
			City capital = controller.cities.Find(c => c.IsCapital());
			if (capital != null) {
				mapView.centerCameraOnTile(capital.location);
			}
		}
		// For inputs that have the same keys mapped to multiple actions like G
		// we need to manually handle what is triggered by adding extra conditions.
		// Otherwise when pressing CTRL + G for example, both the go-to
		// and the toggle grid actions are triggered, because godot does not distinguish
		// single key presses from combos, it sends both signals.
		// Sometimes even worse, when pressing CTRL + G, it only sends the go-to signal.
		// We continue to map these to an action and not call them directly,
		// because we could add a button in the ui that does the same and this would call the action too.
		if (eventKeyDown.Keycode == Godot.Key.G) {
			// Toggle Coordinates
			if (eventKeyDown.IsCommandOrControlPressed()
				&& eventKeyDown.ShiftPressed
				&& eventKeyDown.AltPressed) {
				ProcessAction(C7Action.ToggleCoordinates);
			}
			// Toggle Grid
			else if (eventKeyDown.IsCommandOrControlPressed()) {
				ProcessAction(C7Action.ToggleGrid);
			}
			// Trigger Unit go-to
			else if (!eventKeyDown.IsCommandOrControlPressed()
					   && !eventKeyDown.ShiftPressed
					   && !eventKeyDown.AltPressed) {
				ProcessAction(C7Action.UnitGoto);
			}
		}
	}

	private void ToggleObserverMode() {
		EngineStorage.ReadGameData((GameData gameData) => {
			gameData.observerMode = !gameData.observerMode;
			if (gameData.observerMode) {
				SetObserverModeOn(gameData);
			} else {
				SetObserverModeOff(gameData);
			}
		});
	}

	private void ToggleRevealMap() {
		EngineStorage.ReadGameData((GameData gameData) => {
			gameData.revealMap = !gameData.revealMap;
		});
	}

	private void SetObserverModeOn(GameData gameData) {
		gameData.revealMap = true;
		foreach (Player player in gameData.players) {
			player.isHuman = false;
		}
		animationController.SetAnimationsEnabled(false);
		popupOverlay.ShowPopup(
			new TextDialog(Tr("How many turns to fast forward through?"),
							Tr("Turns: "), "100",
							BoxContainer.AlignmentMode.Begin,
							(string turns) => { turnsLeftToFastForward = int.Parse(turns); }),
				PopupOverlay.PopupCategory.Advisor);
	}

	private void SetObserverModeOff(GameData gameData) {
		gameData.revealMap = false;
		foreach (Player player in gameData.players) {
			if (player.id == EngineStorage.uiControllerID) {
				player.isHuman = true;
			}
		}
	}

	private void ToggleGridCoordinates() {
		EngineStorage.ReadGameData((GameData gameData) => {
			gameData.showGridCoordinates = !gameData.showGridCoordinates;
		});
	}

	private void CenterScreenOnActiveUnit() {
		if (mapView == null || !HasCurrentlySelectedUnit()) {
			return;
		}
		mapView.centerCameraOnTile(CurrentlySelectedUnit.location);
	}

	private void ToggleCleanMap() {
		CleanMapSettings.Enabled = !CleanMapSettings.Enabled;
		mapView?.ApplyCleanMapPreferences();
	}

	private void ToggleCameraZoom() {
		if (mapView == null) {
			return;
		}
		if (mapView.cameraZoom != 1) {
			mapView.setCameraZoomFromMiddle(1.0f);
		} else {
			mapView.setCameraZoomFromMiddle(0.5f);
		}
	}

	private void HandleMagnifyGesture(InputEventMagnifyGesture magnifyGesture) {
		double newScale = mapView.cameraZoom * magnifyGesture.Factor;

		mapView.setCameraZoom((float)newScale, magnifyGesture.Position);
	}

	private void ProcessActions() {
		Godot.Collections.Array<StringName> actions = InputMap.GetActions();

		foreach (StringName action in actions) {
			if (Input.IsActionJustPressed(action, exactMatch: true)) {
				ProcessAction(action.ToString());
			} else if (Input.IsActionJustReleased(action)) {
				ProcessOnReleaseAction(action.ToString());
			}
		}
	}

	private void ProcessOnReleaseAction(string currentAction) {
		if (currentAction == C7Action.EnableTempAnimations) {
			animationController.SetAnimationsEnabled(true);
		}
	}

	public bool HasVisibleModal() => cityScreen.Visible || HasOtherModal();

	internal bool HasOtherModal() {
		if (popupOverlay.Visible || diplomacy.Visible)
			return true;

		if (advisor.Visible || gameViews.Visible || preferences.Visible)
			return true;

		if (FileDialog != null && FileDialog.IsOpen)
			return true;

		if (interactablePopUpController != null && interactablePopUpController.Visible)
			return true;

		return false;
	}

	private bool IsModalSwitchEvent(InputEvent @event) {
		if (FileDialog?.IsOpen == true) return false;
		if (@event is InputEventKey eventKeyDown && eventKeyDown.Pressed) {
			return eventKeyDown.Keycode is >= Key.F1 and <= Key.F11;
		}

		return false;
	}

	private void ProcessAction(string currentAction) {
		if (orderUnit != null && (currentAction == C7Action.Escape || currentAction.StartsWith("unit_")
				|| C7Action.ToTileDirection(currentAction).HasValue)) {
			bool toggleOff = currentAction == C7Action.Escape ||
				(currentAction == C7Action.UnitGoto && gotoInfo != null) ||
				(bombardInfo != null && C7Action.ToUnitAction(currentAction) == bombardInfo.mission);
			CancelTouchOrder();
			if (toggleOff) return;
		}
		if (rallyCity != null) {
			if (currentAction == C7Action.Escape) CancelRallyPoint();
			return;
		}

		if (currentAction == C7Action.Escape && interactablePopUpController.Visible) {
			interactablePopUpController.OnEscape();
			return;
		}

		if (interactablePopUpController.Visible) {
			return;
		}

		if (currentAction == C7Action.Escape && tileInfo != null) {
			HideTileInfo();
			return;
		}

		if (currentAction == C7Action.Escape && popupOverlay.ShowingPopup) {
			popupOverlay.OnHidePopup();
			return;
		}

		if (currentAction == C7Action.Escape && cityScreen.Visible) {
			if (!cityScreen.CloseTilePicker() && !cityScreen.CloseProductionMenu()) cityScreen.Hide();
			return;
		}

		if (currentAction == C7Action.Escape && advisor.Visible) {
			advisor.OnHide();
			return;
		}

		if (currentAction == C7Action.OpenPreferences) {
			if (preferences.Visible) {
				preferences.HidePreferences();
			} else {
				preferences.ShowPreferences();
			}
			return;
		}

		if (currentAction == C7Action.Escape && preferences.Visible) {
			preferences.HidePreferences();
			return;
		}

		if (currentAction == C7Action.Escape && gameViews.Visible) {
			gameViews.Hide();
			return;
		}

		if (currentAction == C7Action.Escape && diplomacy.Visible) {
			if (TouchUI.Enabled && diplomacy.CloseDealPanel()) return;
			diplomacy.Hide();
			return;
		}

		if (currentAction == C7Action.Escape && bombardInfo != null) {
			setBombard(null);
			return;
		}

		// never poll for actions if UI elements are visible
		if (HasVisibleModal()) {
			return;
		}

		if (currentAction == C7Action.OpenGameMenu) {
			EmitGameMainMenuSignal();
			return;
		}

		if (currentAction == C7Action.SaveGame) {
			OnSaveGame();
			return;
		}

		if (currentAction == C7Action.LoadGame) {
			OnLoadGame();
			return;
		}

		if (currentAction == C7Action.Retire) {
			EmitRetireConfirmationSignal();
			return;
		}

		if (currentAction == C7Action.EndTurn && !this.HasCurrentlySelectedUnit()) {
			log.Verbose("end_turn key pressed");
			this.OnPlayerEndTurn();
		}

		if (this.HasCurrentlySelectedUnit()) {
			TileDirection? dir = C7Action.ToTileDirection(currentAction);

			if (dir.HasValue) {
				this.gotoInfo = GetGotoInfo(CurrentlySelectedUnit.location.GetTileAtNeighborIndex((int)(dir) + 1));
				this.ResolveMovement(this.gotoInfo);
				this.SetGotoMode(false);
			}
		}

		if (currentAction == C7Action.ToggleGrid) {
			bool newValue = !this.mapView.gridLayer.visible;
			this.mapView.gridLayer.visible = newValue;
			PreferencesSettings.SetShowGrid(newValue);
		}

		if (currentAction == C7Action.ToggleCoordinates) {
			ToggleGridCoordinates();
		}

		if (currentAction == C7Action.Escape && this.gotoInfo == null) {
			log.Debug("Got request for escape/quit");
			EmitQuitGameSignal();
		}

		if (currentAction == C7Action.ToggleZoom) {
			ToggleCameraZoom();
		}

		if (currentAction == C7Action.ToggleAnimations) {
			animationController.ToggleAnimationsEnabled();
		}

		if (currentAction == C7Action.EnableTempAnimations) {
			animationController.SetAnimationsEnabled(false);
		}

		// actions with unit buttons, which are only relevant during the player
		// turn.
		if (CurrentState != GameState.PlayerTurn) {
			return;
		}

		if (!IsMapUnitValid(CurrentlySelectedUnit)) return;

		if (currentAction == C7Action.UnitHold) {
			new ActionToEngineMsg(() => CurrentlySelectedUnit?.SkipTurn()).send();
		}

		if (currentAction == C7Action.UnitWait) {
			if (CurrentlySelectedUnit.movementPoints.canMove)
				UnitInteractions.waitUnit(CurrentlySelectedUnit.id);
			unitSelector.SetNextUnit();
		}

		if (currentAction == C7Action.UnitFortify) {
			new MsgSetFortification(CurrentlySelectedUnit.id, true).send();
		}

		if (currentAction == C7Action.UnitSacrifice) {
			ConfirmSacrifice(CurrentlySelectedUnit);
			return;
		}

		if (currentAction == C7Action.UnitDisband) {
			new MsgDisbandUnitConfirmation(CurrentlySelectedUnit).send();
		}

		// unit_goto's behavior is more complicated than other actions - it
		// toggles the go to state, but must be detoggled in _*Input methods if
		// it is not the input being pressed.
		if (currentAction == C7Action.UnitGoto) {
			this.SetGotoMode(true);
		}

		if (currentAction == C7Action.UnitExplore) {
			new ActionToEngineMsg(() => CurrentlySelectedUnit.Explore()).send();
		}

		if (currentAction == C7Action.UnitAutomate) {
			new ActionToEngineMsg(() => CurrentlySelectedUnit.Automate()).send();
		}

		if (currentAction == C7Action.UnitPillage) {
			MapUnit pillager = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => pillager.Pillage()).send();
		}

		if (currentAction == C7Action.UnitUpgrade) {
			MapUnit upgraded = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => UnitUpgrade.Order(EngineStorage.gameData, upgraded)).send();
		}

		if (currentAction == C7Action.UnitUpgradeAll) {
			MapUnit upgraded = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => UnitUpgrade.OrderAllOfType(EngineStorage.gameData, upgraded)).send();
		}

		if (currentAction == C7Action.UnitAutomatePollution) {
			new ActionToEngineMsg(() => CurrentlySelectedUnit.AutomatePollutionCleanup()).send();
		}

		if (currentAction == C7Action.UnitSentry) {
			MapUnit sentry = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => sentry.Sentry()).send();
		}

		if (currentAction == C7Action.UnitSentryEnemyOnly) {
			MapUnit sentry = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => sentry.Sentry(enemyOnly: true)).send();
		}

		// B builds a city, joins one or founds a colony, whichever the unit
		// can do where it stands, as in Civ3.
		if (currentAction == C7Action.UnitJoinCity
			|| (currentAction == C7Action.UnitBuildCity && !CurrentlySelectedUnit.canBuildCity() && Colonies.CanJoinCity(CurrentlySelectedUnit))) {
			MapUnit joining = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => Colonies.JoinCity(joining)).send();
		} else if (currentAction == C7Action.UnitBuildColony
			|| (currentAction == C7Action.UnitBuildCity && !CurrentlySelectedUnit.canBuildCity() && Colonies.CanBuildColony(CurrentlySelectedUnit))) {
			MapUnit founder = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => Colonies.BuildColony(founder)).send();
		}

		if (currentAction == C7Action.UnitBuildCity && CurrentlySelectedUnit.canBuildCity()) {
			EngineStorage.ReadGameData((GameData gameData) => {
				MapUnit currentUnit = gameData.GetUnit(CurrentlySelectedUnit.id);
				if (currentUnit?.owner == controller)
					new MsgNameCity(currentUnit, controller.GetNextCityName()).send();
			});
		}

		if (currentAction == C7Action.UnitBombard) {
			if (CurrentlySelectedUnit.HasBombardAbility()) {
				EngineStorage.ReadGameData((GameData gameData) => {
					MapUnit currentUnit = gameData.GetUnit(CurrentlySelectedUnit.id);
					setBombard(currentUnit);
				});
			}
		}

		// The planes' missions on a square: pick the square first.
		UnitAction? airMission = C7Action.ToUnitAction(currentAction);
		if (airMission is UnitAction.Bombing or UnitAction.PrecisionBombing or UnitAction.Recon or UnitAction.Rebase
				or UnitAction.Airlift or UnitAction.Airdrop
			&& CurrentlySelectedUnit.GetAvailableActions().Contains(airMission.Value)) {
			EngineStorage.ReadGameData((GameData gameData) => {
				MapUnit currentUnit = gameData.GetUnit(CurrentlySelectedUnit.id);
				setBombard(currentUnit, airMission.Value);
			});
		}
		if (currentAction == C7Action.UnitAirSuperiority && CurrentlySelectedUnit.CanStartAirSuperiority()) {
			MapUnit fighter = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => fighter.StartAirSuperiority()).send();
		}


		if (currentAction == C7Action.UnitLoad) {
			// Civ3's [L] both loads and unloads ("Погрузить/разгрузить", the
			// Civilopedia's hotkeys); [U] is the upgrade.
			if (!CurrentlySelectedUnit.GetAvailableActions().Contains(UnitAction.Load)
					&& CurrentlySelectedUnit.GetAvailableActions().Contains(UnitAction.Unload)) {
				UnloadSelectedTransport();
			} else {
				new MsgSelectTransport(CurrentlySelectedUnit).send();
			}
		}
		if (currentAction == C7Action.UnitUnload) {
			UnloadSelectedTransport();
		}
		if (currentAction == C7Action.UnitBuildArmy && CurrentlySelectedUnit.CanBuildArmy()) {
			MapUnit leader = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => leader.BuildArmy()).send();
		}
		if (currentAction == C7Action.UnitHurryBuilding && CurrentlySelectedUnit.CanHurryBuilding()) {
			MapUnit leader = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => leader.HurryBuilding()).send();
		}
		if (currentAction == C7Action.UnitScienceAge && CurrentlySelectedUnit.CanStartScienceAge()) {
			MapUnit leader = CurrentlySelectedUnit;
			new ActionToEngineMsg(() => leader.StartScienceAge()).send();
		}

		Terraform terraform = C7Action.ToTerraform(currentAction);

		// the `r` key is mapped to the 'Build Road' action
		// if there is a road we want to map this to 'Build Railroad' action
		if (CurrentlySelectedUnit.location.HasRoad()
			&& !CurrentlySelectedUnit.location.HasRailroad()
			&& currentAction == C7Action.UnitBuildRoad) {
			terraform = C7Action.ToTerraform(C7Action.UnitBuildRailroad);
		}

		if (terraform == null || !CurrentlySelectedUnit.CanPerformTerraformAction(terraform))
			return;

		TerrainImprovement replacementTarget = CurrentlySelectedUnit.location.overlays.GetReplacementTarget(terraform);
		if (replacementTarget != null) {
			new MsgReplaceTerrainImprovementConfirmation(CurrentlySelectedUnit, replacementTarget, terraform).send();
			return;
		}
		new MsgStartWorkerJob(CurrentlySelectedUnit, terraform).send();
	}

	private void SetGotoMode(bool isOn) {
		if (isOn) {
			this.gotoInfo = new();
			if (TouchUI.Enabled) ShowTouchOrder(Tr("Choose a destination"));
		} else {
			if (gotoInfo != null && orderUnit != null) ClearTouchOrder();
			this.gotoInfo = null;
			this.lastTile = null;
		}
	}

	private void setBombard(MapUnit bombardingUnit, UnitAction mission = UnitAction.Bombard) {
		if (bombardInfo != null && orderUnit != null) ClearTouchOrder();
		bombardInfo = bombardingUnit == null ? null : new BombardInfo(bombardingUnit, mission);
		if (bombardInfo != null && TouchUI.Enabled) ShowTouchOrder(MissionName());
		if (bombardingUnit == null)
			Input.SetCustomMouseCursor(null);
	}

	private void UnloadSelectedTransport() {
		if (!TouchForcesMenu.ChoosePassengers(this, CurrentlySelectedUnit))
			new MsgUnloadTransport(CurrentlySelectedUnit.id).send();
	}

	private void ResolveMovement(GotoInfo info, MapUnit attacker = null, ID defenderId = null) {
		if (info == null) {
			return;
		}

		log.Debug($"Resolve movement intent: {info.intent}");

		if (info.intent == Intent.NoticeUnit) {
			new MsgShowTemporaryPopup(controller.id, Tr("Non-combat units may not attack."), info.destinationTile).send();
			return;
		}
		if (info.intent == Intent.NoticeCity) {
			new MsgShowTemporaryPopup(controller.id, Tr("Only combat units can capture cities and improvements."), info.destinationTile).send();
			return;
		}
		if (info.intent == Intent.NoticeAlliance) {
			new MsgShowTemporaryPopup(controller.id, Tr("No aggression against alliance."), info.destinationTile).send();
			return;
		}

		// Say so before asking whether to declare war over the square.
		if (CurrentlySelectedUnit.location.neighbors.ContainsValue(info.destinationTile)
				&& CurrentlySelectedUnit.HasSpentAttackOn(info.destinationTile)) {
			new MsgShowTemporaryPopup(controller.id, Tr("Already attacked this turn"), info.destinationTile).send();
			return;
		}

		if (info.moveCost == -1) {
			return;
		}

		// A stealthy unit picks its victim. On the iPad the confirmation of the
		// order has asked already.
		if (!TouchUI.Enabled && defenderId == null && info.intent is Intent.Fight or Intent.WarDeclaration
				&& CurrentlySelectedUnit.location.neighbors.ContainsValue(info.destinationTile)) {
			var choices = CurrentlySelectedUnit.StealthTargets(info.destinationTile);
			if (choices.Count > 0) {
				OpenStealthMenu(CurrentlySelectedUnit, info, choices);
				return;
			}
		}

		EngineStorage.ReadGameData((GameData gameData) => {
			// If this move would require declaring war, display a popup that checks
			// if the player really wants to declare war. If they do, declare the
			// war for them, clear out the player, and call this method again.
			if (info.requiresWarDeclarationOnPlayer != null) {
				GotoInfo stashed = info;
				this.MaybeDeclareWar(stashed.requiresWarDeclarationOnPlayer, () => {
					stashed.requiresWarDeclarationOnPlayer = null;
					this.ResolveMovement(stashed, attacker, defenderId);
					this.SetGotoMode(false);
				});
			} else if (defenderId != null) {
				new ActionToEngineMsg(async () => {
					if (EngineStorage.gameData.GetUnit(attacker.id) == attacker && attacker.owner == controller)
						await attacker.AttackSelected(info.destinationTile, defenderId);
				}).send();
			} else {
				new MsgSetUnitPath(CurrentlySelectedUnit.id, info.path).send();
			}
		});
	}

	private void MaybeDeclareWar(Player player, Action callback) {
		new MsgWarDeclarationConfirmation(controller.id, player.id, callback).send();
	}

	private Tile lastTile = null;
	private GotoInfo GetGotoInfo(Vector2 mousePos) {
		GotoInfo result = new();

		// We're in "goto" mode and moved the mouse over a tile.
		//
		// Figure out which tile it was.
		EngineStorage.ReadGameData((GameData gameData) => {
			Tile tile = mapView.tileOnScreenAt(gameData.map, mousePos);
			result = GetGotoInfo(tile);
		});

		return result;
	}

	private GotoInfo GetGotoInfo(Tile tile) {
		GotoInfo result = new();

		EngineStorage.ReadGameData((GameData gameData) => {
			if (tile == this.lastTile && this.gotoInfo != null) {
				result = this.gotoInfo;
				return;
			}
			this.lastTile = result.destinationTile = tile;

			// Figure out what unit is in goto mode. If the tile we're hovering over is
			// different than the tile the unit is on, calculate the path to move there.
			MapUnit unit = tile == null ? null : gameData.GetUnit(CurrentlySelectedUnit.id);

			// Units like the Bomber don't have a go-to action
			if (unit != null && !unit.GetAvailableActions().Contains(UnitAction.Goto)) {
				result = null;
			} else if (unit != null && unit.location != tile) {
				result.path = touchRange?.Matches(unit) == true ? touchRange.PathTo(tile) : null;
				result.path ??= PathingAlgorithmChooser.GetAlgorithm(unit).PathFrom(unit.location, tile, unit);
				result.moveCost =
					result.path.PathCost(unit.owner, unit.location, unit.MaxMovementPoints(), unit.movementPoints.remaining, unit);
				result.pathCoords = result.path.GetPathCoords();

				// If we couldn't path onto the tile, but the tile is next to us and
				// we could enter the tile if combat is allowed (or if we could
				// declare war with the move) mark the path.
				var distanceToTile = unit.location.DistanceTo(tile);
				var canEnterForcefully = unit.CanEnterForcefully(tile, out Intent intent);
				result.intent = intent;

				if (distanceToTile == 1 && canEnterForcefully) {
					Queue<Tile> pathQueue = new();
					pathQueue.Enqueue(tile);

					result.path = new TilePath(tile, pathQueue);
					result.moveCost = result.path.PathCost(unit.owner, unit.location, unit.MaxMovementPoints(),
						unit.movementPoints.remaining, unit);
					result.pathCoords = result.path.GetPathCoords();

					// If we couldn't enter this tile without a war declaration,
					// record which civ we need to declare war on.
					if (intent == Intent.WarDeclaration) {
						result.attackingMove = true;
						if (tile.cityAtTile != null) {
							result.requiresWarDeclarationOnPlayer = tile.cityAtTile.owner;
						} else if (unit.ForeignHolder(tile) is Player holder && unit.owner.IsAtPeaceWith(holder)) {
							result.requiresWarDeclarationOnPlayer = holder;
						} else {
							result.requiresWarDeclarationOnPlayer = tile.unitsOnTile[0].owner;
						}
					}
				}
			} else {
				// Hide the goto cursor, we don't have a valid move.
				result.moveCost = -1;
			}
		});

		return result;
	}

	private void ResolveMission(BombardInfo info, Tile tile) {
		if (info.IsBombing) {
			if (info.bombardingUnit.CanBombardTile(tile, out var target)) {
				info.bombardTarget = target;
				HandleBombardClick(info, tile);
			}
		} else if (tile != null && info.CanTarget(tile)) {
			HandleAirMissionClick(info, tile);
		}
	}

	private void HandleBombardClick(BombardInfo info, Tile tile) {
		if (info == null || tile == null) {
			return;
		}

		EngineStorage.ReadGameData((GameData gameData) => {
			var order = new MsgBombard(info.bombardingUnit, tile, info.bombardTarget);
			if (info.RequiresWarDeclaration(tile, out var player))
				MaybeDeclareWar(player, () => order.send());
			else
				order.send();
		});
	}

	private void HandleAirMissionClick(BombardInfo info, Tile tile) {
		UnitAction mission = info.mission;
		var order = new MsgAirMission(info.bombardingUnit, tile, mission);

		// Precision bombing a city of a civ we are at peace with is an act of war.
		if (mission == UnitAction.PrecisionBombing && tile.cityAtTile?.owner is Player target
			&& info.bombardingUnit.owner.IsAtPeaceWith(target)) {
			MaybeDeclareWar(target, order.send);
		} else {
			order.send();
		}
	}

	/**
	 * User quit.  We *may* want to do some things here like make a back-up save, or call the server and let it know we're bailing (esp. in MP).
	 **/
	private void OnQuitTheGame() {
		log.Information("Goodbye!");
		GetTree().Quit();
	}

	public void ShowCityScreenForCity(GameData gameData, City city) {
		city.RecalculateCitizenMoods(gameData);
		EmitSignal(SignalName.ShowCityScreen, new ParameterWrapper<City>(city));
	}

	public void OnDiplomacySelected(ParameterWrapper<ID> opponentPlayer) {
		diplomacy.ShowTalkScreenForPlayer(controller.id, opponentPlayer.Value);
	}

	public void ShowInteractivePopUp(ParameterWrapper<InteractablePopUp> interactablePopUp) {
		interactablePopUpController.OnShowInteractablePopUp(interactablePopUp);
	}
}
