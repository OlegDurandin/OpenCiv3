using C7GameData;
using Godot;
using System.Linq;
using System.Runtime.InteropServices;
using static Localization;

// Values returned by OpenCiv3PencilAction in the iPad scene delegate.
internal enum PencilAction { None, CancelPreview, InspectTile, InspectUnit }

// The stylus reports its own position, independent of Godot's mouse pointer.
// Keep polling while the order toolbar is hidden (including in Science).
public partial class TouchPencil : Label {
	private readonly Game game;
	private readonly UnitButtons orders;
	private readonly Control[] hud;
	private nint actions;
	private object target;
	private MapUnit selected;
	private readonly StyleBoxFlat panel;
	private int occupants;
	private double elapsed;
	private ulong lastContact;

	public TouchPencil(Game game) {
		this.game = game;
		var controls = game.GetNode<Control>("CanvasLayer/Control");
		orders = controls.GetNode<UnitButtons>("UnitButtons");
		hud = controls.FindChildren("*", "Control", true, false).OfType<Control>()
			// The order bar already covers its visible children. Clipped rows
			// in its scroller can otherwise block hover far beyond the bar.
			.Where(c => !orders.IsAncestorOf(c) && c is (BaseButton or TextureRect or UnitButtons or MapNavigation)).ToArray();
		Name = "PencilHint";
		MouseFilter = MouseFilterEnum.Ignore;
		AutowrapMode = TextServer.AutowrapMode.WordSmart;
		Size = new Vector2(365, 1);
		MaxLinesVisible = 12;
		TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
		panel = TemporaryPopup.InfoStyleBox();
		panel.BgColor = new Color("fff1cd");
		panel.BorderColor = new Color("796337");
		panel.SetContentMarginAll(10);
		AddThemeStyleboxOverride("normal", panel);
		AddThemeColorOverride("font_color", new Color("352712"));
		AddThemeFontSizeOverride("font_size", 15);
		Hide();
		if (OS.HasFeature("ios")) {
			NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "OpenCiv3PencilAction", out actions);
			orders.ReadPencil(actions, out _); // Discard gestures from the loading screen.
		}
	}

	public override void _Input(InputEvent input) {
		if (input is InputEventScreenTouch or InputEventScreenDrag) {
			lastContact = Time.GetTicksMsec();
			Dismiss();
		}
	}

	private void Dismiss() {
		target = null;
		Hide();
	}

	private bool OverMap(Vector2 point) => GetViewportRect().HasPoint(point)
		&& !hud.Any(c => IsInstanceValid(c) && c.IsVisibleInTree() && c.GetGlobalRect().HasPoint(point));

	public override void _Process(double delta) {
		var action = (PencilAction)orders.ReadPencil(actions, out var location);
		if (action != PencilAction.None) {
			game.FramePacing?.Wake();
			Dismiss();
			if (action != PencilAction.InspectTile || OverMap(location)) game.PencilGesture(action, location);
			return;
		}
		elapsed += delta;
		if (elapsed < 0.08) return;
		elapsed = 0;
		if (Time.GetTicksMsec() - lastContact < 200 || !orders.TryPencilPosition(out var point)
				|| GetTree().HasGroup("touch_order_menu")) {
			Dismiss();
			return;
		}
		game.FramePacing?.Wake();
		object next = game.PencilTarget(point, OverMap(point));
		if (next == null) {
			Dismiss();
			return;
		}
		int count = next is Tile hovered && game.controller.tileKnowledge.isActiveTile(hovered)
			? hovered.unitsOnTile.Count : 0;
		if (target != next || selected != game.CurrentlySelectedUnit || occupants != count) {
			target = next;
			occupants = count;
			selected = game.CurrentlySelectedUnit;
			Hide();
			return; // Wait for a stable target before calculating combat odds.
		}
		if (!Visible) {
			bool danger = false;
			Text = next is TechBox tech ? tech.PencilSummary : game.PencilTileSummary((Tile)next, out danger);
			panel.BorderColor = new Color(danger ? "a02716" : "796337");
			panel.SetBorderWidthAll(danger ? 3 : 1);
			panel.BgColor = new Color(danger ? "ffe0ca" : "fff1cd");
			AddThemeColorOverride("font_color", new Color(danger ? "781c10" : "352712"));
			Show();
			// A wrapping Label outside a Container has no intrinsic height
			// when ellipsis is enabled. Measure after assigning its width.
			int lines = Mathf.Clamp(GetLineCount(), 1, MaxLinesVisible);
			Size = new Vector2(Size.X, lines * GetLineHeight() + (lines - 1) * GetThemeConstant("line_spacing") + 22);
		}
		float y = point.Y - Size.Y - 36;
		if (y < 10) y = point.Y + 36;
		GlobalPosition = new Vector2(point.X - Size.X / 2, y).Clamp(Vector2.One * 10, GetViewportRect().Size - Size - Vector2.One * 10);
	}
}

