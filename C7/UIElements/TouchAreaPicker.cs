using C7Engine.Pathing;
using C7GameData;
using Godot;
using System.Collections.Generic;
using System.Linq;
using static Localization;

public partial class TouchAreaPicker : Control {
	private readonly Game game;
	private readonly Label hint;
	private int finger = -1;
	private Vector2 start, end;

	internal TouchAreaPicker(Game game) {
		this.game = game;
		AddToGroup("touch_order_menu");
		MouseFilter = MouseFilterEnum.Stop;
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		var bar = new HBoxContainer { Position = new(12, 12) };
		AddChild(bar);
		var cancel = new Button { Text = Tr("Cancel"), CustomMinimumSize = new(112, 50) };
		cancel.Pressed += QueueFree;
		bar.AddChild(cancel);
		hint = new Label { Text = Tr("Drag a box around ready units") };
		hint.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color("30270dee"),
			ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 12, ContentMarginBottom = 12 });
		bar.AddChild(hint);
	}

	public override void _GuiInput(InputEvent input) {
		if (input is InputEventScreenDrag drag && drag.Index == finger) {
			end = drag.Position;
			QueueRedraw();
		}
		if (input is not InputEventScreenTouch touch) return;
		AcceptEvent();
		if (touch.Pressed && !touch.Canceled) {
			if (finger >= 0) { finger = -1; QueueRedraw(); return; }
			finger = touch.Index;
			start = end = touch.Position;
			return;
		}
		if (touch.Index != finger) return;
		finger = -1;
		QueueRedraw();
		if (touch.Canceled || !game.CanInspectMap || start.DistanceTo(touch.Position) < 12) return;
		var box = new Rect2(start, touch.Position - start).Abs();
		var map = game.TouchMap;
		bool Inside(MapUnit u) {
			var p = map.screenLocationOfTile(u.location);
			return TouchSquad.InRange(p.X, box.Position.X, box.End.X, map.wrapHorizontally ? map.mapWidth * map.scaledCellSize.X : 0)
				&& TouchSquad.InRange(p.Y, box.Position.Y, box.End.Y, map.wrapVertically ? map.mapHeight * map.scaledCellSize.Y : 0);
		}
		var units = game.controller.units.Where(u => GroupMove.Eligible(u) && Inside(u)).ToArray();
		if (units.Length == 0) {
			hint.Text = Tr("No ready units. Draw another box.");
			return;
		}
		QueueFree();
		if (units.Length == 1) game.SelectUnit(units[0]);
		else TouchForcesMenu.OpenArea(game, units);
	}

	public override void _Draw() {
		if (finger < 0) return;
		var box = new Rect2(start, end - start).Abs();
		DrawRect(box, new Color("73dec540"));
		DrawRect(box, new Color("ffda84"), false, 3);
	}
}

public partial class TouchForcesMenu {
	internal static void OpenArea(Game game, MapUnit[] units) {
		var menu = new TouchForcesMenu(game, TouchRoster.Filter.All, 0);
		var origins = units.ToDictionary(u => u, u => u.location);
		var chosen = units.ToHashSet();
		void Pick(int offset = 0) {
			menu.rows.Clear();
			void Filter(string label, IEnumerable<MapUnit> source) {
				var matches = source.ToArray();
				if (matches.Length == 0) return;
				menu.rows.Add(new Row($"{label} · {matches.Length}", () => {
					chosen = matches.ToHashSet();
					Pick();
				}, chosen.SetEquals(matches)));
			}
			Filter(Localization.Tr("Select all"), units);
			Filter(Localization.Tr("Military"), units.Where(u => TouchSquad.Matches(u, TouchSquad.Filter.Military)));
			Filter(Localization.Tr("Workers"), units.Where(u => u.unitType.isWorker));
			Filter(Localization.Tr("Fleet"), units.Where(u => u.IsWaterUnit()));
			foreach (var unit in units) {
				var tile = origins[unit];
				menu.rows.Add(new Row($"{unit.GetDisplayName()}   ({tile.XCoordinate}, {tile.YCoordinate})", () => {
					if (!chosen.Add(unit)) chosen.Remove(unit);
					Pick(menu.Offset);
				}, chosen.Contains(unit), Unit: unit));
			}
			menu.Page(TrFormat("Selected units · {0}/{1}", chosen.Count, units.Length), menu.CloseAndDelete,
				Localization.Tr("Group orders"), chosen.Count == 0 ? null : Orders, Localization.Tr("Clear selection"), () => { chosen.Clear(); Pick(); }, offset);
		}
		void Orders() {
			var members = chosen.ToArray();
			var snapshot = members.Select(u => (u, origins[u])).ToArray();
			var origin = snapshot[0].Item2;
			menu.rows.Clear();
			if (snapshot.All(m => m.Item2 == origin && m.u.IsWaterUnit() == members[0].IsWaterUnit()))
				menu.rows.Add(new Row(Localization.Tr("Move"), () => {
					if (snapshot.Any(m => m.u.location != origin || !GroupMove.Eligible(m.u))) return;
					menu.CloseAndDelete();
					if (members.Length == 1) {
						game.SelectUnit(members[0]);
						game.StartTouchMove(members[0]);
					}
					else game.BeginGroupMove(members);
				}));
			foreach (var action in new[] { UnitAction.Hold, UnitAction.Fortify, UnitAction.Sentry, UnitAction.SentryEnemyOnly, UnitAction.Automate }) {
				if (members.Length < 2 || !members.All(u => TouchSquad.Supports(u, action))) continue;
				string label = Localization.Tr(action == UnitAction.SentryEnemyOnly ? "Sentry Enemy Only" : action.ToString());
				menu.rows.Add(new Row(label, () => menu.Submit(origin, TrFormat("Group order: {0} ({1})", label, members.Length),
					data => data.turn == menu.turn && TouchSquad.ApplyArea(menu.owner, snapshot, action))));
			}
			menu.Page(TrFormat("Selected units · {0}/{1}", chosen.Count, units.Length), () => Pick());
		}
		Pick();
	}
}
