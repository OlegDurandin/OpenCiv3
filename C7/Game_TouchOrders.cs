using C7Engine;
using C7Engine.Pathing;
using C7GameData;
using Godot;
using System.Linq;
using static Localization;
using static C7GameData.MapUnit;

public partial class Game {
	private PanelContainer orderBar;
	private Label orderHint;
	private Button orderConfirm;
	private UnitButtons orderButtons;
	private BackBufferCopy routeLens;
	private ColorRect lensImage;
	private MapUnit orderUnit;
	private Tile orderOrigin;
	private Tile orderTarget;
	private GroupMove orderGroup;
	private MapUnit[] groupMembers;
	internal Tile TouchFirstStop { get; private set; }
	private MovementRange touchRange;
	private int rangeTurn;
	private MapUnit dragUnit;
	private Tile dragOrigin;
	private (int X, int Y)? dragCell;

	private bool CanDragUnit(MapUnit unit) => TouchUI.Enabled && rallyCity == null && bombardInfo == null
		&& IsMapUnitValid(unit) && unit.owner == controller && unit.CanBeActive() && !unit.IsOnSentry
		&& unit.unitType.actions.Contains(UnitAction.Goto);

	internal MovementRange GetTouchRange() {
		var unit = CurrentlySelectedUnit;
		if (!CanDragUnit(unit) || CurrentState != GameState.PlayerTurn || HasVisibleModal())
			return touchRange = null;
		if (touchRange == null || !touchRange.Matches(unit, orderGroup) || rangeTurn != EngineStorage.gameData.turn) {
			rangeTurn = EngineStorage.gameData.turn;
			touchRange = new MovementRange(unit, orderGroup);
		}
		return touchRange;
	}

	private void DragTouchOrder(Vector2 position) {
		if (!mapGesture.IsRouting) routeLens?.Hide();
		if (dragUnit != CurrentlySelectedUnit || !CanDragUnit(dragUnit) || dragUnit.location != dragOrigin) {
			mapGesture.Cancel();
			CancelTouchOrder();
			return;
		}
		var tile = PositionToTile(position);
		// Track the virtual copy of the diamond under the finger so the
		// same margin works while edge scrolling across the world seam.
		if (dragCell is { } cell && Tile.IsTileValid(tile) && tile != dragOrigin && lastTile != null && tile != lastTile) {
			var center = mapView.screenLocationOfTileCoords(cell.X, cell.Y);
			var delta = position - center;
			var size = mapView.scaledCellSize;
			if (C7.Map.MapGesture.RetainRouteAim(new(delta.X, delta.Y), new(size.X, size.Y)) is { } aim) {
				tile = lastTile;
				position = center + new Vector2(aim.X, aim.Y);
			}
		}
		if (mapGesture.IsRouting) UpdateRouteLens(position);
		if (!Tile.IsTileValid(tile) || tile == dragOrigin) {
			dragCell = null;
			if (!mapGesture.IsRouting) CancelTouchOrder();
			else if (lastTile != null) {
				lastTile = null;
				SetGotoMode(true);
			}
			return;
		}
		dragCell = mapView.tileCoordsInMainCamera(position);
		if (tile != lastTile)
			PreviewTouchOrder(tile, confirmRepeatedTap: false);
	}

