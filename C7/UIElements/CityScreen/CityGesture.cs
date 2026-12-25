using System.Numerics;

// A swipe may start over a working citizen. Don't commit a tile edit until
// release, even if a drag eventually returns to the original tile.
internal sealed class CityGesture {
	internal enum Command { None, Tap, Previous, Next, Transfer }
	internal int Finger { get; private set; } = -1;
	internal Vector2 Start { get; private set; }
	private bool moved;
	private bool transferring;

	internal void Begin(int finger, Vector2 position) {
		Finger = finger;
		Start = position;
		moved = false;
		transferring = false;
	}

	internal bool HoldResident() => transferring = Finger >= 0 && !moved;

	internal void Move(Vector2 position) {
		moved |= Vector2.DistanceSquared(Start, position) > 10 * 10;
	}

	internal Command End(Vector2 position) {
		if (Finger < 0) return Command.None;
		Move(position);
		Cancel();
		if (transferring) return moved ? Command.Transfer : Command.None;
		if (!moved) return Command.Tap;
		var delta = position - Start;
		if (System.Math.Abs(delta.X) < 72 || System.Math.Abs(delta.X) < 1.6f * System.Math.Abs(delta.Y))
			return Command.None;
		return delta.X < 0 ? Command.Next : Command.Previous;
	}

	internal void Cancel() => Finger = -1;
}
