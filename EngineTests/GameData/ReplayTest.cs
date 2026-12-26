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
		Assert.Equal(us.id, Replay.CitiesAfter(events, founded)[Site]);
		Assert.Equal(them.id, Replay.CitiesAfter(events, founded + 5)[Site]);
		Assert.False(Replay.CitiesAfter(events, founded + 9).ContainsKey(Site));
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