	// Copy only the patch under the finger, before the HUD is drawn. No
	// texture readback or second map viewport is needed during a drag.
	private void UpdateRouteLens(Vector2 point) {
		if (routeLens == null) {
			routeLens = new BackBufferCopy { Name = "RouteLens", CopyMode = BackBufferCopy.CopyModeEnum.Rect };
			var layer = GetNode("CanvasLayer");
			layer.AddChild(routeLens);
			layer.MoveChild(routeLens, 0);
			lensImage = new ColorRect {
				Size = new Vector2(164, 112), MouseFilter = Control.MouseFilterEnum.Ignore,
				Material = new ShaderMaterial { Shader = new Shader { Code = """
					shader_type canvas_item;
					uniform sampler2D screen : hint_screen_texture, repeat_disable, filter_linear;
					uniform vec2 focus;
					uniform vec2 span;
					void fragment() {
						vec2 offset = UV - 0.5;
						vec2 edge = (0.5 - abs(offset)) * vec2(164.0, 112.0);
						float inset = min(edge.x, edge.y);
						vec3 paper = vec3(1.0, 0.90, 0.62);
						vec3 ink = vec3(0.23, 0.16, 0.08);
						vec3 rgb = texture(screen, focus + offset * span).rgb;
						if (inset < 4.0) rgb = inset < 1.0 || inset > 3.0 ? ink : paper;
						float radius = length(offset * vec2(164.0, 112.0));
						if (radius > 5.0 && radius < 9.0) rgb = abs(radius - 7.0) < 1.0 ? paper : ink;
						COLOR = vec4(rgb, 1.0);
					}
					""" } }
			};
			routeLens.AddChild(lensImage);
		}
		var viewport = GetViewport().GetVisibleRect().Size;
		var source = lensImage.Size / 1.7f;
		routeLens.Rect = new Rect2(point - source / 2, source).Grow(2);
		var shader = (ShaderMaterial)lensImage.Material;
		shader.SetShaderParameter("focus", point / viewport);
		shader.SetShaderParameter("span", source / viewport);
		float y = point.Y - lensImage.Size.Y - 48;
		lensImage.Position = new Vector2(Mathf.Clamp(point.X - lensImage.Size.X / 2, 8, viewport.X - lensImage.Size.X - 8),
			y < 8 ? point.Y + 56 : y);
		routeLens.Show();
	}

	internal void BeginGroupMove(MapUnit[] members) {
		var group = new GroupMove(members);
		if (CurrentState != GameState.PlayerTurn || HasVisibleModal() || !group.Ready(controller)) return;
		CancelTouchOrder();
		SelectUnit(group.Leader);
		orderGroup = group;
		groupMembers = members;
		SetGotoMode(true);
	}

	internal void BeginAirOrder(TouchAir.Wing wing) {
		if (!TouchUI.Enabled || !CanInspectMap || wing.Owner != controller || wing.Turn != EngineStorage.gameData.turn
				|| wing.Selection.Length == 0 || wing.Selection.Any(u => u.location != wing.From || !TouchAir.Ready(controller, u, wing.Mission))) return;
		SelectUnit(wing.Selection[0]);
		setBombard(wing.Selection[0], wing.Mission);
		bombardInfo.Wing = wing;
		// Cache highlights for this preview only. A tap and execution both recheck the actual target.
		bombardInfo.FlightTargets = (wing.Mission == UnitAction.Rebase ? MapUnit.AirBases(controller)
			: wing.From.GetTilesWithinTileSquare(bombardInfo.Range)).Where(wing.CanTarget).ToHashSet();
		ShowTouchOrder(Tr("Choose a target"), opponent: $"{MissionName()} · {wing.Selection.Length}");
	}

	private void CreateOrderBar() {
		orderBar = new PanelContainer { Name = "TouchOrderBar", Visible = false };
		var frame = new StyleBoxFlat {
			BgColor = new Color("fff1cd"), BorderColor = new Color("796337"),
			ShadowSize = 4, ShadowColor = new Color("00000080")
		};
		frame.SetBorderWidthAll(2);
		frame.SetContentMarginAll(5);
		orderBar.AddThemeStyleboxOverride("panel", frame);
		GetNode("CanvasLayer/Control").AddChild(orderBar);
		orderButtons = GetNode<UnitButtons>("CanvasLayer/Control/UnitButtons");
		orderBar.SetAnchorsPreset(Control.LayoutPreset.CenterBottom);
		orderBar.GrowHorizontal = Control.GrowDirection.Both;
		orderBar.GrowVertical = Control.GrowDirection.Begin;
		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 8);
		orderBar.AddChild(row);
		orderHint = new Label {
			CustomMinimumSize = new Vector2(252, 48),
			VerticalAlignment = VerticalAlignment.Center,
			HorizontalAlignment = HorizontalAlignment.Center,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		orderHint.AddThemeColorOverride("font_color", new Color("352712"));
		orderHint.AddThemeFontSizeOverride("font_size", 15);
		row.AddChild(orderHint);

		Button AddOrderButton(string text, string fill, System.Action action) {
			var button = new Button {
				Text = text, CustomMinimumSize = new Vector2(112, 50),
				FocusMode = Control.FocusModeEnum.None
			};
			var style = new StyleBoxFlat { BgColor = new Color(fill), BorderColor = new Color("644d29") };
			style.SetBorderWidthAll(1);
			style.SetContentMarginAll(8);
			button.AddThemeStyleboxOverride("normal", style);
			button.AddThemeStyleboxOverride("hover", style);
			button.AddThemeStyleboxOverride("pressed", new StyleBoxFlat { BgColor = new Color("49351f") });
			button.AddThemeStyleboxOverride("disabled", new StyleBoxFlat { BgColor = new Color("dfd1af") });
			foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color" })
				button.AddThemeColorOverride(state, new Color("fff7de"));
			button.AddThemeColorOverride("font_disabled_color", new Color("6b5b40"));
			button.AddThemeFontSizeOverride("font_size", 16);
			button.Pressed += action;
			row.AddChild(button);
			return button;
		}

		var cancel = AddOrderButton(Tr("Cancel"), "80502d", CancelTouchOrder);
		row.MoveChild(cancel, 0);
		orderConfirm = AddOrderButton("", "285e4c", ConfirmTouchOrder);
	}

