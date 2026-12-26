using System.Linq;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;
using static C7GameData.Civilization;

namespace EngineTests.AI;

public class BuildPreferencesTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player ai;

	public BuildPreferencesTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		ai = game.players.First(p => !p.isHuman && !p.isBarbarians);
		ai.civilization.buildOften.Clear();
		ai.civilization.buildNever.Clear();
	}

	private IProducible Option(string name) =>
		(IProducible)game.unitPrototypes.Find(u => u.name == name) ?? game.Buildings.First(b => b.name == name);

	[Theory]
	[InlineData("Settler", BuildKind.Settlers)]
	[InlineData("Worker", BuildKind.Workers)]
	[InlineData("Archer", BuildKind.OffensiveLandUnits)]
	[InlineData("Pikeman", BuildKind.DefensiveLandUnits)]
	[InlineData("Warrior", BuildKind.OffensiveLandUnits, BuildKind.DefensiveLandUnits)]
	[InlineData("Catapult", BuildKind.Artillery)]
	[InlineData("Frigate", BuildKind.NavalUnits)]
	[InlineData("Bomber", BuildKind.AirUnits)]
	[InlineData("Scout", BuildKind.Exploration)]
	[InlineData("Explorer", BuildKind.Exploration)]
	[InlineData("Granary", BuildKind.Growth)]
	[InlineData("Factory", BuildKind.Production)]
	[InlineData("Temple", BuildKind.Happiness)]
	[InlineData("Library", BuildKind.Science)]
	[InlineData("Harbor", BuildKind.Trade)]
	public void EveryOptionBelongsToAKind(string name, params BuildKind[] kinds) {
		Assert.Equal(kinds, BuildPreferences.KindsOf(Option(name)));
	}

	[Fact]
	public void OftenHelpsGoodChoicesAndNeverRulesThemOut() {
		IProducible archer = Option("Archer"), warrior = Option("Warrior");
		Assert.Equal(20, BuildPreferences.Apply(ai, archer, 20));
		ai.civilization.buildOften.Add(BuildKind.OffensiveLandUnits);
		Assert.Equal(25, BuildPreferences.Apply(ai, archer, 20));
		Assert.Equal(-20, BuildPreferences.Apply(ai, archer, -20));
		Assert.Equal(int.MinValue, BuildPreferences.Apply(ai, archer, int.MinValue));

		ai.civilization.buildNever.Add(BuildKind.OffensiveLandUnits);
		Assert.Equal(int.MinValue, BuildPreferences.Apply(ai, archer, 20));
		Assert.NotEqual(int.MinValue, BuildPreferences.Apply(ai, warrior, 20));
		// It is advice to the AI, not a rule for the player.
		ai.isHuman = true;
		Assert.Equal(20, BuildPreferences.Apply(ai, archer, 20));
	}

	[Fact]
	public void TheRulesetAndUpgradedSavesKnowEachCivilizationsHabits() {
		Civilization Zulu(SaveGame s) => s.Civilizations.Find(c => c.civilopediaEntry == "RACE_ZULU");
		Assert.Equal([BuildKind.OffensiveLandUnits], Zulu(fixture.ruleset).buildOften);
		Assert.Equal(31, fixture.ruleset.Civilizations.Count(c => c.buildOften.Count > 0));
		foreach (int revision in new[] { 13, 19 }) {
			SaveGame old = fixture.saveGame.Clone();
			old.RulesetRevision = revision;
			foreach (var civ in old.Civilizations) civ.buildOften.Clear();
			Assert.Equal([BuildKind.OffensiveLandUnits], Zulu(SaveUpgrade.FromRuleset(old, fixture.ruleset)).buildOften);
		}
	}
}
