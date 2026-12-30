using System;

namespace C7GameData;

// Native saves use SplitMix64. Imported Conquests saves have their own
// 32-bit gameplay stream, independent of the world generator.
internal sealed class GameRandom : Random {
	public ulong State { get; private set; }
	public bool IsConquests { get; }

	public GameRandom(ulong state, bool conquests = false) : base(0) {
		IsConquests = conquests;
		State = conquests ? unchecked((uint)state) : state;
	}

	private uint ConquestsRoll() {
		uint next = unchecked((uint)State * 1103515245u + 12345u);
		State = next;
		return (next >> 16) & 0x7fff;
	}

	private ulong Draw() {
		unchecked {
			// Wider .NET requests have no single-roll equivalent in Civ3.
			if (IsConquests) {
				ulong bits = ConquestsRoll();
				for (int i = 0; i < 4; i++)
					bits = (bits << 15) | ConquestsRoll();
				return bits;
			}
			ulong z = State += 0x9E3779B97F4A7C15UL;
			z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
			z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
			return z ^ (z >> 31);
		}
	}

	// Conquests scales one 15-bit roll for a 16-bit bound. Native draws
	// reject the incomplete interval to avoid modulo bias.
	private ulong Below(ulong bound) {
		if (bound == 0) {
			return 0;
		}
		if (IsConquests && bound <= ushort.MaxValue)
			return (ConquestsRoll() * bound) >> 15;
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

	protected override double Sample() => IsConquests ? ConquestsRoll() / 32768.0 : (Draw() >> 11) * (1.0 / (1UL << 53));
	public override double NextDouble() => Sample();
	public override float NextSingle() => IsConquests ? (float)Sample() : (Draw() >> 40) * (1f / (1 << 24));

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
