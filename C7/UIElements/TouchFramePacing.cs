using System;

// Reduce idle redraws without slowing orders, scrolling, or the AI's queues.
// Restore the project's own cap (including 0 for uncapped) on exit.
internal sealed class TouchFramePacing(int normalLimit, Action<int> setLimit) {
	private const double IdleSeconds = 3;
	private const int IdleLimit = 30;
	private double quiet;
	private bool throttled;

	internal void Wake() {
		quiet = 0;
		if (!throttled) return;
		throttled = false;
		setLimit(normalLimit);
	}

	internal void Update(double delta, bool busy) {
		if (busy) {
			Wake();
			return;
		}
		if (throttled || normalLimit is > 0 and <= IdleLimit) return;
		quiet += delta;
		if (quiet < IdleSeconds) return;
		throttled = true;
		setLimit(IdleLimit);
	}
}
