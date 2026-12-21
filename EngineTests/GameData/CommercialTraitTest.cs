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
