using Godot;
using System;
using Serilog;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using C7.Map;
using C7.Textures;
using C7Engine;
using C7Engine.AI;
using static Localization;


// Handles the city screen, where citizens can be assigned and other details of
// the city can bee seen.
[Tool]
public partial class CityScreen : Control {
	private ILogger log = LogManager.ForContext<CityScreen>();
	public TileAssignmentLayer tileAssignmentLayer;
	public MapView mapView;
	private readonly CityGesture gesture = new();
	private List<TextureButton> popHeads = new();
	private List<TextureRect> popHeadEffects = new();

	private const int POP_HEAD_OFFSET_Y = 433;
	private const string LUXURIES = "luxuries";
	private const string TAXES = "taxes";
	private const string RESEARCH = "research";
	private const string CORRUPTION = "corruption";
	private const string CONSTRUCTION = "construction";

	[Export] private TextureRect background;
	[Export] private VBoxContainer existingBuildings;
	[Export] private Label culturePerTurn;
	[Export] private Label totalCulture;
	[Export] private Label cityName;

	[Export] private TextureButton productionButton;
	[Export] private TextureButton close;
	[Export] private TextureButton previousCity;
	[Export] private TextureButton nextCity;

	[Export] private ProductionMenu productionMenu;

	[Export] private HBoxContainer strategicResources;
	[Export] private VBoxContainer luxuriesContainer;

	[Export] Label productionLabel;
	[Export] Label completeInLabel;
	[Export] Label growthInLabel;
	[Export] Label foodLabel;
	[Export] Label granaryLabel;
	[Export] GridContainer shieldsInBoxContainer;
	[Export] GridContainer foodInBoxContainer;
	[Export] GridContainer foodInGranaryContainer;

	[Export] Control shieldRowContainer;
	[Export] Control foodRowContainer;

	private Label treasury;
	private Label government;
	private Label population;
	private Label date;
	private Label income;
	private Control commerceRows;
	private HBoxContainer garrison;
	private Button garrisonButton;
	private TouchUnitMenu garrisonMenu;
	private RightClickMenu cityMenu;
	private Button jumpButton;
	private Control pollutionRow;
	private Label cityStatus;
	private BaseButton draftButton;
	private Button hurryButton;
	private Texture2D pollutionTexture;

	private ImageTexture shieldTexture;
	private ImageTexture emptyShieldTexture;
	private ImageTexture corruptShieldTexture;
	private ImageTexture foodTexture;
	private ImageTexture emptyFoodTexture;
	private ImageTexture noFoodTexture;
	private ImageTexture eatenFoodTexture;

	private ImageTexture smileyFaceTexture;
	private ImageTexture goodShieldTexture;
	private ImageTexture beakerTexture;
	private ImageTexture goodGoldTexture;
	private ImageTexture wastedGoldTexture;

	private Dictionary<string, ImageTexture> effectIcons = new();

	public City lastInspectedCity { get; private set; } // the last city a player zoomed in

	[Signal] public delegate void CityScreenEnteredEventHandler(ParameterWrapper<City> city);
	[Signal] public delegate void CityScreenExitedEventHandler(ParameterWrapper<City> city);

