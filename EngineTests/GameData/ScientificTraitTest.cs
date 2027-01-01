using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3 Scientific civilizations "gain a bonus civilization advance at the
// start of each new era" (manual, Civilopedia): a random one of that era
// (Civ3Conquests.exe 0x55e140, 0x55e420).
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

	private Tech[] Known(string era) => gameData.techs.Where(t => t.EraCivilopediaName == era && player.knownTechs.Contains(t.id)).ToArray();

	[Fact]
	public void ScientificCivsGetAnAdvanceWhenEnteringANewEra() {
		SetScientific(true);
		Tech last = LastTechOfEra(EraUtils.ANCIENT_TIMES_CVLPD);

		player.AcquireTechs(gameData, [last]);

		Assert.Equal(EraUtils.MIDDLE_AGES_CVLPD, player.eraCivilopediaName);
		Assert.Equal(0, player.freeTechsRemaining);
		Tech advance = Assert.Single(Known(EraUtils.MIDDLE_AGES_CVLPD));
		Assert.All(advance.Prerequisites, p => Assert.Contains(p.id, player.knownTechs));
	}

	[Fact]
	public void OtherCivsDoNot() {
		SetScientific(false);
		Tech last = LastTechOfEra(EraUtils.ANCIENT_TIMES_CVLPD);

		player.AcquireTechs(gameData, [last]);

		Assert.Equal(EraUtils.MIDDLE_AGES_CVLPD, player.eraCivilopediaName);
		Assert.Equal(0, player.freeTechsRemaining);
		Assert.Empty(Known(EraUtils.MIDDLE_AGES_CVLPD));
	}

	// The starting technologies of the era come first and aren't drawn again.
	[Fact]
	public void TheAdvanceIsDrawnFromEverythingOpenInTheEra() {
		SetScientific(true);
		var drawn = new HashSet<Tech>();
		Tech start = gameData.techs.First(t => t.EraCivilopediaName == EraUtils.MIDDLE_AGES_CVLPD);
		Random rng = C7GameData.GameData.rng;
		try {
			for (int seed = 0; seed < 60; seed++) {
				C7GameData.GameData.rng = new Random(seed);
				Tech last = LastTechOfEra(EraUtils.ANCIENT_TIMES_CVLPD);
				player.laterStartingTechs = [start.id];
				player.AcquireTechs(gameData, [last]);
				drawn.Add(Assert.Single(Known(EraUtils.MIDDLE_AGES_CVLPD), t => t != start));
			}
		} finally {
			C7GameData.GameData.rng = rng;
		}
		var open = gameData.techs.Where(t => t.EraCivilopediaName == EraUtils.MIDDLE_AGES_CVLPD && t != start && t.Prerequisites
			.All(p => p == start || p.EraCivilopediaName == EraUtils.ANCIENT_TIMES_CVLPD)).ToHashSet();
		Assert.True(open.Count > 1);
		Assert.Equal(open, drawn);
	}

	[Fact]
	public void TheAdvanceEndsResearchOfTheSameTechnology() {
		SetScientific(true);
		Tech last = LastTechOfEra(EraUtils.ANCIENT_TIMES_CVLPD);
		var era = gameData.techs.Where(t => t.EraCivilopediaName == EraUtils.MIDDLE_AGES_CVLPD).ToList();
		Tech only = era.First(t => t.Prerequisites.All(p => p.EraCivilopediaName == EraUtils.ANCIENT_TIMES_CVLPD));
		foreach (Tech t in era.Where(t => t != only)) t.Prerequisites.Add(only);
		player.SetCurrentlyResearchedTech(only.id);

		player.AcquireTechs(gameData, [last]);

		Assert.Equal([only], Known(EraUtils.MIDDLE_AGES_CVLPD));
		Assert.Null(player.currentlyResearchedTech);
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
