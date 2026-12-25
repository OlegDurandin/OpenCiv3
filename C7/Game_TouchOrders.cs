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
	private MapUnit orderUnit;
	private Tile orderOrigin;
	private Tile orderTarget;
	private GroupMove orderGroup;
	private MovementRange touchRange;
	private int rangeTurn;
	private MapUnit dragUnit;
	private Tile dragOrigin;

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
		if (dragUnit != CurrentlySelectedUnit || !CanDragUnit(dragUnit) || dragUnit.location != dragOrigin) {
			mapGesture.Cancel();
			CancelTouchOrder();
			return;
		}
		var tile = PositionToTile(position);
		if (!Tile.IsTileValid(tile) || tile == dragOrigin) {
			if (!mapGesture.IsRouting) CancelTouchOrder();
			else if (lastTile != null) {
				lastTile = null;
				SetGotoMode(true);
			}
			return;
		}
		if (tile != lastTile)
			PreviewTouchOrder(tile, confirmRepeatedTap: false);
	}

	internal void BeginGroupMove(GroupMove group) {
		if (CurrentState != GameState.PlayerTurn || HasVisibleModal() || !group.Ready(controller)) return;
		CancelTouchOrder();
		SelectUnit(group.Leader);
		orderGroup = group;
		SetGotoMode(true);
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
		orderBar.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
		orderBar.GrowHorizontal = Control.GrowDirection.Both;
		orderBar.Position += new Vector2(0, 6);
		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 8);
		orderBar.AddChild(row);
		orderHint = new Label {
			CustomMinimumSize = new Vector2(246, 44),
			VerticalAlignment = VerticalAlignment.Center,
			HorizontalAlignment = HorizontalAlignment.Center,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
		};
		orderHint.AddThemeColorOverride("font_color", new Color("352712"));
		orderHint.AddThemeFontSizeOverride("font_size", 15);
		row.AddChild(orderHint);

		Button AddOrderButton(string text, string fill, System.Action action) {
			var button = new Button {
				Text = text, CustomMinimumSize = new Vector2(112, 46),
				FocusMode = Control.FocusModeEnum.None
			};
			var style = new StyleBoxFlat { BgColor = new Color(fill), BorderColor = new Color("644d29") };
			style.SetBorderWidthAll(1);
			style.SetContentMarginAll(8);
			button.AddThemeStyleboxOverride("normal", style);
			button.AddThemeStyleboxOverride("hover", style);
			button.AddThemeStyleboxOverride("pressed", new StyleBoxFlat { BgColor = new Color("49351f") });
			button.AddThemeFontSizeOverride("font_size", 16);
			button.Pressed += action;
			row.AddChild(button);
			return button;
		}

		AddOrderButton(Tr("Cancel"), "80502d", CancelTouchOrder);
		orderConfirm = AddOrderButton("", "285e4c", ConfirmTouchOrder);
	}

	private void ShowTouchOrder(string hint, string confirm = null, Tile target = null, string opponent = null) {
		if (orderBar == null) CreateOrderBar();
		orderUnit = CurrentlySelectedUnit;
		orderOrigin = orderUnit.location;
		orderTarget = target;
		string title = orderGroup == null ? orderUnit.GetDisplayName() : TrFormat("Move together ({0})", orderGroup.Count);
		orderHint.Text = (opponent ?? title) + "\n" + hint;
		orderConfirm.Text = confirm ?? "";
		orderConfirm.Visible = target != null;
		orderBar.Show();
		orderBar.ResetSize();
	}

	private bool TouchOrderValid() => orderUnit == CurrentlySelectedUnit && orderUnit.location == orderOrigin
		&& (orderGroup == null || orderGroup.Ready(controller))
		&& orderUnit.owner == controller && orderUnit.hitPointsRemaining > 0
		&& orderUnit.CanBeActive() && CurrentState == GameState.PlayerTurn && !HasVisibleModal();

	private void ClearTouchOrder() {
		orderBar?.Hide();
		orderUnit = null;
		orderGroup = null;
		orderTarget = orderOrigin = null;
	}

	private void CancelTouchOrder() {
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
		bool valid = TouchOrderValid();
		if (move?.intent is Intent.Fight or Intent.WarDeclaration)
			valid = valid && orderUnit.AttackIntentAt(target) == move.intent;
		CancelTouchOrder();
		if (!valid) return;
		if (group != null && move?.destinationTile == target)
			new MsgMoveGroup(controller, group, move.path).send();
		else if (move?.destinationTile == target)
			ResolveMovement(move);
		else if (mission?.mouseTile == target)
			ResolveMission(mission, target);
	}

	// Touch has no hover. Keep the route visible until a second tap on the
	// same square or an explicit confirmation, even while panning or zooming.
	private void PreviewTouchOrder(Tile tile, bool confirmRepeatedTap = true) {
		if (orderUnit != null && !TouchOrderValid()) {
			CancelTouchOrder();
			return;
		}
		if (confirmRepeatedTap && tile == orderTarget) {
			ConfirmTouchOrder();
			return;
		}
		if (bombardInfo != null) {
			bombardInfo.mouseTile = tile;
			if (bombardInfo.CanTarget(tile))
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
		if (gotoInfo.intent is Intent.Fight or Intent.WarDeclaration) {
			var preview = CurrentlySelectedUnit.PreviewAttack(tile);
			if (preview == null) {
				ShowTouchOrder(Tr(CurrentlySelectedUnit.CanAttackThisTurn() ? "Cannot attack this target" : "Already attacked this turn"));
				return;
			}
			string opponent = null;
			if (IsMapUnitValid(preview.Defender)) {
				var defender = preview.Defender;
				opponent = defender.GetDisplayName();
				if (defender.IsCombatUnit())
					opponent += "  ·  " + TrFormat("HP {0}/{1}", defender.CombatHitPoints(), defender.CombatMaxHitPoints());
			}
			string forecast = preview.WinChance is double chance
				? TrFormat("Victory chance: {0}", chance switch {
					> 0 and < 0.01 => "< 1%",
					> 0.99 and < 1 => "> 99%",
					_ => $"{System.Math.Round(chance * 100)}%"
				})
				: Tr("No combat defender");
			if (gotoInfo.intent == Intent.WarDeclaration)
				forecast += "\n" + Tr("Requires declaring war");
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

	private string MissionName() => Tr(C7Action.ToTooltip(C7Action.ToActionString(bombardInfo.mission)) ?? "Bombard");

	private void TouchSelectTile(Tile tile, Vector2 position) {
		var units = tile.unitsOnTile.Where(u => u.owner == controller && !u.IsInArmy()).ToList();
		if (units.Count > 1 || (units.Count == 1 && (!units[0].CanBeActive() || units[0].IsOnSentry))) {
			new TouchUnitMenu(this, tile, units).Open(position);
		} else if (units.Count == 1 && units[0] == CurrentlySelectedUnit) {
			unitSelector.ClearSelection();
		} else if (units.Count == 1) {
			SelectUnit(units[0], position);
		} else if (tile.cityAtTile?.owner != controller && IsMapUnitValid(CurrentlySelectedUnit)
				&& CurrentlySelectedUnit.CanBeActive() && CurrentlySelectedUnit.unitType.actions.Contains(UnitAction.Goto)) {
			PreviewTouchOrder(tile);
		}
	}
}