	private void ShowTouchOrder(string hint, string confirm = null, Tile target = null, string opponent = null) {
		if (orderBar == null) CreateOrderBar();
		orderUnit = CurrentlySelectedUnit;
		orderOrigin = orderUnit.location;
		orderTarget = target;
		TouchFirstStop = target != null && gotoInfo?.moveCost > 1
			? C7.Map.TouchRoute.FirstStop(gotoInfo.path, groupMembers ?? [orderUnit]) : null;
		string title = orderGroup == null ? orderUnit.GetDisplayName() : TrFormat("Move together ({0})", orderGroup.Count);
		orderButtons.SetTargeting(true);
		PresentTouchOrder((opponent ?? title) + "\n" + hint,
			confirm ?? Tr(bombardInfo == null ? "Move" : "Confirm"), target != null);
	}

	private void PresentTouchOrder(string hint, string confirm, bool canConfirm) {
		orderHint.Text = hint;
		orderConfirm.Text = confirm;
		orderConfirm.Disabled = !canConfirm;
		orderBar.Show();
		// ResetSize keeps the old top-left when a forecast shrinks, so
		// repeated target changes used to push the bar off the top edge.
		orderBar.SetOffsetsPreset(Control.LayoutPreset.CenterBottom, margin: 14);
	}

	private bool TouchOrderValid() => orderUnit == CurrentlySelectedUnit && orderUnit.location == orderOrigin
		&& (orderGroup == null || orderGroup.Ready(controller))
		&& orderUnit.owner == controller && orderUnit.hitPointsRemaining > 0
		&& orderUnit.CanBeActive() && CurrentState == GameState.PlayerTurn && !HasVisibleModal();

	private void ClearTouchOrder() {
		routeLens?.Hide();
		orderBar?.Hide();
		orderButtons?.SetTargeting(false);
		orderUnit = null;
		orderGroup = null;
		groupMembers = null;
		TouchFirstStop = null;
		orderTarget = orderOrigin = null;
	}

	private void CancelTouchOrder() {
		routeLens?.Hide();
		SetGotoMode(false);
		setBombard(null);
		if (orderUnit != null) ClearTouchOrder();
	}

	private void ConfirmTouchOrder() {
		if (orderUnit == null || orderTarget == null) return;
		var target = orderTarget;
		var move = gotoInfo;
		var mission = bombardInfo;
		var group = orderGroup;
		var attacker = orderUnit;
		bool valid = TouchOrderValid();
		if (move?.intent is Intent.Fight or Intent.WarDeclaration)
			valid = valid && orderUnit.AttackIntentAt(target) == move.intent;
		CancelTouchOrder();
		if (!valid) return;
		if (group != null && move?.destinationTile == target)
			new MsgMoveGroup(controller, group, move.path).send();
		else if (move?.destinationTile == target) {
			var choices = move.intent is Intent.Fight or Intent.WarDeclaration ? attacker.StealthTargets(target) : [];
			if (choices.Count > 0) {
				OpenStealthMenu(attacker, move, choices);
			} else {
				ResolveMovement(move);
			}
		}
		else if (mission?.Wing is { } wing && mission.Flight is { } flight && flight.Target == target) {
			var summary = Tr("Used: {0}/{1} · Lost: {2}");
			new ActionToEngineMsg(async () => {
				var result = await wing.Execute(EngineStorage.gameData, flight);
				new MsgShowTemporaryPopup(wing.Owner.id, string.Format(summary, result.used, flight.Planes.Length, result.lost), target).send();
			}).send();
		} else if (mission?.mouseTile == target && mission.Wing == null)
			ResolveMission(mission, target);
	}