	// Called when the node enters the scene tree for the first time.
	public override void _Ready() {
		background.Texture = TextureLoader.Load("city_screen.background");

		// The close button.
		TextureLoader.SetButtonTextures(close, "city_screen.buttons.close");
		close.Pressed += Hide;

		TextureLoader.SetButtonTextures(previousCity, "city_screen.buttons.previous");
		previousCity.Pressed += SwitchToPreviousCity;

		TextureLoader.SetButtonTextures(nextCity, "city_screen.buttons.next");
		nextCity.Pressed += SwitchToNextCity;

		cityStatus = Detail(400, 31, 230, HorizontalAlignment.Center);
		treasury = Detail(411, 48, 101);
		government = Detail(524, 48, 101);
		population = Detail(411, 65, 110);
		date = Detail(524, 65, 108);
		income = Detail(288, 604, 470);
		commerceRows = new Control { Position = new(287, 619), Size = new(480, 92), MouseFilter = MouseFilterEnum.Ignore };
		background.AddChild(commerceRows);

		Detail(161, 715, 115).Text = Tr("Pollution");
		var units = new ScrollContainer {
			Position = new(287, 732), Size = new(479, 36), VerticalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		if (TouchUI.Enabled) {
			productionMenu.VisibilityChanged += FitPortraits;
			var view = new Button {
				Name = "CityView", Position = new(844, 18), Size = new(96, 48), Text = Tr("City view"),
				FocusMode = FocusModeEnum.None, ClipText = true
			};
			view.AddThemeFontSizeOverride("font_size", 14);
			view.Pressed += () => {
				// The production panel draws above the city (ZIndex 1), but
				// the panorama receives the taps. Never leave both on screen.
				CancelCityGesture();
				CloseProductionMenu();
				mapView.game.OpenCityView(lastInspectedCity);
			};
			background.AddChild(view);
			jumpButton = new Button {
				Name = "JumpToCity", Flat = true, FocusMode = FocusModeEnum.None, Size = new(230, 44),
				Position = cityName.Position, Text = "▾", Alignment = HorizontalAlignment.Right
			};
			jumpButton.AddThemeColorOverride("font_color", new Color("075fa1"));
			jumpButton.Pressed += OpenCityList;
			cityName.AddSibling(jumpButton);
			// Share the bottom strip with the portraits so the city artwork
			// and income rows stay in place even on a mini.
			garrisonButton = new Button {
				Name = "GarrisonButton", Position = new(288, 716), Size = new(118, 46),
				ClipText = true, FocusMode = FocusModeEnum.None, Flat = true
			};
			garrisonButton.AddThemeFontSizeOverride("font_size", 13);
			garrisonButton.AddThemeColorOverride("font_color", new Color("075fa1"));
			garrisonButton.AddThemeColorOverride("font_disabled_color", new Color("655234"));
			garrisonButton.Pressed += () => OpenGarrison(lastInspectedCity);
			background.AddChild(garrisonButton);
			units.Position = new(410, 715);
			units.Size = new(356, 50);
			var bar = units.GetHScrollBar();
			bar.AddThemeStyleboxOverride("scroll", new StyleBoxFlat { BgColor = new("c7bb9880") });
			foreach (string state in new[] { "grabber", "grabber_highlight", "grabber_pressed" }) {
				var handle = new StyleBoxFlat { BgColor = new("578469") };
				handle.SetContentMarginAll(2);
				bar.AddThemeStyleboxOverride(state, handle);
			}
		} else {
			Detail(288, 715, 140).Text = Tr("Garrison");
		}
		background.AddChild(units);
		garrison = new HBoxContainer();
		units.AddChild(garrison);

		// Civ3's pollution triangles: each is a 1% chance a turn of a polluted
		// square around the city.
		pollutionRow = new Control() {
			OffsetLeft = PollutionRowLeft,
			OffsetTop = PollutionRowTop,
			OffsetRight = PollutionRowLeft + PollutionRowWidth,
			OffsetBottom = PollutionRowTop + PollutionIconSize,
			MouseFilter = Control.MouseFilterEnum.Pass,
		};
		background.AddChild(pollutionRow);
		pollutionTexture = TextureLoader.Load("icons.pollution");

		// The standalone city artwork has no draft button sprite.
		if (C7Settings.UseStandaloneMode()) {
			draftButton = new Button { Text = "+", Size = new Vector2(19, 19) };
			draftButton.AddThemeFontSizeOverride("font_size", 12);
		} else {
			var classicDraft = new Civ3TextureButton();
			TextureLoader.SetButtonTextures(classicDraft, "city_screen.buttons.draft");
			draftButton = classicDraft;
		}
		draftButton.Position = new Vector2(843, 524);
		draftButton.Pressed += OnDraftPressed;
		background.AddChild(draftButton);

		hurryButton = new Button {
			Text = "»", TooltipText = Tr("Hurry Production"),
			Position = new Vector2(864, 508), Size = new Vector2(40, 42)
		};
		hurryButton.AddThemeFontSizeOverride("font_size", 23);
		hurryButton.Pressed += () => {
			var city = tileAssignmentLayer.city;
			if (!CanManageCity(city)) return;
			CloseProductionMenu();
			new MsgDisplayHurryProductionPopup(city, city.GetHurryProductionDetails()).send();
		};
		background.AddChild(hurryButton);

		TextureLoader.SetButtonTextures(productionButton, "city_screen.buttons.production");
		productionButton.TooltipText = Tr("Production queue and governor");
		productionButton.Pressed += () => {
			if (!CloseProductionMenu()) ShowProductionMenu();
		};

		shieldTexture = TextureLoader.Load("icons.good_shield");
		emptyShieldTexture = TextureLoader.Load("icons.empty_shield");
		corruptShieldTexture = TextureLoader.Load("icons.wasted_shield");
		foodTexture = TextureLoader.Load("icons.full_food");
		emptyFoodTexture = TextureLoader.Load("icons.empty_food");
		noFoodTexture = TextureLoader.Load("icons.no_food");
		eatenFoodTexture = TextureLoader.Load("icons.eaten_food");
		// effects
		smileyFaceTexture = TextureLoader.Load("icons.effect_smiley_face");
		goodGoldTexture = TextureLoader.Load("icons.effect_good_gold");
		beakerTexture = TextureLoader.Load("icons.effect_beaker");
		wastedGoldTexture = TextureLoader.Load("icons.effect_wasted_gold");
		goodShieldTexture = TextureLoader.Load("icons.effect_shield");

		effectIcons = new() {
			{LUXURIES,  smileyFaceTexture},
			{TAXES,  goodGoldTexture},
			{RESEARCH,  beakerTexture},
			{CORRUPTION,  wastedGoldTexture},
			{CONSTRUCTION,  goodShieldTexture}
		};

		RenderShieldBox(shieldCost: 30, shieldsInBox: 15);
		RenderShieldRow(goodShields: 10, corruptShields: 3);
		RenderFoodBox(foodNeededToGrow: 20, foodStored: 10, foodLostPerTurn: 2, hasGranary: true);
		RenderFoodRow(foodEatenPerTurn: 3, foodSurplus: 1);

		Hidden += OnExit;
	}

	public override void _Notification(int what) {
		if (what == NotificationWMWindowFocusOut || what == NotificationApplicationPaused || what == NotificationApplicationFocusOut)
			CancelCityGesture();
	}

	private bool InCityMap(Vector2 point) {
		Vector2 local = background.MakeCanvasPositionLocal(point);
		// The original 1024 x 768 artwork leaves this band open for the map.
		return local.X >= 0 && local.X < background.Size.X && local.Y >= 94 && local.Y < 508
			&& !(productionMenu.Visible && productionMenu.GetGlobalRect().HasPoint(point))
			&& !(portraitStrip?.Visible == true && portraitStrip.GetGlobalRect().HasPoint(point))
			&& !(pickerBar?.Visible == true && pickerBar.GetGlobalRect().HasPoint(point))
			&& !popHeads.Any(head => head.GetGlobalRect().HasPoint(point));
	}

	public override void _Input(InputEvent input) {
		if (!TouchUI.Enabled || !IsVisibleInTree() || garrisonMenu != null || cityMenu != null || input is not (InputEventScreenTouch or InputEventScreenDrag)) return;
		if (mapView.game.HasOtherModal()) {
			CancelCityGesture();
			productionMenu.CancelDrag();
			return;
		}
		if (gesture.Finger < 0 && productionMenu.Visible && productionMenu.HandleOrderTouch(input)) {
			GetViewport().SetInputAsHandled();
			return;
		}
		if (input is InputEventScreenDrag drag) {
			if (drag.Index != gesture.Finger) return;
			gesture.Move(new(drag.Position.X, drag.Position.Y));
			if (transferHint?.Visible == true)
				PreviewResident(InCityMap(drag.Position) ? mapView.tileOnScreenAt(EngineStorage.gameData.map, drag.Position) : null);
		} else if (input is InputEventScreenTouch touch) {
			Vector2 p = touch.Position;
			if (touch.Pressed) {
				if (gesture.Finger >= 0) {
					CancelCityGesture();
				} else {
					if (!InCityMap(p)) return;
					gesture.Begin(touch.Index, new(p.X, p.Y));
					if (picking == null) BeginResidentHold(p);
				}
			} else {
				if (gesture.Finger != touch.Index) return;
				if (touch.Canceled || !InCityMap(p)) CancelCityGesture();
				var assignment = resident;
				EndResidentHold();
				switch (gesture.End(new(p.X, p.Y))) {
					case CityGesture.Command.Transfer when assignment != null && !productionMenu.Visible:
						EngineStorage.ReadGameData(data => {
							if (lastInspectedCity == assignment.City && assignment.Move(data, mapView.game.controller, mapView.tileOnScreenAt(data.map, p)))
								RefreshCity(data, assignment.City);
						});
						break;
					case CityGesture.Command.Tap:
						HandleMapTap(new(gesture.Start.X, gesture.Start.Y));
						break;
					case CityGesture.Command.Next when picking == null && !productionMenu.Visible: SwitchToNextCity(); break;
					case CityGesture.Command.Previous when picking == null && !productionMenu.Visible: SwitchToPreviousCity(); break;
				}
			}
		}
		GetViewport().SetInputAsHandled();
	}

	public override void _UnhandledInput(InputEvent input) {
		if (!Visible || input is not InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse) return;
		if (TouchUI.Enabled && mapView.game.HasOtherModal()) return;
		GetViewport().SetInputAsHandled();
		if (!mouse.Pressed || (TouchUI.Enabled && mouse.Device == InputEvent.DeviceIdEmulation)) return;
		HandleMapTap(mouse.Position);
	}

	private void HandleMapTap(Vector2 point) {
		if (CloseProductionMenu()) return;
		EngineStorage.ReadGameData(game => {
			City city = tileAssignmentLayer.city;
			Tile tile = mapView.tileOnScreenAt(game.map, point);
			if (picking != null) PreviewPickedTile(tile);
			else if (city.TryAssignCitizen(game, mapView.game.controller, tile)) RefreshCity(game, city);
		});
	}

	internal void RefreshCity(GameData game, City city) {
		if (lastInspectedCity != city || !Visible) return;
		mapView.InvalidateCity();
		RenderCityStatus(game, city);
		city.RecalculateCitizenMoods(game);
		RenderPopHeads(city);
		RenderFoodDetails(city);
		RenderCommerceDetails(city);
		RenderProductionDetails(game, city);
		RenderCulture(city);
	}

	private void OnShowCityScreen(ParameterWrapper<City> city) {
		EngineStorage.ReadGameData((GameData gameData) => {
			OnShowCityScreenLocked(gameData, city);
		});
	}

	private void OnShowCityScreenLocked(GameData gameData, ParameterWrapper<City> city) {
		CancelCityGesture();
		garrisonMenu?.CloseAndDelete();
		cityMenu?.CloseAndDelete();
		garrison.GetParent<ScrollContainer>().ScrollHorizontal = 0;
		this.Show();
		lastInspectedCity = city.Value;
		productionButton.Disabled = city.Value.owner != mapView.game.controller;
		if (productionButton.Disabled) productionMenu.Hide();
		mapView.centerCameraOnTile(city.Value.location.neighbors[TileDirection.SOUTH], MapView.CameraPosition.Absolute);
		tileAssignmentLayer.city = city.Value;
		cityName.Text = city.Value.name;
		if (jumpButton != null)
			jumpButton.Visible = city.Value.owner == mapView.game.controller && city.Value.owner.cities.Count > 1;
		RenderPopHeads(city.Value);
		RenderCulture(city.Value);
		RenderFoodDetails(city.Value);
		RenderCommerceDetails(city.Value);
		RenderProductionDetails(gameData, city.Value);
		RenderExistingBuildings(city.Value);
		RenderStrategicResources(gameData, city.Value);
		RenderLuxuries(gameData, city.Value);
		EmitSignal(SignalName.CityScreenEntered, new ParameterWrapper<City>(lastInspectedCity));
	}

	internal Action ReturnToReport { get; set; }

	private void OnExit() {
		CancelCityGesture();
		garrisonMenu?.CloseAndDelete();
		cityMenu?.CloseAndDelete();
		productionMenu.Hide();
		tileAssignmentLayer.city = null;
		mapView.centerCameraOnTile(lastInspectedCity.location.neighbors[TileDirection.SOUTH]);
		EmitSignal(SignalName.CityScreenExited, new ParameterWrapper<City>(lastInspectedCity));
		var restore = ReturnToReport;
		ReturnToReport = null;
		restore?.Invoke();
	}

	private void RenderStrategicResources(GameData gameData, City city) {
		Dictionary<C7GameData.Resource, int> resourceCounter = city.GetStrategicResources(gameData);

		foreach (var child in strategicResources.GetChildren()) {
			strategicResources.RemoveChild(child);
			child.QueueFree();
		}

		foreach ((C7GameData.Resource resource, int count) in resourceCounter) {
			VBoxContainer resourceContainer = new();
			resourceContainer.AddThemeConstantOverride("separation", 0);

			var texture = (ImageTexture)TextureLoader.Load("resources.large", resource, useCache: true).Duplicate();
			texture.SetSizeOverride(new(45, 45));

			TextureRect resourceRect = new() {
				Texture = texture,
				TooltipText = Localization.TrName(resource.Name),
			};

			Label resourceLabel = new() {
				Text = count.ToString(),
				HorizontalAlignment = HorizontalAlignment.Center
			};

			resourceContainer.AddChild(resourceRect);
			resourceContainer.AddChild(resourceLabel);

			strategicResources.AddChild(resourceContainer);
		}
	}

	private void RenderLuxuries(GameData gameData, City city) {
		Dictionary<C7GameData.Resource, int> resourceCounter = city.GetLuxuries(gameData);

		foreach (var child in luxuriesContainer.GetChildren()) {
			luxuriesContainer.RemoveChild(child);
			child.QueueFree();
		}

		foreach ((C7GameData.Resource resource, int count) in resourceCounter) {
			HBoxContainer resourceContainer = new();

			Label resourceCount = new() {
				Text = "(" + count.ToString() + ")"
			};

			var texture = TextureLoader.Load("resources.small", resource, useCache: true);

			TextureRect resourceRect = new() {
				Texture = texture,
				TooltipText = Localization.TrName(resource.Name),
			};

			resourceContainer.AddChild(resourceCount);
			resourceContainer.AddChild(resourceRect);

			luxuriesContainer.AddChild(resourceContainer);
		}
	}

	private void RenderExistingBuildings(City city) {
		foreach (var node in existingBuildings.GetChildren()) {
			existingBuildings.RemoveChild(node);
			node.QueueFree();
		}

		foreach ((Building building, int commerce, int culture) in city.GetPerBuildingYields()) {
			existingBuildings.AddChild(BuildBuildingRow(city, building, commerce, culture));
		}
	}

	private HBoxContainer BuildBuildingRow(City city, Building building, int commerce, int culture) {
		HBoxContainer row = new();
		row.AddThemeConstantOverride("separation", 4);
		if (city.owner == mapView.game.controller) OfferSale(row, city, building);

		TextureRect buildingIcon = new() {
			Texture = TextureLoader.Load("building_icons.small", building, useCache: true),
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
			CustomMinimumSize = new Vector2(32, 32),
		};
		row.AddChild(buildingIcon);

		VBoxContainer details = new();
		details.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		details.AddThemeConstantOverride("separation", 0);

		Label nameLabel = new() {
			Text = TrName(building.name),
		};
		nameLabel.AddThemeFontSizeOverride("font_size", 10);
		details.AddChild(nameLabel);

		if (commerce != 0 || culture != 0) {
			HBoxContainer yieldRow = new();
			yieldRow.SizeFlagsHorizontal = SizeFlags.ExpandFill;

			if (commerce != 0) {
				string textureKey = commerce > 0 ? "icons.good_gold" : "icons.wasted_gold";
				yieldRow.AddChild(BuildOverlappingIconGroup(textureKey, Math.Abs(commerce), TrFormat("{0} gold/turn", commerce)));
			}

			Control spacer = new() {
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
			};
			yieldRow.AddChild(spacer);

			if (culture != 0) {
				yieldRow.AddChild(BuildOverlappingIconGroup("icons.music_note", Math.Abs(culture), TrFormat("{0} culture/turn", culture)));
			}

			details.AddChild(yieldRow);
		}

		row.AddChild(details);
		return row;
	}

	// As in Civ3, a right click on a building offers to sell it; on a touch
	// screen a tap does. Ours: saying why a building can't be sold.
	private void OfferSale(HBoxContainer row, City city, Building building) {
		row.TooltipText = TrFormat("Right-click to sell {0}", TrName(building.name));
		row.MouseFilter = MouseFilterEnum.Pass;
		if (TouchUI.Enabled) row.CustomMinimumSize = new Vector2(0, 46);
		var tap = new ListTap();
		row.GuiInput += input => {
			if (input is InputEventMouseMotion drag) tap.Move(drag.GlobalPosition.X, drag.GlobalPosition.Y);
			if (input is not InputEventMouseButton click) return;
			bool sell;
			if (click.ButtonIndex == MouseButton.Right) {
				sell = click.Pressed;
			} else if (!TouchUI.Enabled || click.ButtonIndex != MouseButton.Left) {
				return;
			} else if (click.Pressed) {
				tap.Begin(click.GlobalPosition.X, click.GlobalPosition.Y, Time.GetTicksMsec());
				return;
			} else {
				sell = tap.End(click.GlobalPosition.X, click.GlobalPosition.Y, Time.GetTicksMsec(), click.Canceled) != ListTap.Command.None;
			}
			if (!sell || !CanManageCity(city)) return;
			CancelCityGesture();
			mapView.game.OfferBuildingSale(city, building, () => EngineStorage.ReadGameData(game => {
				if (lastInspectedCity != city || !Visible) return;
				RenderExistingBuildings(city);
				RenderCityStatus(game, city);
				RefreshCity(game, city);
			}));
		};
	}

	private HBoxContainer BuildOverlappingIconGroup(string textureKey, int count, string tooltip) {
		HBoxContainer group = new();
		group.AddThemeConstantOverride("separation", count > 1 ? -8 : 0);

		ImageTexture texture = TextureLoader.Load(textureKey);
		for (int i = 0; i < count; ++i) {
			TextureRect icon = new() {
				Texture = texture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
				CustomMinimumSize = new Vector2(20, 20),
				TooltipText = tooltip,
				MouseFilter = MouseFilterEnum.Pass,
			};
			group.AddChild(icon);
		}

		return group;
	}

	private Label Detail(int x, int y, int width, HorizontalAlignment alignment = HorizontalAlignment.Left) {
		var label = new Label {
			Position = new(x, y), Size = new(width, 17), ClipText = true,
			HorizontalAlignment = alignment, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		label.AddThemeFontSizeOverride("font_size", 12);
		label.AddThemeColorOverride("font_color", Colors.Black);
		background.AddChild(label);
		return label;
	}

	private void RenderCityStatus(GameData game, City city) {
		string founded = city.foundedTurn is int turn ? TrFormat("Founded in {0}", game.timeOptions.GetDisplayTime(turn)) : "";
		cityStatus.Text = city.isInCivilDisorder ? Tr("Civil Disorder!")
			: city.celebratingWeLoveTheKingDay ? Tr("We Love the King Day") : founded;
		cityStatus.TooltipText = founded;
		government.Text = TrName(city.owner.government.name);
		treasury.Text = city.owner == mapView.game.controller ? TrFormat("{0} gold", city.owner.gold) : "";
		long size = city.residents.Count;
		population.Text = TrFormat("Pop. {0}", (size * (size + 1) * 5000).ToString("N0"));
		date.Text = game.timeOptions.GetDisplayTime(game.turn);
	}

	private IEnumerable<MapUnit> GarrisonUnits(City city) =>
		city.location.UnitsVisibleTo(mapView.game.controller).Where(u => u.owner == city.owner && !u.IsLoaded() && u.hitPointsRemaining > 0);

	private bool CanManageCity(City city) {
		var game = mapView.game;
		return city != null && IsVisibleInTree() && city == tileAssignmentLayer.city && city.owner == game.controller
			&& city.location.cityAtTile == city && game.CurrentState == Game.GameState.PlayerTurn && !game.HasOtherModal();
	}

	private void OpenGarrison(City city, MapUnit unit = null) {
		if (garrisonMenu != null || !CanManageCity(city)) return;
		var units = GarrisonUnits(city).ToList();
		if (units.Count == 0 || (unit != null && !units.Contains(unit))) return;
		if (unit != null && unit.CanBeActive() && !unit.IsOnSentry) {
			ReturnToReport = null;
			Hide();
			mapView.game.SelectUnit(unit);
			mapView.OnCenterCameraOnUnit();
			return;
		}

		// Looking at a busy or exhausted unit never wakes it. Keep the city
		// behind the menu until the player explicitly commits an order.
		CancelCityGesture();
		CloseProductionMenu();
		garrisonMenu = new TouchUnitMenu(mapView.game, city.location, unit == null ? units : [unit], () => {
			if (!CanManageCity(city)) return false;
			ReturnToReport = null;
			Hide();
			mapView.centerCameraOnTile(city.location);
			return true;
		});
		garrisonMenu.TreeExiting += () => garrisonMenu = null;
		garrisonMenu.Open(garrisonButton.GlobalPosition);
	}

	private void RenderGarrison(City city) {
		foreach (Node child in garrison.GetChildren()) {
			garrison.RemoveChild(child);
			child.QueueFree();
		}
		var viewer = mapView.game.controller;
		var indicators = TextureLoader.Load("ui.unit_control.movement_indicators");
		foreach (var unit in GarrisonUnits(city)) {
			var icon = new TextureRect {
				Texture = RightClickChooseProductionMenu.GetProducibleIcon(unit.unitType, unit.owner),
				CustomMinimumSize = new(32, 32), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, TooltipText = TrName(unit.unitType.name)
			};
			if (unit.owner == viewer) {
				icon.AddChild(new TextureRect {
					Texture = new AtlasTexture { Atlas = indicators, Region = UnitLayer.MovementIndicatorRegion(unit) },
					MouseFilter = MouseFilterEnum.Ignore
				});
			}
			if (unit.IsCombatUnit()) icon.TooltipText += $"  {unit.CombatHitPoints()}/{unit.CombatMaxHitPoints()}";
			if (garrisonButton == null || viewer != city.owner) {
				garrison.AddChild(icon);
				continue;
			}

			var portrait = new Button {
				CustomMinimumSize = new(46, 44), Flat = true, FocusMode = FocusModeEnum.None,
				TooltipText = icon.TooltipText, MouseFilter = MouseFilterEnum.Pass
			};
			portrait.Pressed += () => OpenGarrison(city, unit);
			icon.MouseFilter = MouseFilterEnum.Ignore;
			icon.Position = new(7, 4);
			portrait.AddChild(icon);
			if (unit.IsCombatUnit()) {
				int max = unit.CombatMaxHitPoints();
				float hp = Mathf.Clamp((float)unit.CombatHitPoints() / Math.Max(1, max), 0, 1);
				var track = new ColorRect {
					Position = new(6, 37), Size = new(34, 5), Color = new("493c23"), MouseFilter = MouseFilterEnum.Ignore
				};
				track.AddChild(new ColorRect {
					Position = Vector2.One, Size = new(Mathf.Round(32 * hp), 3),
					Color = UnitLayer.GetHpColor(hp, max), MouseFilter = MouseFilterEnum.Ignore
				});
				portrait.AddChild(track);
			}
			garrison.AddChild(portrait);
		}
		if (garrisonButton != null) {
			int count = garrison.GetChildCount();
			garrisonButton.Text = Tr("Garrison") + $" ({count})";
			garrisonButton.Disabled = viewer != city.owner || count == 0;
		}
	}

	private void RenderFoodDetails(City city) {
		string growthStr;
		int foodLostPerTurn = 0;
		int foodSurplus = Math.Max(0, city.FoodSurplus());
		int turnsUntilGrowth = city.TurnsUntilGrowth();
		if (turnsUntilGrowth == int.MaxValue) {
			growthStr = city.isInCivilDisorder || city.CanGrowPopulationBy(1, EngineStorage.gameData) ? Tr("Not growing.")
				: city.residents.Count <= city.owner.rules.MaximumLevel1CitySize ? Tr("Needs aqueduct.") : Tr("Needs hospital.");
		} else if (turnsUntilGrowth == int.MinValue) {
			growthStr = Tr("Starving!");
			foodLostPerTurn = Math.Abs(city.FoodSurplus());
		} else {
			growthStr = TrPlural("Growth in {0} turn.", "Growth in {0} turns.", turnsUntilGrowth);
		}
		growthInLabel.Text = growthStr;
		foodLabel.Text = TrFormat("Food: {0}", TrFormat("{0}/turn", city.CurrentFoodYield()));

		RenderFoodBox(city.FoodNeededToGrow(), city.foodStored, foodLostPerTurn, hasGranary: city.HasGranary());
		RenderFoodRow(city.isInCivilDisorder ? city.CurrentFoodYield() : city.FoodConsumedPerTurn(), foodSurplus);
	}

	private void RenderFoodRow(int foodEatenPerTurn, int foodSurplus) {
		foreach (Node child in foodRowContainer.GetChildren()) {
			foodRowContainer.RemoveChild(child);
			child.QueueFree();
		}

		int width = (int)foodRowContainer.Size.X;
		int iconWidth = eatenFoodTexture.GetWidth();
		int spacerWidth = foodSurplus > 0 ? 100 : 0;
		int spacePerIcon = (width - spacerWidth) / Math.Max(1, foodEatenPerTurn + foodSurplus);

		int xOffset = 0;
		for (int i = 0; i < foodEatenPerTurn; ++i) {
			TextureRect icon = new() { Texture = eatenFoodTexture };
			foodRowContainer.AddChild(icon);
			icon.SetPosition(new Vector2(xOffset, 0));
			xOffset += Math.Min(spacePerIcon, iconWidth + 10);
		}

		xOffset = width - iconWidth;
		for (int i = 0; i < foodSurplus; ++i) {
			TextureRect icon = new() { Texture = foodTexture };
			foodRowContainer.AddChild(icon);
			icon.SetPosition(new Vector2(xOffset, 0));
			xOffset -= Math.Min(spacePerIcon, iconWidth + 10);
		}
	}

	private void RenderFoodBox(int foodNeededToGrow, int foodStored, int foodLostPerTurn, bool hasGranary) {
		if (hasGranary && foodStored >= foodNeededToGrow / 2) {
			RenderFoodBoxWithGranary(foodNeededToGrow, foodStored, foodLostPerTurn);
		} else {
			RenderFoodBoxNoGranary(foodNeededToGrow, foodStored, foodLostPerTurn);
		}
	}

	private void RenderFoodBoxNoGranary(int foodNeededToGrow, int foodStored, int foodLostPerTurn) {
		foreach (Node child in foodInBoxContainer.GetChildren()) {
			foodInBoxContainer.RemoveChild(child);
			child.QueueFree();
		}
		foreach (Node child in foodInGranaryContainer.GetChildren()) {
			foodInGranaryContainer.RemoveChild(child);
			child.QueueFree();
		}
		granaryLabel.Visible = false;
		foodInGranaryContainer.Visible = false;

		int width = 120;
		int height = 180;

		// Hardcode the common 20/40/60 sizes, but support custom rules as well.
		if (foodNeededToGrow == 20) {
			foodInBoxContainer.Columns = 2;
		} else if (foodNeededToGrow == 40) {
			foodInBoxContainer.Columns = 4;
		} else if (foodNeededToGrow == 60) {
			foodInBoxContainer.Columns = 6;
		} else {
			foodInBoxContainer.Columns = (int)Math.Ceiling(Math.Sqrt(foodNeededToGrow));
		}

		int itemsPerColumn = (int)Math.Ceiling((float)foodNeededToGrow / foodInBoxContainer.Columns);
		int iconSize = Math.Min(height / itemsPerColumn, width / foodInBoxContainer.Columns);

		int nonEmptySquares = 0;
		for (int i = 0; i < Math.Min(foodNeededToGrow, foodStored) - foodLostPerTurn; ++i) {
			foodInBoxContainer.AddChild(new TextureRect() {
				Texture = foodTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new Vector2(iconSize, iconSize),
			});
			++nonEmptySquares;
		}
		for (int i = 0; i < foodLostPerTurn; ++i) {
			foodInBoxContainer.AddChild(new TextureRect() {
				Texture = noFoodTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new Vector2(iconSize, iconSize),
			});
			++nonEmptySquares;
		}
		for (int i = 0; i < foodNeededToGrow - nonEmptySquares; ++i) {
			foodInBoxContainer.AddChild(new TextureRect() {
				Texture = emptyFoodTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new Vector2(iconSize, iconSize)
			});
		}
	}

	private void RenderFoodBoxWithGranary(int foodNeededToGrow, int foodStored, int foodLostPerTurn) {
		foreach (Node child in foodInBoxContainer.GetChildren()) {
			foodInBoxContainer.RemoveChild(child);
			child.QueueFree();
		}
		foreach (Node child in foodInGranaryContainer.GetChildren()) {
			foodInGranaryContainer.RemoveChild(child);
			child.QueueFree();
		}
		granaryLabel.Visible = true;
		foodInGranaryContainer.Visible = true;

		int width = 120;
		int height = 80;

		// Hardcode the common 20/40/60 sizes, but support custom rules as well.
		if (foodNeededToGrow == 20) {
			foodInBoxContainer.Columns = 2;
		} else if (foodNeededToGrow == 40) {
			foodInBoxContainer.Columns = 4;
		} else if (foodNeededToGrow == 60) {
			foodInBoxContainer.Columns = 6;
		} else {
			foodInBoxContainer.Columns = (int)Math.Ceiling(Math.Sqrt(foodNeededToGrow));
		}
		foodInGranaryContainer.Columns = foodInBoxContainer.Columns;

		int itemsPerColumn = (int)Math.Ceiling((float)foodNeededToGrow / foodInBoxContainer.Columns) / 2;
		int iconSize = Math.Min(height / itemsPerColumn, width / foodInBoxContainer.Columns);

		// Start by filling the granary.
		int foodInGranary = foodNeededToGrow / 2;
		if (foodInGranary > foodStored) { throw new Exception($"not enough food {foodInGranary} {foodStored}"); }

		int foodLostInGranaryPerTurn = Math.Max(0, foodLostPerTurn - (foodStored - foodInGranary));

		for (int i = 0; i < foodInGranary - foodLostInGranaryPerTurn; ++i) {
			foodInGranaryContainer.AddChild(new TextureRect() {
				Texture = foodTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new Vector2(iconSize, iconSize),
			});
		}
		for (int i = 0; i < foodLostInGranaryPerTurn; ++i) {
			foodInGranaryContainer.AddChild(new TextureRect() {
				Texture = noFoodTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new Vector2(iconSize, iconSize),
			});
		}

		// Now fill the rest of the box.
		foodStored -= foodInGranary;
		foodLostPerTurn -= foodLostInGranaryPerTurn;

		for (int i = 0; i < foodStored - foodLostPerTurn; ++i) {
			foodInBoxContainer.AddChild(new TextureRect() {
				Texture = foodTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new Vector2(iconSize, iconSize),
			});
		}
		for (int i = 0; i < foodLostPerTurn; ++i) {
			foodInBoxContainer.AddChild(new TextureRect() {
				Texture = noFoodTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new Vector2(iconSize, iconSize),
			});
		}

		for (int i = 0; i < foodNeededToGrow / 2 - foodStored; ++i) {
			foodInBoxContainer.AddChild(new TextureRect() {
				Texture = emptyFoodTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new Vector2(iconSize, iconSize)
			});
		}
	}

	private void RenderCommerceDetails(City city) {
		foreach (Node child in commerceRows.GetChildren()) {
			commerceRows.RemoveChild(child);
			child.QueueFree();
		}
		CommerceBreakdown value = city.CurrentCommerceYield();
		// On iPad the header totals the visible rows. Losses are listed separately.
		int total = value.taxes + value.wealth + value.beakers + value.happiness;
		if (!TouchUI.Enabled) total += value.corrupted;
		income.Text = Tr("Income") + "   " + TrFormat("{0}/turn", total);
		if (value.corrupted > 0) income.Text += "    " + TrFormat("Corruption: {0}", value.corrupted);
		var owner = city.owner;
		AddCommerceRow(0, "icons.treasury", value.taxes + value.wealth, owner.taxRate,
			TrFormat("{0} gold/turn to taxes", value.taxes + value.wealth));
		AddCommerceRow(32, "icons.beaker", value.beakers, owner.scienceRate,
			TouchUI.Enabled ? TrFormat("{0} beakers/turn", value.beakers)
				: TrFormat("{0} gold/turn to science  ({1} corrupt)", value.beakers, value.corrupted));
		AddCommerceRow(64, "icons.happy_face", value.happiness, owner.luxuryRate,
			TrFormat("{0} gold/turn to happiness", value.happiness));
	}

	private void AddCommerceRow(int y, string icon, int amount, int rate, string tooltip) {
		// Reserve room for three-digit yields and a 100% slider on the mini.
		int labelWidth = TouchUI.Enabled ? 86 : 50;
		int iconX = 480 - labelWidth - 27;
		var row = new Control { Position = new(0, y), Size = new(480, 30), TooltipText = tooltip };
		commerceRows.AddChild(row);
		row.AddChild(new TextureRect {
			Texture = TextureLoader.Load(icon), Position = new(iconX, 1), Size = new(27, 27),
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
			MouseFilter = MouseFilterEnum.Ignore
		});
		var label = new Label {
			Position = new(480 - labelWidth, 0), Size = new(labelWidth, 29), Text = $"{amount} ({rate * 10}%)",
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
		};
		label.AddThemeFontSizeOverride("font_size", TouchUI.Enabled ? 13 : 10);
		row.AddChild(label);
		// Overlap coins for large cities. The number remains exact even at the display limit.
		var coin = TextureLoader.Load("icons.good_gold");
		int count = Math.Min(amount, 180);
		int lastCoinX = iconX - 42;
		float spacing = Math.Min(30f, (lastCoinX - 6f) / Math.Max(1, count - 1));
		for (int i = count - 1; i >= 0; --i) {
			row.AddChild(new TextureRect {
				Texture = coin, Position = new(lastCoinX - Mathf.Round(i * spacing), 4), Size = new(21, 21),
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
				MouseFilter = MouseFilterEnum.Ignore
			});
		}
	}

	private const int PollutionRowLeft = 161;
	private const int PollutionRowTop = 737;
	private const int PollutionIconSize = 18;
	private const int PollutionRowWidth = 112;

	private void RenderPollution(GameData gameData, City city) {
		foreach (Node child in pollutionRow.GetChildren()) {
			pollutionRow.RemoveChild(child);
			child.QueueFree();
		}
		int points = CityPollution.Points(city, gameData.rules);
		pollutionRow.TooltipText = points == 0 ? ""
			: TrFormat("Pollution: {0}% chance a turn", CityPollution.Chance(city, gameData.rules));
		int width = (int)pollutionRow.Size.X;
		int step = points == 0 ? 0 : Math.Min(PollutionIconSize + 2, width / points);
		for (int i = 0; i < points; ++i) {
			TextureRect icon = new() {
				Texture = pollutionTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				Size = new Vector2(PollutionIconSize, PollutionIconSize),
				MouseFilter = Control.MouseFilterEnum.Pass,
			};
			pollutionRow.AddChild(icon);
			icon.SetPosition(new Vector2(i * step, 0));
		}
	}

	private void RenderDraftButton(GameData gameData, City city) {
		string whyNot = Draft.WhyNot(gameData, city);
		draftButton.Disabled = whyNot != null;
		draftButton.Modulate = whyNot == null ? Colors.White : new Color(1, 1, 1, 0.5f);
		draftButton.TooltipText = whyNot
			?? TrFormat("Draft a citizen into the army as a {0}. Costs one citizen and leaves one unhappy for {1} turns.",
				TrName(Draft.UnitFor(gameData, city).name), gameData.rules.TurnPenaltyForEachDraftedCitizen);
	}

	private void OnDraftPressed() {
		City city = tileAssignmentLayer.city;
		if (city == null) {
			return;
		}
		EngineStorage.ReadGameData((GameData gameData) => {
			Draft.DraftUnit(gameData, city);
			RenderPopHeads(city);
			RenderFoodDetails(city);
			RenderCommerceDetails(city);
			RenderProductionDetails(gameData, city);
		});
	}

	private void RenderProductionDetails(GameData gameData, City city) {
		RenderCityStatus(gameData, city);
		RenderGarrison(city);
		RenderPollution(gameData, city);
		RenderDraftButton(gameData, city);
		hurryButton.Visible = city.owner == mapView.game.controller;
		CorruptableValue shields = city.CurrentProductionYield();
		RenderShieldBox(city.owner.ShieldCost(city.itemBeingProduced), city.shieldsStored);
		RenderShieldRow(shields.useful, shields.corrupt);
		productionLabel.Text = TouchUI.Enabled && shields.corrupt > 0
			? TrFormat("Production {0}/turn    Waste {1}", shields.useful, shields.corrupt)
			: TrFormat("PRODUCTION: {0} per turn", shields.useful + shields.corrupt);
		completeInLabel.Text = city.TurnsUntilProductionFinished() == int.MaxValue
			? "--"
			: TrPlural("Complete in {0} turn", "Complete in {0} turns", city.TurnsUntilProductionFinished());

		foreach (Node child in productionButton.GetChildren()) {
			child.QueueFree();
		}

		int marginTop = 35;

		if (city.itemBeingProduced is UnitPrototype proto) {
			var unit = proto.GetInstance(ID.None(proto.name), proto, city.owner);
			AnimationManager animationManager = mapView.game.animationController.civ3AnimData.forUnit(unit, MapUnit.AnimatedAction.DEFAULT).animationManager;
			ShaderMaterial material = PlayerTextureUtil.GetShaderMaterialForUnit(city.owner.GetPlayerColor());
			(ImageTexture baseImage, ImageTexture imageTint) = animationManager.GetAnimationFrameAndTintTextures(unit);

			// Add the base sprite.
			Sprite2D baseImageSprite = new();
			baseImageSprite.Texture = baseImage;
			baseImageSprite.Position = new Vector2(productionButton.TextureNormal.GetWidth() / 2.0f, marginTop);
			productionButton.AddChild(baseImageSprite);

			// Add the tint sprite, hooking up the shader.
			Sprite2D imageTintSprite = new Sprite2D();
			imageTintSprite.Texture = imageTint;
			imageTintSprite.Material = material;
			imageTintSprite.Position = baseImageSprite.Position;
			productionButton.AddChild(imageTintSprite);
		} else if (city.itemBeingProduced is Building b) {
			Sprite2D icon = new();
			icon.Texture = TextureLoader.Load("building_icons.large", b, useCache: true);
			icon.Position = new Vector2(productionButton.TextureNormal.GetWidth() / 2.0f, marginTop);
			productionButton.AddChild(icon);
		} else if (city.itemBeingProduced is Inflow inflow) {
			Sprite2D icon = new();
			icon.Texture = TextureLoader.Load("building_icons.large", inflow, useCache: true);
			icon.Position = new Vector2(productionButton.TextureNormal.GetWidth() / 2.0f, marginTop);
			productionButton.AddChild(icon);
		}

		Label productionButtonLabel = new() {
			Position = new(6, 63), Size = new(productionButton.TextureNormal.GetWidth() - 12, 20),
			Text = ProductionMenu.ProjectName(city.itemBeingProduced), ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
		};
		productionButtonLabel.AddThemeFontSizeOverride("font_size", 11);
		productionButton.AddChild(productionButtonLabel);
		productionButton.TooltipText = productionButtonLabel.Text + "\n" + Tr("Production queue and governor");

		productionMenu.AddItems(gameData, city, () => RefreshCity(gameData, city));
	}

	public void ShowProductionMenu() {
		// A second finger can release the portrait after the overview opens.
		if (productionButton.Disabled || (TouchUI.Enabled && mapView.game.HasOtherModal())) return;
		if (picking != null) CancelCityGesture();
		productionMenu.Show();
	}

	public bool CloseProductionMenu() {
		if (!productionMenu.Visible) return false;
		productionMenu.Hide();
		return true;
	}

	private void RenderShieldRow(int goodShields, int corruptShields) {
		foreach (Node child in shieldRowContainer.GetChildren()) {
			shieldRowContainer.RemoveChild(child);
			child.QueueFree();
		}

		int width = (int)shieldRowContainer.Size.X;
		int iconWidth = shieldTexture.GetWidth();
		int spacerWidth = corruptShields > 0 ? 100 : 0;
		int spacePerIcon = (width - spacerWidth) / Math.Max(1, goodShields + corruptShields);

		int xOffset = 0;
		for (int i = 0; i < corruptShields; ++i) {
			TextureRect icon = new() { Texture = corruptShieldTexture };
			shieldRowContainer.AddChild(icon);
			icon.SetPosition(new Vector2(xOffset, 0));
			xOffset += Math.Min(spacePerIcon, iconWidth);
		}

		xOffset = width - iconWidth;
		for (int i = 0; i < goodShields; ++i) {
			TextureRect icon = new() { Texture = shieldTexture };
			shieldRowContainer.AddChild(icon);
			icon.SetPosition(new Vector2(xOffset, 0));
			xOffset -= Math.Min(spacePerIcon, iconWidth);
		}
	}

	private void RenderShieldBox(int shieldCost, int shieldsInBox) {
		foreach (Node child in shieldsInBoxContainer.GetChildren()) {
			shieldsInBoxContainer.RemoveChild(child);
			child.QueueFree();
		}

		if (shieldCost <= 0) return;

		int width = (int)shieldsInBoxContainer.GetParent<CenterContainer>().Size.X;
		int height = (int)shieldsInBoxContainer.GetParent<CenterContainer>().Size.Y;

		shieldsInBoxContainer.Columns = shieldCost <= 100 ? (shieldCost + 9) / 10 : (int)Math.Ceiling(Math.Sqrt(shieldCost));
		int itemsPerColumn = (shieldCost + shieldsInBoxContainer.Columns - 1) / shieldsInBoxContainer.Columns;
		int iconSize = Math.Min(height / itemsPerColumn, width / shieldsInBoxContainer.Columns);

		for (int i = 0; i < Math.Min(shieldCost, shieldsInBox); ++i) {
			shieldsInBoxContainer.AddChild(new TextureRect() {
				Texture = shieldTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new Vector2(iconSize, iconSize),
			});
		}
		for (int i = 0; i < shieldCost - shieldsInBox; ++i) {
			shieldsInBoxContainer.AddChild(new TextureRect() {
				Texture = emptyShieldTexture,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new Vector2(iconSize, iconSize)
			});
		}
	}

	private void RenderCulture(City city) {
		culturePerTurn.Text = TrFormat("{0}/turn", city.GetCulturePerTurn());

		int nextCultureExpansion = (int)Math.Pow(10, city.GetBorderExpansionLevel());
		totalCulture.Text = TrFormat("Total: {0}/{1}", city.GetCulture(), nextCultureExpansion);
	}

	private void RenderPopHeads(City city) {
		if (TouchUI.Enabled) {
			RenderPortraits(city);
			return;
		}
		// Reset any old heads.
		foreach (TextureButton head in popHeads) {
			background.RemoveChild(head);
			head.QueueFree();
		}
		// Reset any old head effects.
		foreach (TextureRect effect in popHeadEffects) {
			background.RemoveChild(effect);
			effect.QueueFree();
		}

		popHeads.Clear();
		popHeadEffects.Clear();

		int eraNum = city.owner.EraIndex();

		// The pop head textures are 50 x 50, but have a 1px border on all sides
		//
		// The texture file has 16 rows of the default citizen, in groups of 4
		// per era (content, happy, resisting, unhappy). There are 10 columns,
		// the first 5 are male heads of different regions for civs, the other 5
		// are female heads.
		//
		// After the 16 rows of default citizens there is one row per specialist
		// type, and again 10 columns per row. This time they are
		// (ancient, middle, industrial, modern, blank) for male and female heads
		//
		// TODO: handle per-civ regions
		// TODO: handle male/female citizens

		// Start by splitting the default residents from the specialists, since
		// they are spaced apart in the UI.
		List<CityResident> happyResidents =
			city.residents.FindAll(x => x.IsLaborer && x.mood == CityResident.Mood.Happy);
		List<CityResident> contentResidents =
			city.residents.FindAll(x => x.IsLaborer && x.mood == CityResident.Mood.Content);
		List<CityResident> unhappyResidents =
			city.residents.FindAll(x => x.IsLaborer && x.mood == CityResident.Mood.Unhappy);
		List<CityResident> resisters = city.residents.FindAll(x => x.isResisting);
		List<CityResident> specialists = city.residents.FindAll(x => !x.citizenType.IsDefaultCitizen);

		// Leave a 1 head gap if we have specialists.
		int width = city.residents.Count * PopHead.HEAD_SIZE;
		if (specialists.Count > 0) {
			width += PopHead.HEAD_SIZE;
		}

		// Leave a 1 head gap between each section of moods.
		int numMoodsPresent = (happyResidents.Count > 0 ? 1 : 0)
			+ (contentResidents.Count > 0 ? 1: 0)
			+ (unhappyResidents.Count > 0 ? 1: 0)
			+ (resisters.Count > 0 ? 1 : 0);
		width += (numMoodsPresent - 1) * PopHead.HEAD_SIZE;

		// Track the x position of each head so that we're centered in the screen
		int xPos = background.Texture.GetWidth() / 2 + -width / 2;

		// Add each of the default citizens. These are buttons with the idea that
		// we can eventually support clicking on the heads to view details, such
		// as the reason for unhappiness.
		foreach (CityResident cr in happyResidents) {
			xPos = AddDefaultCitizen(cr, xPos, eraNum);
		}
		if (happyResidents.Count > 0 && (contentResidents.Count > 0 || unhappyResidents.Count > 0)) {
			xPos += PopHead.HEAD_SIZE;
		}
		foreach (CityResident cr in contentResidents) {
			xPos = AddDefaultCitizen(cr, xPos, eraNum);
		}
		if (contentResidents.Count > 0 && unhappyResidents.Count > 0) {
			xPos += PopHead.HEAD_SIZE;
		}
		foreach (CityResident cr in unhappyResidents) {
			xPos = AddDefaultCitizen(cr, xPos, eraNum);
		}
		if (resisters.Count > 0 && happyResidents.Count + contentResidents.Count + unhappyResidents.Count > 0) {
			xPos += PopHead.HEAD_SIZE;
		}
		foreach (CityResident cr in resisters) {
			xPos = AddDefaultCitizen(cr, xPos, eraNum);
		}

		// Add space before specialists.
		xPos += PopHead.HEAD_SIZE;

		// Add each of the specialists.
		//
		// TODO: Render the specialist effect (like a smiley for entertainers)
		// in the corner of the head.
		foreach (CityResident cr in specialists) {
			TextureButton tb = new Civ3TextureButton();
			tb.TextureNormal = PopHead.GetTexture(cr, eraNum);
			tb.SetPosition(new Vector2(xPos, POP_HEAD_OFFSET_Y));

			tb.Disabled = city.owner != mapView.game.controller || cr.isResisting;
			tb.Pressed += () => EngineStorage.ReadGameData(game => {
				if (lastInspectedCity != city || city.owner != mapView.game.controller || cr.isResisting) return;
				var types = city.owner.GetKnownSpecialists(game);
				if (types.Count == 0) return;
				int index = types.FindIndex(x => x.Id == cr.citizenType.Id);
				city.SetGovernor(game, GovernorFocus.Manual);
				cr.citizenType = types[(index + 1) % types.Count];
				RefreshCity(game, city);
			});

			background.AddChild(tb);

			float iconOffset = 0.0f;
			foreach (KeyValuePair<string, int> entry in GetSpecialistEffectInfo(cr)) {
				if (!effectIcons.TryGetValue(entry.Key, out ImageTexture texture)) continue;
				for (int i = 0; i < entry.Value; i++) {
					TextureRect icon = new() { MouseFilter = MouseFilterEnum.Ignore };
					icon.Texture = texture;

					float iconHalfWidth = icon.Texture.GetWidth() / 2.0f;
					float iconXPos = tb.Position.X + iconHalfWidth * i + iconOffset;
					float iconYPos = tb.Position.Y + PopHead.HEAD_SIZE - 10;

					icon.SetPosition(new Vector2(iconXPos, iconYPos));
					background.AddChild(icon);
					popHeadEffects.Add(icon);

					// If multiple effects are applicable we need to
					// calculate the total offset that comes before each type.
					// The offset is only calculated on the last iteration
					// because we don't want any extra offset between effects of the same type.
					if (i == entry.Value - 1) {
						iconOffset += iconHalfWidth * entry.Value;
					}
				}
			}

			popHeads.Add(tb);
			xPos += PopHead.HEAD_SIZE;
		}
	}

	private void OpenCityList() {
		var current = tileAssignmentLayer.city;
		if (current == null || current.owner != mapView.game.controller || cityMenu != null || garrisonMenu != null) return;
		CancelCityGesture();
		productionMenu.Hide();
		cityMenu = new CityJumpMenu(mapView.game, current, target => {
			EngineStorage.ReadGameData(data => {
				if (tileAssignmentLayer.city != current || target.owner != mapView.game.controller
						|| !target.owner.cities.Contains(target)) return;
				target.RecalculateCitizenMoods(data);
				OnShowCityScreenLocked(data, new ParameterWrapper<City>(target));
			});
		});
		cityMenu.TreeExiting += () => cityMenu = null;
		cityMenu.Open(jumpButton.GlobalPosition + new Vector2(-85, 46));
	}

	private partial class CityJumpMenu : RightClickMenu {
		internal CityJumpMenu(Game game, City current, Action<City> jump) : base(game, pinActions: true) {
			foreach (var city in current.owner.cities.OrderByDescending(c => c.isInCivilDisorder).ThenBy(c => c.name)) {
				string name = city.isInCivilDisorder ? "!  " + city.name : city.name;
				string project = city.itemBeingProduced == null ? "—" : ProductionMenu.ProjectName(city.itemBeingProduced);
				var row = AddItem($"{name}   ·   {project}", () => jump(city));
				row.Disabled = city == current;
				row.ClipText = true;
				row.MouseFilter = MouseFilterEnum.Pass;
				row.CustomMinimumSize = new(400, 48);
				if (city.isInCivilDisorder) row.AddThemeColorOverride("font_color", new Color("9b311d"));
			}
			AddItem(Tr("Close"), CloseAndDelete, parent: fixedActions).CustomMinimumSize = new(0, 48);
		}
	}

	private void SwitchToNextCity() => SwitchCity(1);
	private void SwitchToPreviousCity() => SwitchCity(-1);

	private void SwitchCity(int direction) {
		EngineStorage.ReadGameData(game => {
			City current = tileAssignmentLayer.city;
			if (current == null || current.owner != mapView.game.controller) return;
			var cities = current.owner.cities;
			int index = cities.IndexOf(current);
			if (index < 0 || cities.Count < 2) return;
			var city = cities[(index + direction + cities.Count) % cities.Count];
			city.RecalculateCitizenMoods(game);
			OnShowCityScreenLocked(game, new ParameterWrapper<City>(city));
		});
	}

	private int AddDefaultCitizen(CityResident cr, int xPos, int eraNum) {
		TextureButton tb = new Civ3TextureButton();
		tb.TextureNormal = PopHead.GetTexture(cr, eraNum);
		tb.SetPosition(new Vector2(xPos, POP_HEAD_OFFSET_Y));
		background.AddChild(tb);
		popHeads.Add(tb);
		return xPos + PopHead.HEAD_SIZE;
	}

	private Dictionary<string, int> GetSpecialistEffectInfo(CityResident cityResident) {
		Dictionary<string, int> specialistEffectInfo = new();
		specialistEffectInfo.TryAdd(LUXURIES, cityResident.citizenType.Luxuries);
		specialistEffectInfo.TryAdd(TAXES, cityResident.citizenType.Taxes);
		specialistEffectInfo.TryAdd(RESEARCH, cityResident.citizenType.Research);
		specialistEffectInfo.TryAdd(CORRUPTION, cityResident.citizenType.Corruption);
		specialistEffectInfo.TryAdd(CONSTRUCTION, cityResident.citizenType.Construction);

		return specialistEffectInfo;
	}
}
