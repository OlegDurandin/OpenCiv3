using System;
using Godot;

// Keep the artwork at its original coordinates. Only layouts with room to
// scroll should grow their rows. Fixed panels get extra hit area instead.
internal static class TouchUI {
	internal static bool Enabled => OS.HasFeature("ios") && !Engine.IsEditorHint();
	private const string RowHeight = "touch_row_height";

	internal static void SetRowHeight(ScrollContainer list, int height) => list.SetMeta(RowHeight, height);

	// Only invoked for presses that the GUI declined. A narrow miss must
	// neither activate a neighbouring command nor issue a map order.
	internal static bool NearButton(Viewport viewport, Vector2 point) {
		foreach (var node in viewport.GetTree().GetNodesInGroup("touch_buttons")) {
			if (node is not BaseButton button || !button.IsVisibleInTree() || button.GetViewport() != viewport
					|| button.MouseFilter == Control.MouseFilterEnum.Ignore || button.Size.X <= 0 || button.Size.Y <= 0) continue;
			var bounds = button.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, button.Size);
			if (!bounds.Grow(7).HasPoint(point)) continue;
			bool clipped = false;
			for (var parent = button.GetParent() as Control; parent != null; parent = parent.GetParent() as Control) {
				if (parent.ClipContents && !(parent.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, parent.Size)).HasPoint(point)) {
					clipped = true;
					break;
				}
			}
			if (!clipped) return true;
		}
		return false;
	}

	internal static void Configure(Node node) {
		if (node is BaseButton) node.AddToGroup("touch_buttons");
		switch (node) {
			case PopupMenu popup:
				popup.AddThemeConstantOverride("v_separation", 20);
				return;
			case Tree tree:
				if (!tree.HasThemeConstantOverride("v_separation"))
					tree.AddThemeConstantOverride("v_separation", 16);
				return;
			case ItemList list:
				list.AddThemeConstantOverride("v_separation", 16);
				return;
			case ScrollContainer scroll:
				scroll.ScrollDeadzone = 8;
				return;
		}
		if (node is not Control control || control is Godot.Range or LineEdit or TextEdit
				|| control.MouseFilter == Control.MouseFilterEnum.Ignore) return;
		for (Node parent = control.GetParent(); parent is Control; parent = parent.GetParent()) {
			if (parent is Godot.Range or Tree or ItemList or TextEdit) return;
			if (parent is not ScrollContainer scroller) continue;
			// A Stop on the row or an intermediate panel swallows the swipe.
			// Let Godot cancel the button when scrolling begins.
			control.MouseFilter = Control.MouseFilterEnum.Pass;
			if (control is BaseButton && control.GetParent() is BoxContainer) {
				Vector2 min = control.CustomMinimumSize;
				if (scroller.VerticalScrollMode != ScrollContainer.ScrollMode.Disabled)
					min.Y = Mathf.Max(scroller.GetMeta(RowHeight, 38).AsInt32(), min.Y);
				else if (scroller.HorizontalScrollMode != ScrollContainer.ScrollMode.Disabled)
					min.X = Mathf.Max(40, min.X);
				control.CustomMinimumSize = min;
			}
			return;
		}
	}

	internal static bool Contains(Control control, Vector2 point) {
		var bounds = new Rect2(Vector2.Zero, control.Size);
		if (bounds.HasPoint(point)) return true;
		if (!Enabled || control.Size.X <= 0 || control.Size.Y <= 0 || control.GetParent() is not Control parent)
			return false;
		Vector2 padding = ((new Vector2(44, 44) - control.Size) / 2).Max(Vector2.Zero);
		if (!new Rect2(-padding, control.Size + padding * 2).HasPoint(point)) return false;
		// In dense rows the nearest edge wins. Never steal a direct hit on
		// a neighboring control, even if it is disabled.
		Vector2 local = control.GetTransform() * point;
		float distance = local.DistanceSquaredTo(local.Clamp(control.Position, control.Position + control.Size));
		foreach (var child in parent.GetChildren()) {
			if (child is not Control other || other == control || !other.Visible
					|| other.MouseFilter == Control.MouseFilterEnum.Ignore
					|| other is not (BaseButton or Godot.Range or LineEdit or ScrollContainer or Tree)) continue;
			if (local.DistanceSquaredTo(local.Clamp(other.Position, other.Position + other.Size)) < distance)
				return false;
		}
		return true;
	}

	// Tree selection fires on press. Defer changes to a trade until release
	// so a finger or Pencil can start a drag on any line without buying it.
	internal static void TradeTaps(Tree tree, Action<TreeItem, bool> activate) {
		var tap = new ListTap();
		TreeItem pressed = null;
		tree.GuiInput += input => {
			if (input is InputEventMouseMotion motion) {
				tap.Move(motion.Position.X, motion.Position.Y);
			} else if (input is InputEventMouseButton click && click.ButtonIndex is MouseButton.Left or MouseButton.Right) {
				var pos = click.Position;
				var item = tree.GetItemAtPosition(pos);
				if (click.Pressed) {
					pressed = item;
					tap.Begin(pos.X, pos.Y, Time.GetTicksMsec());
				} else {
					var result = tap.End(pos.X, pos.Y, Time.GetTicksMsec(), click.Canceled || item == null || item != pressed);
					pressed = null;
					tree.DeselectAll();
					if (result != ListTap.Command.None)
						activate(item, result == ListTap.Command.Hold || click.ButtonIndex == MouseButton.Right);
				}
			} else if (input is InputEventScreenTouch { Canceled: true } || input is InputEventScreenDrag) {
				if (input is InputEventScreenDrag drag) tap.Move(drag.Position.X, drag.Position.Y);
				else pressed = null;
			}
		};
	}
}