	// Touch has no hover. Keep the route visible until a second tap on the
	// same square or an explicit confirmation, even while panning or zooming.
	private void PreviewTouchOrder(Tile tile, bool confirmRepeatedTap = true) {
		if (orderUnit != null && !TouchOrderValid()) {
			CancelTouchOrder();
			return;
		}
		// Repeated taps may refine an attack or mission, never fire it.
		if (confirmRepeatedTap && tile == orderTarget && bombardInfo == null
				&& gotoInfo?.intent is Intent.MoveFreely or Intent.Load or Intent.Unload) {
			ConfirmTouchOrder();
			return;
		}
		if (bombardInfo != null) {
			bombardInfo.mouseTile = tile;
			if (bombardInfo.Wing is { } wing) {
				bombardInfo.Flight = wing.Preview(tile);
				if (bombardInfo.Flight is { } plan) {
					string where = tile.cityAtTile?.name ?? $"({tile.XCoordinate}, {tile.YCoordinate})";
					string airAction = Tr(wing.Mission == UnitAction.Rebase ? "Rebase" : "Bombing");
					string hint = plan.Enemy == null ? where : $"{TrName(plan.Enemy.civilization.name)} · {where}";
					ShowTouchOrder(hint, airAction, tile, TrFormat("Aircraft: {0}/{1}", plan.Planes.Length, wing.Selection.Length));
				} else ShowTouchOrder(Tr("Invalid target"), opponent: MissionName());
			} else if (bombardInfo.CanTarget(tile))
				ShowTouchOrder(MissionName(), Tr("Confirm"), tile);
			else
				ShowTouchOrder(Tr("Invalid target"));
			return;
		}
		if (tile == CurrentlySelectedUnit.location) {
			CancelTouchOrder();
			return;
		}
		if (orderGroup != null) {
			lastTile = tile;
			var path = GetTouchRange()?.PathTo(tile) ?? orderGroup.Plan(tile);
			gotoInfo = new GotoInfo {
				destinationTile = tile, path = path, pathCoords = path.GetPathCoords(),
				intent = Intent.MoveFreely, moveCost = orderGroup.Turns(path)
			};
		} else {
			gotoInfo = GetGotoInfo(tile);
		}
		if (gotoInfo == null || gotoInfo.moveCost < 0 ||
				gotoInfo.intent is Intent.NoticeUnit or Intent.NoticeCity or Intent.NoticeAlliance) {
			ShowTouchOrder(gotoInfo?.intent switch {
				Intent.NoticeUnit => Tr("Non-combat units may not attack."),
				Intent.NoticeAlliance => Tr("No aggression against alliance."),
				_ => Tr("No route to this tile")
			});
			return;
		}
		if (CurrentlySelectedUnit.location.neighbors.ContainsValue(tile) && CurrentlySelectedUnit.HasSpentAttackOn(tile)) {
			ShowTouchOrder(Tr("Already attacked this turn"));
			return;
		}
		if (gotoInfo.intent is Intent.Fight or Intent.WarDeclaration) {
			var preview = CurrentlySelectedUnit.PreviewAttack(tile);
			if (preview == null) {
				ShowTouchOrder(Tr(CurrentlySelectedUnit.CanAttackThisTurn() ? "Cannot attack this target" : "Already attacked this turn"));
				return;
			}
			if (CurrentlySelectedUnit.StealthTargets(tile).Count > 0) {
				ShowTouchOrder(gotoInfo.intent == Intent.WarDeclaration ? Tr("Requires declaring war") : Tr("Stealth attack"),
					Tr("Choose target"), tile);
				return;
			}
			var (opponent, forecast) = FormatAttackPreview(preview, gotoInfo.intent == Intent.WarDeclaration);
			ShowTouchOrder(forecast, Tr("Attack"), tile, opponent);
			return;
		}
		string action = gotoInfo.intent switch {
			Intent.Load => Tr("Load"),
			Intent.Unload => Tr("Unload"),
			_ => Tr("Move")
		};
		ShowTouchOrder(TrPlural("{0} turn", "{0} turns", gotoInfo.moveCost), action, tile);
	}

