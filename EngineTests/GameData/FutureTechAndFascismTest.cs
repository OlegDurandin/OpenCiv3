using System;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class FutureTechAndFascismTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player us;

	public FutureTechAndFascismTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		us = game.players.First(p => !p.isHuman && !p.isBarbarians);
		Tile start = us.units[0].location;
		CityInteractions.BuildCity(start, us, "Test City");
	}

	private void LearnEverythingBut(int left) {
		us.knownTechs.UnionWith(game.techs.Select(t => t.id).Skip(left));
		us.eraCivilopediaName = EraUtils.MODERN_ERA_CVLPD;
	}

	[Fact]
	public void AFutureTechnologyFollowsTheWholeTree() {
		LearnEverythingBut(1);
		Assert.DoesNotContain(us.GetAvailableTechsToResearch(game.techs), t => t.IsFutureTech);
		LearnEverythingBut(0);
		Tech future = Assert.Single(us.GetAvailableTechsToResearch(game.techs));
		Assert.True(future.IsFutureTech);
		Assert.Equal(400, future.Cost);
		Assert.DoesNotContain(future, game.techs);

		game.rules.FutureTechCost = 0;
		Assert.Empty(us.GetAvailableTechsToResearch(game.techs));
	}

	[Fact]
	public void FutureTechnologiesRepeatAndRaiseTheScore() {
		LearnEverythingBut(0);
		int known = us.knownTechs.Count;
		us.CalculateFreshTechQueueAndAssignNewCurrent(us.rules.FutureTech);
		Assert.Equal(Rules.FutureTechId, us.currentlyResearchedTech);
		int score = ScoreVictory.ComputeTurnScore(us, game);

		for (int learned = 1; learned <= 2; ++learned) {
			us.beakers = 1_000_000;
			us.turnsResearched = 50;
			us.DoPerTurnScienceUpdates(game, 10);
			Assert.Equal(learned, us.futureTechs);
			// The next one starts from scratch.
			Assert.Equal(Rules.FutureTechId, us.currentlyResearchedTech);
			Assert.Equal(0, us.beakers);
		}
		Assert.Equal(known, us.knownTechs.Count);
		Assert.Equal(score + 2 * (game.DifficultyIndex + 1), ScoreVictory.ComputeTurnScore(us, game));

		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		Player again = loaded.players.First(p => p.id == us.id);
		Assert.Equal((2, Rules.FutureTechId), (again.futureTechs, again.currentlyResearchedTech));
		Assert.All(again.ResearchQueue, Assert.NotNull);
	}

	private Government Fascism => game.governments.Find(g => g.civilopediaEntry == "GOVT_Fascism");

	private void Resize(City city, int size) {
		city.RemoveCitizens(Math.Max(0, city.residents.Count - size));
		while (city.residents.Count < size) city.AddDefaultCitizen(game);
	}

	[Theory]
	[InlineData(1, 1)]
	[InlineData(2, 1)]
	[InlineData(6, 5)]
	[InlineData(7, 5)]
	[InlineData(12, 10)]
	[InlineData(13, 10)]
	public void SwitchingToFascismResettlesCitizens(int before, int after) {
		City city = us.cities[0];
		Resize(city, before);
		us.knownTechs.Add(Fascism.prerequisiteTech);
		us.government = game.governments.Find(g => g.transitionType);
		us.inAnarchyUntilTurn = 0;
		Assert.True(us.AdoptGovernment(game, Fascism));
		Assert.Equal(after, city.residents.Count);
	}

	[Fact]
	public void FascistCitiesOfForeignersMakeNoCulture() {
		City city = us.cities[0];
		city.AddBuilding(game.Buildings.First(b => b.culturePerTurn > 0 && !b.IsGreatWonder()));
		Resize(city, 4);
		Civilization foreign = game.civilizations.First(c => c != us.civilization && !c.isBarbarian);
		foreach (var resident in city.residents) resident.nationality = us.civilization;
		us.government = Fascism;
		int culture = city.GetCulturePerTurn();
		Assert.True(culture > 0);

		city.residents[0].nationality = city.residents[1].nationality = foreign;
		Assert.Equal(culture, city.GetCulturePerTurn());
		city.residents[2].nationality = foreign;
		Assert.Equal(0, city.GetCulturePerTurn());
		int total = city.GetCulture();
		city.UpdateCultureAndCheckForExpansion();
		Assert.Equal(total, city.GetCulture());

		us.government = game.governments.Find(g => g.civilopediaEntry == "GOVT_Communism");
		Assert.Equal(culture, city.GetCulturePerTurn());
	}

	[Theory]
	[InlineData(12)]
	[InlineData(15)]
	[InlineData(18)]
	public void OlderStandardGamesGainTheseRules(int revision) {
		SaveGame old = fixture.saveGame.Clone();
		old.RulesetRevision = revision;
		foreach (var terrain in old.TerrainTypes) {
			(terrain.causesDisease, terrain.diseaseCuredBySanitation, terrain.diseaseStrength) = (false, false, 0);
		}
		foreach (var tech in old.Techs) tech.flags.Remove(SaveTech.Flag.DisablesDiseases);
		foreach (var unit in old.UnitPrototypes) unit.ignoredTerrain.Clear();
		foreach (var government in old.Governments) government.xenophobic = government.forcedResettlement = false;
		old.Rules.FutureTechCost = 0;

		SaveGame upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);
		Assert.Equal(["flood plain", "jungle", "marsh"], upgraded.TerrainTypes.Where(t => t.diseaseStrength == 50).Select(t => t.Key).Order());
		Assert.Equal("flood plain", upgraded.TerrainTypes.Single(t => t.diseaseCuredBySanitation).Key);
		Assert.Equal("Sanitation", upgraded.Techs.Single(t => t.flags.Contains(SaveTech.Flag.DisablesDiseases)).Name);
		Assert.Equal(["Chasqui Scout", "Keshik"], upgraded.UnitPrototypes.Where(u => u.ignoredTerrain.Count == 2).Select(u => u.name).Order());
		Assert.Equal("Fascism", upgraded.Governments.Single(g => g.xenophobic && g.forcedResettlement).name);
		Assert.Equal(400, upgraded.Rules.FutureTechCost);

		old.ScenarioSearchPath = "Custom";
		Assert.Same(old, SaveUpgrade.FromRuleset(old, fixture.ruleset));
	}
}
