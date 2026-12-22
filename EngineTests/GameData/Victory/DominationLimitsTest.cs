using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData.Victory;

// The domination limits come from the rules (the BIQ's scenario properties).
public class DominationLimitsTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;

	public DominationLimitsTest(SaveGameFixture fixture) {
		this.fixture = fixture;
	}

	private DominationVictory Victory(SaveGame save) {
		save.VictoryConditions = new VictoryConditions { AllowDominationVictory = true };
		C7GameData.GameData gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		return gameData.victories.OfType<DominationVictory>().Single();
	}

	[Fact]
	public void TheCiv3RulesetAsksForTwoThirds() {
		Assert.Equal(66, fixture.ruleset.Rules.DominationTerrainPercent);
		Assert.Equal(66, fixture.ruleset.Rules.DominationPopulationPercent);
	}

	[Fact]
	public void TheVictoryUsesTheLimitsOfTheRules() {
		SaveGame save = fixture.saveGame.Clone();
		save.Rules.DominationTerrainPercent = 40;
		save.Rules.DominationPopulationPercent = 55;

		DominationVictory victory = Victory(save);

		Assert.True(victory.HasVictory(new VictoryStatus { DominationArea = 40, DominationPopulation = 55 }));
		Assert.False(victory.HasVictory(new VictoryStatus { DominationArea = 39, DominationPopulation = 55 }));
		Assert.False(victory.HasVictory(new VictoryStatus { DominationArea = 40, DominationPopulation = 54 }));
	}
}
