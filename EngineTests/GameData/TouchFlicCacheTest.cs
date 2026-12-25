using ConvertCiv3Media;
using Xunit;

public class TouchFlicCacheTest {
	private static Flic Decode(string path) => new() {
		Width = 128, Height = 64,
		Images = new byte[8, path == "large" ? 6 : 1][]
	};

	private const long Size = 128 * 64 * 8 + 256 * 3;

	[Fact]
	public void NewDirectionReusesTheSourceAndProtectsItFromEviction() {
		var cache = new TouchFlicCache(2 * Size);
		var walk = cache.Load("walk", Decode);
		var attack = cache.Load("attack", Decode);
		Assert.Same(walk, cache.Load("walk", Decode));
		cache.Load("worker", Decode);
		Assert.Equal(2 * Size, cache.Bytes);
		Assert.Same(walk, cache.Load("walk", Decode));
		Assert.NotSame(attack, cache.Load("attack", Decode));
	}

	[Fact]
	public void OversizedFilesBypassTheCacheAndScenarioChangesDiscardOldArt() {
		var cache = new TouchFlicCache(Size);
		var walk = cache.Load("walk", Decode);
		Assert.NotSame(cache.Load("large", Decode), cache.Load("large", Decode));
		Assert.Equal(Size, cache.Bytes);
		Assert.Same(walk, cache.Load("walk", Decode));
		cache.Clear();
		Assert.Equal(0, cache.Bytes);
		Assert.NotSame(walk, cache.Load("walk", Decode));
	}
}
