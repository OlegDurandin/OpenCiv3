using System;

internal sealed class TouchGold(int current, int maximum) {
	internal int Limit { get; } = Math.Max(0, maximum);
	internal long Amount { get; private set; } = Math.Max(0, current);
	internal bool Valid => Amount <= Limit;
	private bool replace = true;

	// Leave excessive input visible for correction. Never silently change
	// an over-limit bid into a bid for the entire treasury.
	internal void Digit(int digit) {
		long value = replace ? digit : Amount * 10 + digit;
		if (value <= 9999999999L) Amount = value;
		replace = false;
	}

	internal void Erase() {
		Amount /= 10;
		replace = false;
	}

	internal void Choose(long amount) {
		Amount = Math.Clamp(amount, 0, Limit);
		replace = true;
	}
}
