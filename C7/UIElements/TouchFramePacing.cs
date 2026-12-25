using System;

// The game owns the cap only while its scene is active. Zero means uncapped.
internal sealed class TouchFramePacing(int normalLimit, Action<int> setLimit) {
	private const double IdleSeconds = 3;
	private int current = normalLimit;
	private bool saving;
	private double quiet;
	internal bool Resting => saving && quiet >= IdleSeconds;

	private void Apply(int target) {
		int limit = normalLimit > 0 && target > 0 ? Math.Min(normalLimit, target) : target;
		if (current == limit) return;
		current = limit;
		setLimit(limit);
	}

	internal void SetBatterySaver(bool enabled) {
		saving = enabled;
		Wake();
	}

	internal void Restore() => Apply(normalLimit);

	internal void Wake() {
		quiet = 0;
		Apply(saving ? 30 : normalLimit);
	}

	internal void Update(double delta, bool busy) {
		if (busy) {
			Wake();
			return;
		}
		if (quiet >= IdleSeconds) return;
		quiet += delta;
		if (quiet >= IdleSeconds) Apply(saving ? 15 : 30);
	}
}
