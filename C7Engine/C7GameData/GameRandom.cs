using System;

namespace C7GameData;

// SplitMix64 keeps the entire gameplay stream in one word. Loading a late
// game takes constant time, without replaying draws or saving runtime internals.
internal sealed class GameRandom : Random {
	public ulong State { get; private set; }

	public GameRandom(ulong state) : base(0) {
		State = state;
	}

	private ulong Draw() {
		unchecked {
			ulong z = State += 0x9E3779B97F4A7C15UL;
			z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
			z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
			return z ^ (z >> 31);
		}
	}

	// Reject the incomplete interval so each possible result is equally likely.
	private ulong Below(ulong bound) {
		if (bound == 0) {
			return 0;
		}
		ulong threshold = unchecked(0UL - bound) % bound;
		ulong value;
		do {
			value = Draw();
		} while (value < threshold);
		return value % bound;
	}

	public override int Next() => (int)Below(int.MaxValue);
	public override int Next(int maxValue) {
		ArgumentOutOfRangeException.ThrowIfNegative(maxValue);
		return (int)Below((ulong)maxValue);
	}

	public override int Next(int minValue, int maxValue) {
		ArgumentOutOfRangeException.ThrowIfGreaterThan(minValue, maxValue);
		return (int)(minValue + (long)Below((ulong)((long)maxValue - minValue)));
	}

	public override long NextInt64() => (long)Below(long.MaxValue);
	public override long NextInt64(long maxValue) {
		ArgumentOutOfRangeException.ThrowIfNegative(maxValue);
		return (long)Below((ulong)maxValue);
	}

	public override long NextInt64(long minValue, long maxValue) {
		ArgumentOutOfRangeException.ThrowIfGreaterThan(minValue, maxValue);
		return unchecked(minValue + (long)Below((ulong)(maxValue - minValue)));
	}

	protected override double Sample() => (Draw() >> 11) * (1.0 / (1UL << 53));
	public override double NextDouble() => Sample();
	public override float NextSingle() => (Draw() >> 40) * (1f / (1 << 24));

	public override void NextBytes(byte[] buffer) {
		ArgumentNullException.ThrowIfNull(buffer);
		NextBytes(buffer.AsSpan());
	}

	public override void NextBytes(Span<byte> buffer) {
		for (int i = 0; i < buffer.Length; i++) {
			buffer[i] = (byte)Draw();
		}
	}
}
