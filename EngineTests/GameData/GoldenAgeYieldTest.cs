using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civilopedia (GCON_Golden_Age): during a golden age every worked tile
// produces one more shield and/or commerce, "provided it already produced at
// least one".
public class GoldenAgeYieldTest : MapBase {
	private const int Turn = 10;

	private (Tile tile, Player player) MakeTile(int shields, int commerce, bool inGoldenAge) {
		EngineStorage.InitializeGameDataForTests(new C7GameData.GameData() { rules = new Rules(), turn = Turn });
		Player player = MakeTestPlayer([]);
		player.government = new Government();
		player.goldenAgeEnds = inGoldenAge ? Turn + 5 : -1;
		Tile tile = new(ID.None("")) {
			baseTerrainType = new() { Key = "plains" },
			overlayTerrainType = new() {
				Key = "plains",
				movementCost = 1,
				baseShieldProduction = shields,
				baseCommerceProduction = commerce,
			},
		};
		return (tile, player);
	}

	[Theory]
	[InlineData(1, 2)]
	[InlineData(2, 3)]
	[InlineData(0, 0)]
	public void ShieldsGrowOnlyWhereTheTileAlreadyMakesShields(int shields, int expected) {
		(Tile tile, Player player) = MakeTile(shields, 0, inGoldenAge: true);
		Assert.Equal(expected, tile.ProductionYield(player).yield);
	}

	[Theory]
	[InlineData(1, 2)]
	[InlineData(0, 0)]
	public void CommerceGrowsOnlyWhereTheTileAlreadyMakesCommerce(int commerce, int expected) {
		(Tile tile, Player player) = MakeTile(0, commerce, inGoldenAge: true);
		Assert.Equal(expected, tile.CommerceYield(player).yield);
	}

	[Fact]
	public void NoBonusOutsideAGoldenAge() {
		(Tile tile, Player player) = MakeTile(1, 1, inGoldenAge: false);
		Assert.Equal(1, tile.ProductionYield(player).yield);
		Assert.Equal(1, tile.CommerceYield(player).yield);
	}
}
