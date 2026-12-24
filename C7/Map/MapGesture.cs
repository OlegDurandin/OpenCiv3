using System.Collections.Generic;
using System.Numerics;

namespace C7.Map;

// A touch only becomes a command on release. Once the gesture moves the
// camera or gains a second contact it can never issue an order.
internal sealed class MapGesture {
	internal enum Command { None, Tap, Context }
	internal readonly record struct Motion(Vector2 Pan, Vector2 Anchor, float Scale);
	private const float Slop = 10;
	private const ulong HoldMs = 500;
	private readonly Dictionary<int, Vector2> contacts = new();
	private ulong startTime;
	private bool moved;

	internal bool Owns(int id) => contacts.ContainsKey(id);
	internal void Cancel() => contacts.Clear();

	internal void Begin(int id, Vector2 point, ulong time) {
		if (contacts.Count == 0) {
			startTime = time;
			moved = false;
		} else {
			moved = true;
		}
		contacts[id] = point;
	}

	internal Motion? Drag(int id, Vector2 point) {
		if (!contacts.TryGetValue(id, out var from))
			return null;
		// Keep the initial point until cumulative travel exceeds tap slop.
		if (!moved && Vector2.DistanceSquared(from, point) <= Slop * Slop)
			return null;
		moved = true;
		contacts[id] = point;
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
		if (!contacts.Remove(id, out var from) || canceled || moved
				|| Vector2.DistanceSquared(from, point) > Slop * Slop)
			return Command.None;
		return time - startTime >= HoldMs ? Command.Context : Command.Tap;
	}
}