public partial class Game {
	internal object PencilTarget(Vector2 point, bool overMap) {
		if (advisor.scienceAdvisor.PlanOpen) return null;
		if (advisor.scienceAdvisor.IsVisibleInTree() && !popupOverlay.Visible && !interactablePopUpController.Visible
				&& !preferences.Visible && !diplomacy.Visible && !gameViews.Visible && !cityScreen.Visible && !FileDialog.Visible) {
			foreach (var node in GetTree().GetNodesInGroup("pencil_tech")) {
				if (node is not TechBox box || !box.IsVisibleInTree() || !box.GetGlobalRect().HasPoint(point)) continue;
				for (Control parent = box.GetParentControl(); parent != null; parent = parent.GetParentControl())
					if (parent.ClipContents && !parent.GetGlobalRect().HasPoint(point)) return null;
				return box;
			}
			return null;
		}
		// Reading a tile is safe while picking an order destination. Gestures
		// that open a menu still require CanInspectMap.
		if (!overMap || CurrentState != GameState.PlayerTurn || HasVisibleModal()
				|| mapGesture.HasContacts || mapGesture.IsRouting
				|| (orderBar != null && orderBar.IsVisibleInTree() && orderBar.GetGlobalRect().HasPoint(point))) return null;
		Tile tile = PositionToTile(point);
		return Tile.IsTileValid(tile) && controller.HasExploredTile(tile) ? tile : null;
	}

	private string PencilUnitLine(TouchIntel.Row row) {
		string status = row.Status switch {
			TouchIntel.Relation.Enemy => Tr("Enemy"),
			TouchIntel.Relation.Own => Tr("Your forces"),
			TouchIntel.Relation.Ally => Tr("Ally"),
			TouchIntel.Relation.Unidentified => Tr("Unknown flag"),
			_ => Tr("Peace")
		};
		if (row.Owner != null)
			status += " · " + (row.Owner.isBarbarians ? TrNoun(row.Owner.civilization) : TrName(row.Owner.civilization.name));
		string more = row.Count > 1 ? $" (+{row.Count - 1})" : "";
		return $"{status} — {row.Unit}{more}";
	}

	internal string PencilTileSummary(Tile tile, out bool danger) {
		var rows = TouchIntel.Inspect(controller, tile, CurrentlySelectedUnit);
		danger = rows.Any(r => r.Status == TouchIntel.Relation.Enemy);
		string text = "";
		foreach (var row in rows.Take(3))
			text += PencilUnitLine(row) + "\n";
		if (rows.Length > 3)
			text += $"… +{rows.Skip(3).Sum(r => r.Count)}\n";
		text += TrName(tile.overlayTerrainType.DisplayName);
		if (tile.Resource != null && tile.Resource != C7GameData.Resource.NONE && controller.KnowsAboutResource(tile.Resource))
			text += "  ·  " + TrName(tile.Resource.Name);
		text += "\n" + TrFormat("Food: {0}", tile.FoodYield(controller).baseYield)
			+ "    " + TrFormat("Shields: {0}", tile.ProductionYield(controller).baseYield)
			+ "    " + TrFormat("Commerce: {0}", tile.CommerceYield(controller).baseYield);
		var unit = CurrentlySelectedUnit;
		if (MapUnit.IsMapUnitValid(unit) && unit.owner == controller && unit.PreviewAttack(tile) is { } preview) {
			var (opponent, forecast) = FormatAttackPreview(preview, unit.AttackIntentAt(tile) == MapUnit.Intent.WarDeclaration);
			if (opponent != null && preview.Defender.NationalityVisibleTo(controller)) {
				// The defender is usually named in the heading already.
				if (rows.Any(r => r.Owner == preview.Defender.owner && r.Unit == preview.Defender.GetDisplayName())) {
					if (preview.Defender.IsCombatUnit())
						text += "\n" + TrFormat("HP {0}/{1}", preview.Defender.CombatHitPoints(), preview.Defender.CombatMaxHitPoints());
				} else text += "\n" + opponent;
			}
			text += "\n" + forecast;
		}
		return text;
	}

	internal void PencilGesture(PencilAction action, Vector2 point) {
		if (CurrentState != GameState.PlayerTurn || HasVisibleModal() || GetTree().HasGroup("touch_order_menu")) return;
		if (action == PencilAction.CancelPreview) {
			mapGesture.Cancel();
			if (rallyCity != null) CancelRallyPoint();
			else if (!TouchMapIdle) CancelTouchOrder();
			return;
		}
		if (!CanInspectMap) return;
		if (action == PencilAction.InspectUnit) ShowTouchUnitDetails(GetViewport().GetVisibleRect().Size);
		else if (action == PencilAction.InspectTile && PencilTarget(point, true) is Tile tile && controller.tileKnowledge.isActiveTile(tile))
			HandleRightClickOnTile(tile, new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Right });
	}
}
