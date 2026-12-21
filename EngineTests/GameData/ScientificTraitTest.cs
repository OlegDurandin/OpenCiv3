using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3 Scientific civilizations "gain a bonus civilization advance at the
// start of each new era" (manual, Civilopedia).
public class ScientificTraitTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player player;

	public ScientificTraitTest(SaveGameFixture fixture) {
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		player = gameData.players.First(p => p.isHuman);
		player.cities.Clear();
		player.freeTechsRemaining = 0;
	}

	private void SetScientific(bool scientific) {
		if (scientific) {
			player.civilization.traits.Add(Civilization.Trait.Scientific);
		} else {
			player.civilization.traits.Remove(Civilization.Trait.Scientific);
		}
	}

	// Puts the player in `era` knowing every tech of it but one that is
	// required to advance, and returns that tech.
	private Tech LastTechOfEra(string era) {
		player.eraCivilopediaName = era;
		player.knownTechs.Clear();
		Tech last = gameData.techs.Last(t => t.EraCivilopediaName == era && t.RequiredForEraAdvancement);
		int eraIndex = EraUtils.GetEraIndex(era);
		foreach (Tech t in gameData.techs.Where(t => EraUtils.GetEraIndex(t.EraCivilopediaName) <= eraIndex && t != last)) {
			player.knownTechs.Add(t.id);
		}
		return last;
	}

	[Fact]
	public void ScientificCivsGetAnAdvanceWhenEnteringANewEra() {
		SetScientific(true);
		Tech last = LastTechOfEra(EraUtils.ANCIENT_TIMES_CVLPD);

		player.AcquireTechs(gameData, [last]);

		Assert.Equal(EraUtils.MIDDLE_AGES_CVLPD, player.eraCivilopediaName);
		Assert.Equal(1, player.freeTechsRemaining);
	}

	[Fact]
	public void OtherCivsDoNot() {
		SetScientific(false);
		Tech last = LastTechOfEra(EraUtils.ANCIENT_TIMES_CVLPD);

		player.AcquireTechs(gameData, [last]);

		Assert.Equal(EraUtils.MIDDLE_AGES_CVLPD, player.eraCivilopediaName);
		Assert.Equal(0, player.freeTechsRemaining);
	}

	[Fact]
	public void TheBonusAdvanceCanComeFromTheNewEra() {
		SetScientific(true);
		Tech last = LastTechOfEra(EraUtils.ANCIENT_TIMES_CVLPD);
		player.AcquireTechs(gameData, [last]);

		Tech middleAgesTech = gameData.techs.First(t => t.EraCivilopediaName == EraUtils.MIDDLE_AGES_CVLPD
			&& t.Prerequisites.All(p => player.knownTechs.Contains(p.id)));

		Assert.True(player.ClaimFreeTech(gameData, middleAgesTech));
		Assert.Equal(0, player.freeTechsRemaining);
	}

	[Fact]
	public void NoBonusForTechsLearnedInTheLastEra() {
		SetScientific(true);
		Tech last = LastTechOfEra(EraUtils.MODERN_ERA_CVLPD);
		Tech another = gameData.techs.First(t => t.EraCivilopediaName == EraUtils.MODERN_ERA_CVLPD && t != last);
		player.knownTechs.Remove(another.id);
		player.AcquireTechs(gameData, [last]);

		player.AcquireTechs(gameData, [another]);

		Assert.Equal(EraUtils.MODERN_ERA_CVLPD, player.eraCivilopediaName);
		Assert.Equal(0, player.freeTechsRemaining);
	}
}
