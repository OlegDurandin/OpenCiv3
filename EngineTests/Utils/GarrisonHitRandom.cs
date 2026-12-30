namespace EngineTests.Utils;

// Force the unit branch of an ordinary city raid and successful attack
// rounds. Other decisions use a reproducible stream.
internal sealed class GarrisonHitRandom() : System.Random(123456) {
	public override int Next(int maxValue) => maxValue is 4 or 5 or 6 ? 2 : base.Next(maxValue);
	public override double NextDouble() => 0;
}