	private void OpenStealthMenu(MapUnit attacker, GotoInfo move, System.Collections.Generic.List<MapUnit> choices) {
		var menu = new StealthMenu(this, attacker, move, choices);
		menu.Open((GetViewport().GetVisibleRect().Size - menu.GetCombinedMinimumSize()) / 2);
	}

	private partial class StealthMenu : RightClickMenu {
		public StealthMenu(Game game, MapUnit attacker, GotoInfo move, System.Collections.Generic.List<MapUnit> choices)
				: base(game, pinActions: true) {
			var group = new ButtonGroup();
			ID chosen = null;
			var bar = new HBoxContainer();
			fixedActions.AddChild(bar);
			var cancel = AddItem(Tr("Cancel"), CloseAndDelete, parent: bar);
			var attack = AddItem(Tr("Attack"), () => {
				CloseAndDelete();
				if (chosen != null && game.CurrentState == GameState.PlayerTurn && game.CurrentlySelectedUnit == attacker
						&& attacker.owner == game.controller && attacker.AttackIntentAt(move.destinationTile) == move.intent
						&& attacker.StealthTargets(move.destinationTile).Any(u => u.id == chosen))
					game.ResolveMovement(move, attacker, chosen);
			}, parent: bar);
			attack.Disabled = true;
			foreach (var button in new[] { cancel, attack }) {
				button.CustomMinimumSize = new Vector2(130, 48);
				button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
				button.Alignment = HorizontalAlignment.Center;
			}
			foreach (var unit in choices) {
				var preview = attacker.PreviewAttack(move.destinationTile, unit.id);
				if (preview == null) continue;
				var (name, forecast) = game.FormatAttackPreview(preview, false, compact: true);
				var row = AddItem(name + "\n" + forecast, () => {
					chosen = unit.id;
					attack.Disabled = false;
				});
				row.CustomMinimumSize = new Vector2(300, 58);
				row.ToggleMode = true;
				row.ButtonGroup = group;
			}
		}
	}

	private (string opponent, string forecast) FormatAttackPreview(AttackPreview preview, bool declareWar, bool compact = false) {
		string opponent = null;
		if (IsMapUnitValid(preview.Defender)) {
			var defender = preview.Defender;
			opponent = defender.GetDisplayName();
			if (defender.IsCombatUnit())
				opponent += "  ·  " + TrFormat("HP {0}/{1}", defender.CombatHitPoints(), defender.CombatMaxHitPoints());
		}
		string forecast = preview.WinChance is double chance
			? TrFormat("Victory chance: {0}", TouchBattle.Percent(chance))
			: Tr("No combat defender");
		if (preview.WinChance.HasValue && !compact && CurrentlySelectedUnit is { } attacker) {
			var (attack, defense, river) = TouchBattle.Opening(attacker, preview.Defender);
			forecast += "\n" + TrFormat("Attack {0:0.##} · Defense {1:0.##}", attack, defense);
			if (river) forecast += " · " + Tr("River");
			if (preview.Defender.isFortified) forecast += " · " + Tr("Fortified");
		}
		if (declareWar)
			forecast += "\n" + Tr("Requires declaring war");
		return (opponent, forecast);
	}

	private string MissionName() => Tr(C7Action.ToTooltip(C7Action.ToActionString(bombardInfo.mission)) ?? "Bombard");

	internal bool TouchMapIdle => CurrentState == GameState.PlayerTurn && !HasVisibleModal() && orderUnit == null
		&& gotoInfo == null && bombardInfo == null && rallyCity == null && !mapGesture.IsRouting;

	internal bool CanInspectMap => TouchMapIdle && !mapGesture.HasContacts;

