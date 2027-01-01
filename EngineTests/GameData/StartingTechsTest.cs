using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using QueryCiv3;
using Xunit;
using Xunit.Abstractions;

namespace EngineTests.GameData;

// Who knows what when the game starts, by the rules read from
// Civ3Conquests.exe; the addresses are in StartingTechs.
public class StartingTechsTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly ITestOutputHelper output;
	private readonly ID.Factory ids = new();

	public StartingTechsTest(SaveGameFixture fixture, ITestOutputHelper output) {
		this.fixture = fixture;
		this.output = output;
	}

	private SaveTech Tech(string name, int era, bool required = true, params SaveTech[] needs) => new() {
		id = ids.CreateID("tech"),
		Name = name,
		EraCivilopediaName = era < 0 ? "Hidden" : EraUtils.EraIndexToEra(era),
		RequiredForEraAdvancement = required,
		Prerequisites = needs.Select(t => t.id).ToList(),
	};

	private static SavePlayer Give(List<SaveTech> techs, SaveTech[] own, bool scientific = false, int era = 0) {
		var player = new SavePlayer();
		StartingTechs.Give(player, own.Select(t => t.id), techs, scientific, era);
		return player;
	}

	[Fact]
	public void MissingPrerequisitesDoNotMatter() {
		SaveTech construction = Tech("Construction", 0), fortification = Tech("Fortification", 0, true, construction);
		SavePlayer p = Give([construction, fortification], [fortification]);
		Assert.Equal([fortification.id], p.knownTechs);
		Assert.Equal(0, EraUtils.GetEraIndex(p.eraCivilopediaName));
	}

	[Fact]
	public void TechsOfLaterErasWait() {
		SaveTech a = Tech("A", 0), b = Tech("B", 0), feudalism = Tech("Feudalism", 1);
		SavePlayer p = Give([a, b, feudalism], [a, feudalism]);
		Assert.Equal([a.id], p.knownTechs);
		Assert.Equal([feudalism.id], p.laterStartingTechs);
	}

	[Fact]
	public void ACompleteEraLeadsToTheNext() {
		SaveTech a = Tech("A", 0), optional = Tech("Optional", 0, false), feudalism = Tech("Feudalism", 1), theology = Tech("Theology", 1);
		SavePlayer p = Give([a, optional, feudalism, theology], [a, feudalism], scientific: true);
		Assert.Equal(EraUtils.MIDDLE_AGES_CVLPD, p.eraCivilopediaName);
		Assert.Equal(new HashSet<ID> { a.id, feudalism.id }, p.knownTechs);
		Assert.Empty(p.laterStartingTechs);
		Assert.Equal(0, p.freeTechsRemaining);
		Assert.True(p.hasScientificAdvanceDue);
	}

	[Fact]
	public void AScenarioEraBringsAllEarlierTechs() {
		SaveTech a = Tech("A", 0), optional = Tech("Optional", 0, false), hidden = Tech("Hidden", -1), feudalism = Tech("Feudalism", 1);
		SavePlayer p = Give([a, optional, hidden, feudalism], [], era: 1);
		Assert.Equal(EraUtils.MIDDLE_AGES_CVLPD, p.eraCivilopediaName);
		Assert.Equal(new HashSet<ID> { a.id, optional.id }, p.knownTechs);
	}

	[Fact]
	public void TechsBehindAHiddenOneDoNotHoldTheEraBack() {
		SaveTech hidden = Tech("Hidden", -1), a = Tech("A", 0), closed = Tech("Closed", 0, true, hidden), next = Tech("Next", 1);
		Assert.Equal(EraUtils.MIDDLE_AGES_CVLPD, Give([hidden, a, closed, next], [a]).eraCivilopediaName);
		// Whoever has the hidden one can learn it, and has to.
		Assert.Equal(EraUtils.ANCIENT_TIMES_CVLPD, Give([hidden, a, closed, next], [a, hidden]).eraCivilopediaName);
	}

	[Fact]
	public void LaterTechsSurviveSavingAndComeWithTheirEra() {
		C7GameData.GameData game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		Player player = game.players.First(p => p.isHuman);
		player.eraCivilopediaName = EraUtils.ANCIENT_TIMES_CVLPD;
		player.knownTechs.Clear();
		var ancient = game.techs.Where(t => t.EraCivilopediaName == EraUtils.ANCIENT_TIMES_CVLPD).ToList();
		Tech last = ancient.Last(t => t.RequiredForEraAdvancement), feudalism = game.techs.First(t => t.EraCivilopediaName == EraUtils.MIDDLE_AGES_CVLPD);
		player.knownTechs.UnionWith(ancient.Where(t => t != last).Select(t => t.id));
		player.laterStartingTechs = [feudalism.id];

		game = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		player = game.players.First(p => p.isHuman);
		Assert.Equal([feudalism.id], player.laterStartingTechs);
		Assert.DoesNotContain(feudalism.id, player.knownTechs);

		player.AcquireTechs(game, [game.techs.First(t => t.id == last.id)]);
		Assert.Equal(EraUtils.MIDDLE_AGES_CVLPD, player.eraCivilopediaName);
		Assert.Contains(feudalism.id, player.knownTechs);
		Assert.Empty(player.laterStartingTechs);
	}

	private static SaveGame Import(string path) => ImportCiv3.ImportBiq(path, PathUtils.defaultBicPath,
		_ => PathUtils.defaultPediaIconsPath, _ => PathUtils.defaultCivilopediaTextPath);

	private static string Scenario(string name) {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		string path = Path.Combine(Civ3Location.GetCiv3Path(), "Conquests", "Conquests", name);
		Skip.IfNot(File.Exists(path), name);
		return path;
	}

	private static int EraOf(SaveGame save, ID tech) => EraUtils.GetEraIndex(save.Techs.Find(t => t.id == tech).EraCivilopediaName);

	// The save was made by Conquests on the scenario's first turn.
	[SkippableFact]
	public void MiddleAgesStartsAsInConquests() {
		string scenario = Scenario("4 Middle Ages.biq");
		string sav = Path.Combine(Environment.GetEnvironmentVariable("OC3_TEST_DATA") ?? PathUtils.getDataPath(""),
			"saves", "unit-availability", "Middle Ages Scenario Abbasids, 843 AD.SAV");
		Skip.IfNot(File.Exists(sav), "Run LoadSampleSaves to obtain the sample.");
		SaveGame ours = Import(scenario);
		SaveGame original = ImportCiv3.ImportSav(sav, PathUtils.defaultBicPath, _ => PathUtils.defaultPediaIconsPath, _ => PathUtils.defaultCivilopediaTextPath);
		string[] Names(SaveGame save, IEnumerable<ID> techs) => techs.Select(t => save.Techs.Find(x => x.id == t).CivilopediaEntry).Order().ToArray();
		int compared = 0;
		// Civilizations keep their order in both files, names may be translated.
		for (int civ = 1; civ < original.Civilizations.Count; civ++) {
			SavePlayer theirs = original.Players.Find(p => p.civilization == original.Civilizations[civ].name);
			if (theirs == null) continue;
			SavePlayer mine = ours.Players.Find(p => p.civilization == ours.Civilizations[civ].name);
			Assert.Equal(theirs.eraCivilopediaName, mine.eraCivilopediaName);
			Assert.Equal(Names(original, theirs.knownTechs), Names(ours, mine.knownTechs));
			Assert.Equal(Names(original, theirs.laterStartingTechs), Names(ours, mine.laterStartingTechs));
			compared++;
		}
		Assert.Equal(18, compared);
	}

	[SkippableFact]
	public void NewAlliancesStartsWithAllAncientTechs() {
		SaveGame save = Import(Scenario("Intro3 New Alliances.biq"));
		foreach (SavePlayer p in save.Players.Where(p => p.isIncludedInGame && !p.isBarbarian)) {
			Assert.Equal(EraUtils.MIDDLE_AGES_CVLPD, p.eraCivilopediaName);
			Assert.Equal(save.Techs.Count(t => EraUtils.GetEraIndex(t.EraCivilopediaName) == 0), p.knownTechs.Count(t => EraOf(save, t) == 0));
			Civilization civ = save.Civilizations.Find(c => c.name == p.civilization);
			Assert.Equal(civ.startingTechs.Where(t => EraOf(save, t) == 1).ToHashSet(), p.knownTechs.Where(t => EraOf(save, t) == 1).ToHashSet());
			Assert.Equal(civ.traits.Contains(Civilization.Trait.Scientific), p.hasScientificAdvanceDue);
		}
		// The advance is drawn when the game is created, not written into the scenario.
		int before = save.Players.Sum(p => p.knownTechs.Count);
		C7GameData.GameData game = save.ToGameData(fixture.behaviors);
		Assert.Equal(before, save.Players.Sum(p => p.knownTechs.Count));
		foreach (var (saved, player) in save.Players.Zip(game.players)) {
			Assert.Equal(saved.knownTechs.Count + (saved.hasScientificAdvanceDue ? 1 : 0), player.knownTechs.Count);
			Assert.All(player.knownTechs.Except(saved.knownTechs), t => Assert.Equal(1, EraOf(save, t)));
		}
		Assert.DoesNotContain(SaveGame.FromGameData(game).Players, p => p.hasScientificAdvanceDue);
	}

	// The Franks' own Alphabet and Masonry are replaced by the scenario's list.
	[SkippableFact]
	public void ScenarioListsReplaceTheCivilizationsOwn() {
		SaveGame save = Import(Scenario("3 Fall of Rome.biq"));
		Assert.Equal(6, save.Players[4].knownTechs.Count);
		Assert.False(save.Civilizations[4].startingTechs.IsSubsetOf(save.Players[4].knownTechs));
		C7GameData.GameData game = save.Clone().ToGameData(fixture.behaviors);
		Assert.Equal(6, game.players[4].knownTechs.Count);
	}

	[SkippableFact]
	public void EveryCampaignStart() {
		foreach (string path in Directory.GetFiles(Path.GetDirectoryName(Scenario("1 Mesopotamia.biq")), "*.biq").Order()) {
			SaveGame save = Import(path);
			output.WriteLine(Path.GetFileName(path));
			foreach (SavePlayer p in save.Players.Where(p => p.isIncludedInGame && !p.isBarbarian)) {
				Assert.All(p.knownTechs, t => Assert.True(EraOf(save, t) <= EraUtils.GetEraIndex(p.eraCivilopediaName)));
				Assert.All(p.laterStartingTechs, t => Assert.True(EraOf(save, t) > EraUtils.GetEraIndex(p.eraCivilopediaName)));
				output.WriteLine($"  {save.Civilizations.Find(c => c.name == p.civilization).civilopediaEntry}: era {EraUtils.GetEraIndex(p.eraCivilopediaName)}, "
					+ $"known {p.knownTechs.Count}, later {p.laterStartingTechs.Count}, random {p.hasScientificAdvanceDue}");
			}
		}
	}
}
