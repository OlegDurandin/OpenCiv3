internal sealed class ListTap {
	internal enum Command { None, Tap, Hold }
	private float startX, startY;
	private ulong startTime;
	private bool active;

	internal void Begin(float x, float y, ulong time) {
		(startX, startY, startTime, active) = (x, y, time, true);
	}

	internal void Move(float x, float y) {
		float dx = x - startX, dy = y - startY;
		if (dx * dx + dy * dy > 64) active = false;
	}

	internal Command End(float x, float y, ulong time, bool canceled) {
		Move(x, y);
		bool valid = active && !canceled;
		active = false;
		if (!valid) return Command.None;
		return time - startTime >= 500 ? Command.Hold : Command.Tap;
	}
}
