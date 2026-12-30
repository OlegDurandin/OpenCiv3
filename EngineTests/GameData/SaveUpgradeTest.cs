using System.IO;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class SaveUpgradeTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;

	public SaveUpgradeTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
	}

	private static SaveTerraform ClearDamage(SaveGame save) => save.TerraForms.Find(t => t.Name == "Clear Damage");
	private static SaveUnitPrototype Unit(SaveGame save, string name) => save.UnitPrototypes.Find(u => u.name == name);
	private static SaveTech Tech(SaveGame save, string name) => save.Techs.Find(t => t.Name == name);
	private static TerrainType Terrain(SaveGame save, string key) => save.TerrainTypes.Find(t => t.Key == key);

	[Fact]
	public void WealthBonusUpgradesStandardGamesOnly() {
		var old = fixture.standaloneSaveGame.Clone();
		old.RulesetRevision = 14;
		Assert.True(Tech(old, "Economics").flags.Remove(SaveTech.Flag.DoublesWealthProduction));
		var upgraded = SaveUpgrade.FromRuleset(old, fixture.standaloneSaveGame);
		Assert.Contains(SaveTech.Flag.DoublesWealthProduction, Tech(upgraded, "Economics").flags);
		old.ScenarioSearchPath = "";
		Assert.Same(old, SaveUpgrade.FromRuleset(old, fixture.standaloneSaveGame));
		Assert.DoesNotContain(SaveTech.Flag.DoublesWealthProduction, Tech(old, "Economics").flags);
	}

	[Fact]
	public void StandaloneRetainsEveryAvailableUpgradeAndRestoresOldChains() {
		SaveGame current = fixture.standaloneSaveGame;
		var available = current.UnitPrototypes.Select(u => u.name).ToHashSet();
		SaveGame old = current.Clone();
		old.RulesetRevision = 12;
		foreach (var unit in old.UnitPrototypes) {
			unit.upgradesTo = null;
		}
		var upgraded = SaveUpgrade.FromRuleset(old, current);
		var game = upgraded.ToGameData(fixture.behaviors);
		foreach (var unit in game.unitPrototypes) {
			var expected = (Unit(fixture.saveGame, unit.name).upgradesTo ?? []).Where(available.Contains);
			Assert.Equal(expected, unit.upgradesTo.Select(u => u.name));
		}
		Assert.Equal(["Longbowman"], Unit(current, "Archer").upgradesTo);
		Assert.Equal(["Musketman", "Pikeman"], Unit(current, "Spearman").upgradesTo);
		Assert.Null(Unit(current, "Longbowman").upgradesTo);
	}

	[Fact]
	public void StandaloneFixLeavesOtherRevisionTwelveGamesAlone() {
		SaveGame scenario = fixture.saveGame.Clone();
		scenario.RulesetRevision = 12;
		Assert.Same(scenario, SaveUpgrade.FromRuleset(scenario, fixture.ruleset));
	}

	[Theory]
	[InlineData(2)]
	[InlineData(-1)]
	public void FourthPrerequisiteIsIndependentOfThird(int third) {
		var tech = new QueryCiv3.Biq.TECH { Prerequisite1 = 0, Prerequisite2 = 1, Prerequisite3 = third, Prerequisite4 = 3 };
		var target = new SaveTech();
		ImportCiv3.ImportPrerequisites(tech, target, fixture.ruleset.Techs);
		Assert.Equal(fixture.ruleset.Techs.Take(4).Where((_, i) => i != 2 || third >= 0).Select(t => t.id), target.Prerequisites);
		var save = fixture.saveGame.Clone();
		var goal = save.Techs[4];
		goal.Prerequisites = target.Prerequisites;
		var game = save.Clone().ToGameData(fixture.behaviors);
		var advance = game.techs.Single(t => t.id == goal.id);
		foreach (var player in game.players.Where(p => !p.isBarbarians)) {
			player.eraCivilopediaName = advance.EraCivilopediaName;
			player.knownTechs.Clear();
			player.knownTechs.UnionWith(target.Prerequisites.SkipLast(1));
			Assert.DoesNotContain(advance, player.GetAvailableTechsToResearch(game.techs));
			player.knownTechs.Add(save.Techs[3].id);
			Assert.Contains(advance, player.GetAvailableTechsToResearch(game.techs));
		}
	}

	[Theory]
	[InlineData(0, false)]
	[InlineData(13, false)]
	[InlineData(21, false)]
	[InlineData(13, true)]
	[InlineData(21, true)]
	public void EmptyScenarioPathStillProtectsCustomRulesAfterJson(int revision, bool ios) {
		var save = fixture.saveGame.Clone();
		save.ScenarioSearchPath = "";
		save.RulesetRevision = revision;
		Unit(save, "Modern Armor").requiredResources.Remove("Aluminum");
		Tech(save, "Electricity").flags.Clear();
		string path = Path.GetTempFileName();
		try {
			save.Save(path, streamForIos: ios);
			var loaded = ios ? IosSaveJson.Read(path) : SaveGame.LoadFromJSON(File.ReadAllText(path));
			Assert.Equal("", loaded.ScenarioSearchPath);
			Assert.Same(loaded, SaveUpgrade.FromRuleset(loaded, fixture.ruleset));
			Assert.DoesNotContain("Aluminum", Unit(loaded, "Modern Armor").requiredResources);
			Assert.Empty(Tech(loaded, "Electricity").flags);
		} finally {
			File.Delete(path);
		}
	}

	[Theory]
	[InlineData(12)]
	[InlineData(13)]
	[InlineData(20)]
	[InlineData(21)]
	public void StandardJsonRestoresPlantingWithoutChangingTheOriginal(int revision) {
		var old = fixture.saveGame.Clone();
		old.RulesetRevision = revision;
		var job = old.TerraForms.Single(t => t.UIAction == C7Action.UnitPlantForest);
		job.Effects.Clear();
		job.Validators.Clear();
		Assert.True(Unit(old, "Worker").terraformActions.Remove(job.Id));
		var upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);
		var game = upgraded.ToGameData(fixture.behaviors);
		var plant = game.unitPrototypes.Single(u => u.name == "Worker").terraformActions.Single(t => t.Id == job.Id);
		Assert.Equal(Tech(old, "Engineering").id, plant.RequiredTech);
		Assert.Single(plant.ToSaveTerraform().Validators);
		Assert.Single(plant.ToSaveTerraform().Effects);
		Assert.DoesNotContain(job.Id, Unit(old, "Worker").terraformActions);
		Assert.Same(upgraded, SaveUpgrade.FromRuleset(upgraded, fixture.ruleset));
	}

	[Fact]
	public void StandardRevisionFifteenRestoresMobilizationButLeavesScenariosAlone() {
		var old = fixture.saveGame.Clone();
		old.RulesetRevision = 15;
		Tech(old, "Nationalism").flags.Remove(SaveTech.Flag.EnablesMobilization);
		old.ScenarioSearchPath = "Custom";
		Assert.Same(old, SaveUpgrade.FromRuleset(old, fixture.ruleset));
		old.ScenarioSearchPath = null;
		var upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);
		Assert.Contains(SaveTech.Flag.EnablesMobilization, Tech(upgraded, "Nationalism").flags);
	}

	[Theory]
	[InlineData(12)]
	[InlineData(13)]
	public void StandardRulesRestoreOnlyMissingAdvanceEffectsAndAluminum(int revision) {
		var old = fixture.saveGame.Clone();
		old.RulesetRevision = revision;
		Unit(old, "Modern Armor").requiredResources.Remove("Aluminum");
		Tech(old, "Satellites").flags.Clear();
		Tech(old, "Electricity").flags.Clear();
		Tech(old, "Replaceable Parts").flags.Clear();
		old.ScenarioSearchPath = "Custom";
		Assert.Same(old, SaveUpgrade.FromRuleset(old, fixture.ruleset));
		old.ScenarioSearchPath = null;
		var upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);
		Assert.Contains("Aluminum", Unit(upgraded, "Modern Armor").requiredResources);
		Assert.Contains(SaveTech.Flag.RevealsWorldMap, Tech(upgraded, "Satellites").flags);
		Assert.Contains(SaveTech.Flag.EnablesIrrigationEverywhere, Tech(upgraded, "Electricity").flags);
		Assert.Contains(SaveTech.Flag.DoublesWorkerRate, Tech(upgraded, "Replaceable Parts").flags);
		Assert.DoesNotContain("Aluminum", Unit(old, "Modern Armor").requiredResources);
		Assert.Same(upgraded, SaveUpgrade.FromRuleset(upgraded, fixture.ruleset));
	}

	[Fact]
	public void SatellitesRevealTerrainWithoutGrantingPermanentRecon() {
		var game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		var player = game.players.First(p => p.isHuman);
		var active = player.tileKnowledge.activeTiles.ToHashSet();
		Assert.True(player.tileKnowledge.knownTiles.Count < game.map.tiles.Count);
		player.AcquireTechs(game, [game.techs.Single(t => t.RevealsWorldMap)]);
		Assert.True(player.tileKnowledge.knownTiles.SetEquals(game.map.tiles));
		Assert.True(active.SetEquals(player.tileKnowledge.activeTiles));
		var saved = SaveGame.FromGameData(game).Clone();
		saved.Players.First(p => p.human).tileKnowledge.Clear();
		var restored = saved.ToGameData(fixture.behaviors);
		Assert.True(restored.players.First(p => p.isHuman).tileKnowledge.knownTiles.SetEquals(restored.map.tiles));
	}

	// A game written before pollution, the draft and nukes were in the ruleset.
	private SaveGame OldSave() {
		SaveGame save = fixture.saveGame.Clone();
		save.RulesetRevision = 0;

		SaveTerraform clearDamage = ClearDamage(save);
		clearDamage.Validators.Clear();
		clearDamage.Effects.Clear();
		clearDamage.AIScore = "terraforms.ai_score.default";
		Unit(save, "Worker").terraformActions.Remove(clearDamage.Id);
		Unit(save, "Spearman").flags.Remove(SaveUnitPrototype.Flag.Draftable);
		Unit(save, "ICBM").flags.Clear();
		Tech(save, "Nationalism").flags.Remove(SaveTech.Flag.EnablesConscription);
		Terrain(save, "grassland").pollutionEffect = null;
		return save;
	}

	[Fact]
	public void FillsInRulesMissingFromAnOldSave() {
		SaveGame upgraded = SaveUpgrade.FromRuleset(OldSave(), fixture.ruleset);

		SaveTerraform clearDamage = ClearDamage(upgraded);
		Assert.Equal(["terraforms.validators.clear_damage"], clearDamage.Validators);
		Assert.Equal(["terraforms.effects.clear_damage"], clearDamage.Effects);
		Assert.Equal("terraforms.ai_score.clear_damage", clearDamage.AIScore);
		Assert.Contains(clearDamage.Id, Unit(upgraded, "Worker").terraformActions);
		Assert.Contains(SaveUnitPrototype.Flag.Draftable, Unit(upgraded, "Spearman").flags);
		Assert.Contains(SaveUnitPrototype.Flag.FootSoldier, Unit(upgraded, "Spearman").flags);
		Assert.Equal(Unit(fixture.ruleset, "ICBM").flags, Unit(upgraded, "ICBM").flags);
		Assert.Contains(SaveTech.Flag.EnablesConscription, Tech(upgraded, "Nationalism").flags);
		Assert.Equal("plains", Terrain(upgraded, "grassland").pollutionEffect);
		Assert.Equal(SaveUpgrade.CurrentRevision, upgraded.RulesetRevision);
	}

	// New games could not allow the space race before revision 5.
	[Fact]
	public void SwitchesOnTheSpaceRaceInAnOldSave() {
		SaveGame old = OldSave();
		old.VictoryConditions = new VictoryConditions { AllowSpaceRaceVictory = false, AllowDiplomaticVictory = true };

		SaveGame upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);

		Assert.True(upgraded.VictoryConditions.AllowSpaceRaceVictory);
		Assert.True(upgraded.VictoryConditions.AllowDiplomaticVictory);
	}

	// Nor the cultural victory before revision 6.
	[Fact]
	public void SwitchesOnTheCulturalVictoryInAnOldSave() {
		SaveGame old = OldSave();
		old.RulesetRevision = 5;
		old.VictoryConditions = new VictoryConditions { AllowSpaceRaceVictory = false, AllowCulturalVictory = false };

		SaveGame upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);

		Assert.True(upgraded.VictoryConditions.AllowCulturalVictory);
		Assert.False(upgraded.VictoryConditions.AllowSpaceRaceVictory);
		Assert.Equal(100000, upgraded.Rules.AllCitiesCultureWin);
	}

	// Nor the wonder victory before revision 8; options that could be
	// chosen before stay as they were.
	[Fact]
	public void SwitchesOnTheWonderVictoryInAnOldSave() {
		SaveGame old = OldSave();
		old.RulesetRevision = 7;
		old.VictoryConditions = new VictoryConditions { AllowWonderVictory = false, AllowDominationVictory = false, AllowConquestVictory = false };

		SaveGame upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);

		Assert.True(upgraded.VictoryConditions.AllowWonderVictory);
		Assert.False(upgraded.VictoryConditions.AllowDominationVictory);
		Assert.False(upgraded.VictoryConditions.AllowConquestVictory);
	}

	// As in Civ3, the ruleset allows every victory.
	[Fact]
	public void TheRulesetAllowsEveryVictory() {
		VictoryConditions conditions = fixture.ruleset.VictoryConditions;
		Assert.True(conditions.AllowDominationVictory);
		Assert.True(conditions.AllowSpaceRaceVictory);
		Assert.True(conditions.AllowDiplomaticVictory);
		Assert.True(conditions.AllowConquestVictory);
		Assert.True(conditions.AllowCulturalVictory);
		Assert.True(conditions.AllowWonderVictory);
	}

	[Fact]
	public void KeepsTheSpaceRaceOffInARecentSave() {
		SaveGame recent = OldSave();
		recent.RulesetRevision = 5;
		recent.VictoryConditions = new VictoryConditions { AllowSpaceRaceVictory = false };

		SaveGame upgraded = SaveUpgrade.FromRuleset(recent, fixture.ruleset);

		Assert.False(upgraded.VictoryConditions.AllowSpaceRaceVictory);
	}

	[Fact]
	public void KeepsWhatTheSaveAlreadyHas() {
		SaveGame old = OldSave();
		Unit(old, "Spearman").attack = 7;
		Tech(old, "Nationalism").Cost = 1;
		old.Rules.CultureFlipDivisor = 1234;
		int turn = old.TurnNumber;
		int cities = old.Cities.Count;

		SaveGame upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);

		Assert.Equal(7, Unit(upgraded, "Spearman").attack);
		Assert.Equal(1, Tech(upgraded, "Nationalism").Cost);
		Assert.Equal(1234, upgraded.Rules.CultureFlipDivisor);
		Assert.Equal(turn, upgraded.TurnNumber);
		Assert.Equal(cities, upgraded.Cities.Count);
		Assert.Equal(old.Units.Count, upgraded.Units.Count);
	}

	[Fact]
	public void LeavesDefinitionsOfAnotherNameAlone() {
		SaveGame old = OldSave();
		SaveUnitPrototype spearman = Unit(old, "Spearman");
		spearman.name = "Hoplite";

		SaveGame upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);

		Assert.DoesNotContain(SaveUnitPrototype.Flag.Draftable, Unit(upgraded, "Hoplite").flags);
	}

	[Fact]
	public void LeavesCurrentSavesAlone() {
		SaveGame current = fixture.saveGame.Clone();
		current.RulesetRevision = SaveUpgrade.CurrentRevision;
		ClearDamage(current).Validators.Clear();

		Assert.Same(current, SaveUpgrade.FromRuleset(current, fixture.ruleset));
		Assert.Empty(ClearDamage(current).Validators);
	}

	[Fact]
	public void SavedGamesAreMarkedCurrent() {
		C7GameData.GameData gameData = OldSave().ToGameData(fixture.behaviors);

		Assert.Equal(SaveUpgrade.CurrentRevision, SaveGame.FromGameData(gameData).RulesetRevision);
	}

	[Fact]
	public void LoadingAnOldSaveFileUpgradesIt() {
		string path = Path.Combine(Path.GetTempPath(), $"old-save-{System.Guid.NewGuid()}.json");
		OldSave().Save(path);
		try {
			GameParams options = new(null) {
				GameModeLoader = (_) => fixture.behaviors,
				RulesetLoader = (_) => fixture.ruleset,
			};
			CreateGame.createGame(path, options).Wait();

			C7GameData.GameData gameData = EngineStorage.gameData;
			Assert.Contains(gameData.unitPrototypes.Find(u => u.name == "Worker").terraformActions,
				t => t.Name == "Clear Damage");
			Assert.True(gameData.techs.Find(t => t.Name == "Nationalism").EnablesConscription);
			Assert.Equal("plains", gameData.terrainTypes.Find(t => t.Key == "grassland").pollutionEffect);
		} finally {
			File.Delete(path);
		}
	}
}