	private void VisitAdvisorCity(City city, System.Action restore) {
		if (!advisor.Visible || CurrentState != GameState.PlayerTurn || cityScreen.Visible) return;
		EngineStorage.ReadGameData(data => {
			if (city.owner != controller || city.location.cityAtTile != city || !controller.cities.Contains(city)) return;
			advisor.Hide();
			cityScreen.ReturnToReport = () => {
				if (CanInspectMap) restore();
			};
			ShowCityScreenForCity(data, city);
		});
	}

	private void VisitAdvisorUnits(UnitPrototype type) {
		if (!advisor.Visible || CurrentState != GameState.PlayerTurn || GetTree().HasGroup("touch_order_menu")) return;
		void ListUnits(int offset) {
			var units = controller.units.Where(u => u.unitType == type && TouchRoster.Listed(controller, u))
				.OrderByDescending(TouchRoster.Ready).ToArray();
			if (units.Length == 0) return;
			TouchRosterMenu.ShowReport(this, units, offset, (unit, origin, scroll) => {
				if (!advisor.Visible || CurrentState != GameState.PlayerTurn || !TouchRoster.Listed(controller, unit)
						|| unit.location != origin || !controller.units.Contains(unit) || !origin.unitsOnTile.Contains(unit)) return;
				// Look first, even for ready units. Only an explicit order wakes a unit.
				advisor.Hide();
				mapView.centerCameraOnTile(origin);
				new TouchUnitMenu(this, origin, [unit], backToRoster: () => {
					if (!CanInspectMap) return;
					advisor.Show();
					ListUnits(scroll);
				}).Open(new Vector2(16, GetViewport().GetVisibleRect().Size.Y));
			});
		}
		ListUnits(0);
	}

	internal void VisitRosterUnit(MapUnit unit, Tile origin, TouchRoster.Filter filter, int offset) {
		if (!CanInspectMap || !TouchRoster.Listed(controller, unit) || unit.location != origin
				|| !controller.units.Contains(unit) || !origin.unitsOnTile.Contains(unit)) return;
		mapView.centerCameraOnTile(origin);
		if (TouchRoster.Ready(unit)) SelectUnit(unit);
		else new TouchUnitMenu(this, origin, [unit], backToRoster: () => TouchRosterMenu.ShowRoster(this, filter, offset))
			.Open(new Vector2(16, GetViewport().GetVisibleRect().Size.Y));
	}

	internal void ShowTouchUnitDetails(Vector2 position) {
		if (!TouchUI.Enabled || CurrentState != GameState.PlayerTurn || HasVisibleModal() || orderUnit != null
				|| !IsMapUnitValid(CurrentlySelectedUnit) || GetTree().HasGroup("touch_order_menu")) return;
		new TouchUnitMenu(this, CurrentlySelectedUnit.location, [CurrentlySelectedUnit]).Open(position);
	}

	internal MapView TouchMap => mapView;
	internal void CenterTouchFleet(Tile tile) => mapView.centerCameraOnTile(tile);

	internal void CenterTouchUnit() => mapView.OnCenterCameraOnUnit();

	internal void StartTouchMove(MapUnit unit) {
		if (unit == CurrentlySelectedUnit && CanDragUnit(unit) && orderUnit == null) SetGotoMode(true);
	}

	private void TouchSelectTile(Tile tile, Vector2 position) {
		var units = tile.unitsOnTile.Where(u => u.owner == controller && !u.IsInArmy()).ToList();
		if (units.Count > 1 || (units.Count == 1 && (!units[0].CanBeActive() || units[0].IsOnSentry))) {
			new TouchUnitMenu(this, tile, units).Open(position);
		} else if (units.Count == 1 && units[0] == CurrentlySelectedUnit) {
			unitSelector.ClearTouchSelection();
			GetNode<UnitButtons>("CanvasLayer/Control/UnitButtons").Hide();
			GetNode<LowerRightInfoBox>("CanvasLayer/Control/GameStatus/LowerRightInfoBox").HideUnitInfo();
		} else if (units.Count == 1) {
			SelectUnit(units[0], position);
		} else if (tile.cityAtTile?.owner != controller && IsMapUnitValid(CurrentlySelectedUnit)
				&& CurrentlySelectedUnit.CanBeActive() && CurrentlySelectedUnit.unitType.actions.Contains(UnitAction.Goto)) {
			PreviewTouchOrder(tile);
		}
	}
}
