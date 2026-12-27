using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3 Commercial civilizations have lower corruption: their optimal number
// of cities, which rank corruption is measured against, is 25% higher.
// See https://forums.civfanatics.com/threads/everything-about-corruption-c3c-edition.76619/
public class CommercialTraitTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player player;

	public CommercialTraitTest(SaveGameFixture fixture) {
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		player = gameData.players.First(p => p.isHuman);
		player.cities.Clear();
		// Despotism has no government bonus to the optimal number of cities.
		player.government = gameData.governments.Find(g => g.corruptionType == Government.CorruptionType.Rampant);
		gameData.map.optimalNumberOfCities = 16;
	}

	private void SetCommercial(bool commercial) {
		if (commercial) {
			player.civilization.traits.Add(Civilization.Trait.Commercial);
		} else {
			player.civilization.traits.Remove(Civilization.Trait.Commercial);
		}
	}

	private float BaseOptimalCities() => 16 * gameData.gameDifficulty.PercentageOfOptimalCities / 100f;

	[Fact]
	public void FractionalOptimalCityCountSurvivesDifficultyAndTraitModifiers() {
		gameData.gameDifficulty.PercentageOfOptimalCities = 85;
		gameData.map.optimalNumberOfCities = 14;
		SetCommercial(true);
		Assert.Equal(14.875f, player.GetAdjustedOptimalCityNumber(gameData), 4);
	}

	[Theory]
	// Connected Republic cities from a standard Conquests map. The rank
	// component is shared by trade and shields outside a celebration.
	[InlineData(8, 10, 11, 5)]
	[InlineData(10, 10, 12, 6)]
	[InlineData(11, 11, 5, 3)]
	[InlineData(15, 16, 5, 4)]
	[InlineData(8, 10, 16, 7)]
	[InlineData(5, 6, 6, 2)]
	[InlineData(5, 6, 10, 3)]
	[InlineData(7, 13, 8, 4)]
	public void RankLossesMatchConquests(int rank, int distance, int gross, int loss) {
		SetCommercial(false);
		player.government = gameData.governments.First(g => g.corruptionType == Government.CorruptionType.Nuisance);
		gameData.map.optimalNumberOfCities = 20;
		gameData.gameDifficulty.PercentageOfOptimalCities = 90;
		float optimum = player.GetAdjustedOptimalCityNumber(gameData);
		Assert.Equal(19.8f, optimum, 4);
		float rate = distance / 50f + City.CalculateRankCorruption(rank, optimum);
		Assert.Equal(loss, new CorruptableValue(gross, rate).corrupt);
	}

	[Fact]
	public void RankPenaltyDoublesAboveTheWholeCityLimit() {
		Assert.Equal(0.5f, City.CalculateRankCorruption(19, 19.8f));
		Assert.Equal(21f / 38, City.CalculateRankCorruption(20, 19.8f));
		Assert.Equal(0f, City.CalculateRankCorruption(0, 0));
	}

	[Theory]
	[InlineData(20, 0, 25)]
	[InlineData(20, 1, 30)]
	[InlineData(20, 2, 35)]
	[InlineData(12, 1, 18)]
	public void EachLocalImprovementAddsAQuarterOfTheMapsOptimalCityCount(int ocn, int improvements, int optimal) {
		SetCommercial(true);
		gameData.gameDifficulty.PercentageOfOptimalCities = 100;
		gameData.map.optimalNumberOfCities = ocn;
		Tile tile = gameData.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any());
		City capital = CityInteractions.BuildCity(tile, player, "Capital");
		// The capital itself loses nothing. Without a palace the first city
		// stands in as the center, and pays for its rank.
		capital.capital = false;
		foreach (var building in gameData.Buildings.Where(b => b.reducesCorruption).Take(improvements)) {
			capital.AddBuilding(building);
		}
		// Isolate the rank component with zero distance to the palace.
		capital.rankIndex = 10;
		capital.celebratingWeLoveTheKingDay = true;
		capital.CalculateCorruption(gameData);
		Assert.Equal(10f / (2 * optimal), capital.corruption, 5);
		Assert.Equal(10f / (2 * (optimal + ocn / 4f)), capital.waste, 5);
	}

	[Fact]
	public void CommercialCivsHaveAQuarterMoreOptimalCities() {
		SetCommercial(true);

		Assert.Equal((int)(BaseOptimalCities() * 1.25f), player.GetAdjustedOptimalCityNumber(gameData));
	}

	[Fact]
	public void OtherCivsDoNot() {
		SetCommercial(false);

		Assert.Equal((int)BaseOptimalCities(), player.GetAdjustedOptimalCityNumber(gameData));
	}
}
