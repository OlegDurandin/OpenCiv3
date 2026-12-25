using System.Collections.Generic;
using System.Numerics;
using System;

namespace C7.Map;

// A touch only becomes a command on release. Once the gesture moves the
// camera or gains a second contact it can never issue an order.
internal sealed class MapGesture {
	internal enum Command { None, Tap, Context, Preview }
	internal readonly record struct Motion(Vector2 Pan, Vector2 Anchor, float Scale);
	private const float Slop = 10;
	private const float LiftSlop = 6;
	private const ulong HoldMs = 500;
	private const ulong RouteHoldMs = 300;
	private const float RouteEdgeWidth = 56;
	private const float RouteScrollSpeed = 460;
	private readonly Dictionary<int, Vector2> contacts = new();
	private ulong startTime;
	private bool moved;
	private bool canRoute;
	internal bool IsRouting { get; private set; }
	internal bool HasContacts => contacts.Count != 0;
	internal Vector2 RoutePoint { get; private set; }
	internal Vector2 TapStart { get; private set; }

	// A tile is a diamond. Keep the current aim through a small wobble
	// across an edge, reducing the margin when zoomed far out.
	internal static Vector2? RetainRouteAim(Vector2 offset, Vector2 halfSize) {
		if (halfSize.X <= 0 || halfSize.Y <= 0) return null;
		float radius = Math.Abs(offset.X) / halfSize.X + Math.Abs(offset.Y) / halfSize.Y;
		if (radius > 1 + Math.Min(0.18f, 4 / halfSize.Y)) return null;
		// Project the reticle just inside the selected edge in the lens.
		return radius > 0.9f ? offset * (0.9f / radius) : offset;
	}

	// A stationary finger keeps scrolling. Ease in at the inner edge and
	// limit diagonal speed and long frames after a costly route calculation.
	internal Vector2 RouteScroll(Vector2 viewportSize, double delta) {
		if (!IsRouting || RoutePoint.X < 0 || RoutePoint.Y < 0 ||
				RoutePoint.X > viewportSize.X || RoutePoint.Y > viewportSize.Y) return Vector2.Zero;
		static float Axis(float position, float size) =>
			Math.Max(0, 1 - (size - position) / RouteEdgeWidth) - Math.Max(0, 1 - position / RouteEdgeWidth);
		var direction = new Vector2(Axis(RoutePoint.X, viewportSize.X), Axis(RoutePoint.Y, viewportSize.Y));
		if (direction.LengthSquared() > 1) direction = Vector2.Normalize(direction);
		return direction * (RouteScrollSpeed * (float)Math.Clamp(delta, 0, 0.05));
	}

	internal bool Owns(int id) => contacts.ContainsKey(id);
	internal void Cancel() {
		contacts.Clear();
		IsRouting = false;
	}

	internal void Begin(int id, Vector2 point, ulong time, bool canRoute = false) {
		IsRouting = false;
		if (contacts.Count == 0) {
			TapStart = point;
			this.canRoute = canRoute;
			startTime = time;
			moved = false;
		} else {
			moved = true;
		}
		contacts[id] = point;
	}

	internal Motion? Drag(int id, Vector2 point, ulong time = 0) {
		if (!contacts.TryGetValue(id, out var from))
			return null;
		// Keep the initial point until cumulative travel exceeds tap slop.
		if (!moved && Vector2.DistanceSquared(from, point) <= Slop * Slop)
			return null;
		if (!moved)
			IsRouting = canRoute && time >= startTime + RouteHoldMs;
		moved = true;
		contacts[id] = point;
		if (IsRouting) {
			RoutePoint = point;
			return null;
		}
		if (contacts.Count == 1)
			return new Motion(from - point, point, 1);
		if (contacts.Count == 2) {
			foreach (var pair in contacts) {
				if (pair.Key == id) continue;
				var other = pair.Value;
				float before = Vector2.Distance(from, other);
				float after = Vector2.Distance(point, other);
				return new Motion((from - point) / 2, (point + other) / 2,
					before > Slop && after > Slop ? after / before : 1);
			}
		}
		return null;
	}

	internal Command End(int id, Vector2 point, ulong time, bool canceled) {
		if (!contacts.Remove(id, out var from)) return Command.None;
		if (IsRouting) {
			IsRouting = false;
			// A small shift as the finger lifts must not replace the visible
			// preview. Still accept a final drag delivered with the release.
			if (!canceled && Vector2.DistanceSquared(RoutePoint, point) > LiftSlop * LiftSlop)
				RoutePoint = point;
			return canceled ? Command.None : Command.Preview;
		}
		if (canceled || moved
				|| Vector2.DistanceSquared(from, point) > Slop * Slop)
			return Command.None;
		return time - startTime >= HoldMs ? Command.Context : Command.Tap;
	}
}
