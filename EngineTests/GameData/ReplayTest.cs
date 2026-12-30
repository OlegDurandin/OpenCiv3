using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class ReplayTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player us;
	private readonly Player them;
	private readonly Tile site;
	private readonly string file = Path.Combine(Path.GetTempPath(), $"openciv3-hof-{Guid.NewGuid()}.json");

	public ReplayTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		us = game.players.First(p => p.isHuman);
		them = game.players.First(p => !p.isHuman && !p.isBarbarians);
		site = us.units[0].location;
		CityInteractions.BuildCity(site, us, "First");
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
		File.Delete(file);
	}

	private (int, int) Site => (site.XCoordinate, site.YCoordinate);

	[Fact]
	public void FollowsACityFromFoundingToRuin() {
		int founded = game.turn;
		game.turn = founded + 5;
		CityInteractions.CaptureCity(them, us.cities[0]);
		game.turn = founded + 9;
		CityInteractions.DestroyCity(site);

		List<ReplayEvent> events = Replay.Events(game);
		Assert.Equal([ReplayKind.CityFounded, ReplayKind.CityTaken, ReplayKind.CityDestroyed],
			events.Where(e => e.Name == "First").Select(e => e.Kind));
		Assert.Equal(us.id, new ReplayWorld(events, founded).Cities[Site]);
		Assert.Equal(them.id, new ReplayWorld(events, founded + 5).Cities[Site]);
		Assert.False(new ReplayWorld(events, founded + 9).Cities.ContainsKey(Site));
	}

	[Fact]
	public void SurvivesSaving() {
		CityInteractions.CaptureCity(them, us.cities[0]);
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		Assert.Equal(game.replay.Select(e => (e.Turn, e.Kind, e.X, e.Y, e.Name, e.Player)),
			loaded.replay.Select(e => (e.Turn, e.Kind, e.X, e.Y, e.Name, e.Player)));
	}

	// Imported games and old saves have no record of their own.
	[Fact]
	public void FillsInStandingCitiesAndWonders() {
		game.replay.Clear();
		Building wonder = game.Buildings.First(b => b.IsGreatWonder());
		us.cities[0].AddBuilding(wonder);
		List<ReplayEvent> events = Replay.Events(game);
		Assert.Single(events, e => e.Kind == ReplayKind.CityFounded && e.Name == "First" && e.Player == us.id);
		Assert.Single(events, e => e.Kind == ReplayKind.WonderBuilt && e.Name == wonder.name);
		Assert.Empty(game.replay);
	}

	[Fact]
	public void DesktopToIpadAndBackPreservesBordersAndRules() {
		Replay.RecordBorders(game);
		us.futureTechs = 3;
		them.civilization.buildOften = [Civilization.BuildKind.Workers];
		them.civilization.buildNever = [Civilization.BuildKind.Settlers];

		SaveGame.FromGameData(game).Save(file, streamForIos: false);
		var ipad = IosSaveJson.Read(file).ToGameData(fixture.behaviors);
		AssertBordersMatchTheMap(ipad);
		EngineStorage.InitializeGameDataForTests(ipad);
		ipad.players.Single(p => p.id == us.id).futureTechs++;
		CityInteractions.CaptureCity(ipad.players.Single(p => p.id == them.id), ipad.cities.Single());
		Replay.RecordBorders(ipad);

		SaveGame.FromGameData(ipad).Save(file, streamForIos: true);
		var save = SaveGame.LoadFromJSON(File.ReadAllText(file));
		Assert.Equal(SaveUpgrade.CurrentRevision, save.RulesetRevision);
		var desktop = save.ToGameData(fixture.behaviors);
		Assert.Equal(4, desktop.players.Single(p => p.id == us.id).futureTechs);
		var owner = desktop.cities.Single().owner;
		Assert.Equal(them.id, owner.id);
		Assert.Equal(Civilization.BuildKind.Workers, Assert.Single(owner.civilization.buildOften));
		Assert.Equal(Civilization.BuildKind.Settlers, Assert.Single(owner.civilization.buildNever));
		Assert.Equal(them.id, new ReplayWorld(desktop.replay, desktop.turn).Cities[Site]);
		AssertBordersMatchTheMap(desktop);
	}

	[Fact]
	public void BordersFollowTheMap() {
		Replay.RecordBorders(game);
		int recorded = game.replay.Count;
		Replay.RecordBorders(game);
		Assert.Equal(recorded, game.replay.Count);
		AssertBordersMatchTheMap(game);

		// The record goes on from where a save left it.
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		CityInteractions.DestroyCity(loaded.players.First(p => p.id == us.id).cities[0].location);
		Replay.RecordBorders(loaded);
		AssertBordersMatchTheMap(loaded);
		Assert.Contains(loaded.replay, e => e.Kind == ReplayKind.Borders && e.Player == Replay.Nobody);
		// A border receding writes the special nobody-none ID. Both
		// readers must accept it on the next load.
		var checkpoint = SaveGame.FromGameData(loaded);
		foreach (bool ios in new[] { false, true }) {
			checkpoint.Save(file, streamForIos: ios);
			var save = ios ? IosSaveJson.Read(file) : SaveGame.LoadFromJSON(File.ReadAllText(file));
			var resumed = save.ToGameData(fixture.behaviors);
			EngineStorage.InitializeGameDataForTests(resumed);
			Assert.Contains(resumed.replay, e => e.Kind == ReplayKind.Borders && e.Player == Replay.Nobody);
			AssertBordersMatchTheMap(resumed);
		}
	}

	internal static void AssertBordersMatchTheMap(C7GameData.GameData game) {
		var borders = new ReplayWorld(game.replay, int.MaxValue).Borders;
		Assert.All(game.map.tiles, t => Assert.Equal(t.OwningPlayer()?.id, borders.GetValueOrDefault((t.XCoordinate, t.YCoordinate))));
	}

	[Theory]
	[InlineData(17)]
	[InlineData(18)]
	public void SavesOfOlderEditionsAreRefusedPlainly(byte version) {
		byte[] save = new byte[1000];
		"CIV3"u8.CopyTo(save);
		save[6] = version;
		var data = (QueryCiv3.SavData)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(QueryCiv3.SavData));
		Assert.Throws<QueryCiv3.UnsupportedEditionException>(() => data.Load(save));
	}

	[Theory]
	[InlineData("old.bic")]
	[InlineData("old.BIX")]
	public void ScenariosOfOlderEditionsAreRefusedPlainly(string file) {
		Assert.Throws<QueryCiv3.UnsupportedEditionException>(() => SaveManager.LoadSave(file, "", s => s, s => s));
	}

	[Fact]
	public void HallOfFameKeepsTheBestGamesInOrder() {
		var hall = new HallOfFame(file);
		Assert.Empty(hall.Read());
		for (int score = 1; score <= HallOfFame.Size; score++) {
			Assert.True(hall.Add(new HallOfFameEntry { Leader = "Abu", Score = score * 10 }));
		}
		Assert.False(hall.Add(new HallOfFameEntry { Score = 5 }));
		Assert.True(hall.Add(new HallOfFameEntry { Leader = "Екатерина", Score = 75 }));
		List<HallOfFameEntry> best = hall.Read();
		Assert.Equal(HallOfFame.Size, best.Count);
		Assert.Equal(best.OrderByDescending(e => e.Score).Select(e => e.Score), best.Select(e => e.Score));
		Assert.Contains(best, e => e.Leader == "Екатерина");
	}

	[Fact]
	public void ABrokenHallOfFameFileIsIgnored() {
		File.WriteAllText(file, "{ not json");
		var hall = new HallOfFame(file);
		Assert.Empty(hall.Read());
		Assert.True(hall.Add(new HallOfFameEntry { Score = 1 }));
		Assert.Single(hall.Read());
	}

	[Fact]
	public void AnEntryTellsHowTheGameEnded() {
		us.UpdateHistory(game);
		IVictory victory = new ConquestVictory(0);
		game.winner = us;
		HallOfFameEntry won = HallOfFame.EntryFor(game, us, victory);
		Assert.True(won.Won);
		Assert.Equal(victory.Header(), won.Victory);
		Assert.Equal(game.history[us.id.ToString()].Last().Score, won.Score);
		game.winner = them;
		Assert.False(HallOfFame.EntryFor(game, us, victory).Won);
		Assert.Null(HallOfFame.EntryFor(game, us, null).Victory);
	}
}
