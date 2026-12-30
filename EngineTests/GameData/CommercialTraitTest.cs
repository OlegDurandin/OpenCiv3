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

	private int BaseOptimalCities() => gameData.map.optimalNumberOfCities * gameData.gameDifficulty.PercentageOfOptimalCities / 100;

	[Fact]
	public void WholeCommercialBonusPrecedesPersonalDifficulty() {
		gameData.gameDifficulty.PercentageOfOptimalCities = 85;
		gameData.map.optimalNumberOfCities = 14;
		SetCommercial(true);
		Assert.Equal(14, player.GetAdjustedOptimalCityNumber(gameData));
	}

	[Theory]
	[InlineData(2, 32)]
	[InlineData(3, 36)]
	[InlineData(4, 40)]
	[InlineData(5, 48)]
	[InlineData(6, 48)]
	public void OnlyAiReceivesTheMapBonusForTheSelectedLevel(int level, int expected) {
		SetCommercial(false);
		gameData.map.optimalNumberOfCities = 32;
		gameData.gameDifficulty = gameData.difficulties[level];
		gameData.gameDifficulty.PercentageOfOptimalCities = 100;
		Assert.Equal(32, player.GetAdjustedOptimalCityNumber(gameData));
		player.isHuman = false;
		player.corruptionDifficultyIndex = level;
		Assert.Equal(expected, player.GetAdjustedOptimalCityNumber(gameData));
	}

	[Theory]
	// Connected cities with one courthouse, no celebration, and 95% losses
	// in the two Napoleonic Europe saves. The map measures 70 by 104.
	[InlineData(true, 6, 7, 10, 1)]
	[InlineData(true, 9, 11, 24, 5)]
	[InlineData(true, 10, 13, 17, 4)]
	[InlineData(false, 4, 5, 32, 3)]
	public void NapoleonicEuropeUsesBothGameAndLeaderDifficulty(bool commercial, int rank, int distance, int gross, int lost) {
		SetCommercial(commercial);
		var type = commercial ? Government.CorruptionType.Problematic : Government.CorruptionType.Nuisance;
		player.government = gameData.governments.First(g => g.corruptionType == type);
		gameData.map.optimalNumberOfCities = 32;
		player.isHuman = false;
		gameData.gameDifficulty = gameData.difficulties[3];
		player.corruptionDifficultyIndex = 2;
		gameData.difficulties[2].PercentageOfOptimalCities = 90;
		int optimum = player.GetAdjustedOptimalCityNumber(gameData);
		Assert.Equal(commercial ? 41 : 36, optimum);
		var factor = new City.CorruptionFactor((distance + 1) / 2, 43, rank, optimum + 8);
		Assert.Equal(lost, CorruptableValue.After(gross, factor.Loss(gross), 95, 0, 8).corrupt);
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
		int optimum = player.GetAdjustedOptimalCityNumber(gameData);
		Assert.Equal(19, optimum);
		Assert.Equal(loss, new City.CorruptionFactor(distance, 50, rank, optimum).Loss(gross));
	}

	[Fact]
	public void RankPenaltyDoublesAboveTheWholeCityLimit() {
		Assert.Equal(0.5f, new City.CorruptionFactor(0, 50, 19, 19).Rate);
		Assert.Equal(21f / 38, new City.CorruptionFactor(0, 50, 20, 19).Rate);
		gameData.map.optimalNumberOfCities = 0;
		Assert.Equal(1, player.GetAdjustedOptimalCityNumber(gameData));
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
		// The minimum distance of two applies before local reductions.
		capital.rankIndex = 10;
		capital.celebratingWeLoveTheKingDay = true;
		capital.CalculateCorruption(gameData);
		float maximum = (gameData.map.numTilesWide + gameData.map.numTilesTall) / 4;
		Assert.Equal((improvements == 0 ? 2 : 1) / maximum + 10f / (2 * optimal), capital.corruption, 5);
		Assert.Equal(1 / maximum + 10f / (2 * (optimal + ocn / 4)), capital.waste, 5);
	}

	[Fact]
	public void CommercialCivsHaveAQuarterMoreOptimalCities() {
		SetCommercial(true);

		Assert.Equal(20 * gameData.gameDifficulty.PercentageOfOptimalCities / 100, player.GetAdjustedOptimalCityNumber(gameData));
	}

	[Fact]
	public void OtherCivsDoNot() {
		SetCommercial(false);

		Assert.Equal(BaseOptimalCities(), player.GetAdjustedOptimalCityNumber(gameData));
	}
}
