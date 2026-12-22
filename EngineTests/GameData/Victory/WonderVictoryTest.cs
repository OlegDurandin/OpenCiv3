using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData.Victory;

// Conquests' wonder victory in a real generated game.
public class WonderVictoryTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player builder;
	private readonly Player rival;
	private readonly City city;
	private readonly List<Building> wonders;
	private readonly WonderVictory victory = new();

	public WonderVictoryTest(SaveGameFixture fixture) {
		SaveGame save = fixture.saveGame.Clone();
		save.VictoryConditions = new VictoryConditions { AllowWonderVictory = true };
		gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();

		builder = gameData.players.First(p => p.isHuman);
		rival = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 4));
		city = CityInteractions.BuildCity(site, builder, "Babylon");
		wonders = WonderVictory.GreatWonders(gameData);
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private void BuildAllBut(Building last) {
		foreach (Building wonder in wonders.Where(w => w != last)) {
			gameData.GreatWondersBuilt.Add(wonder.name);
		}
	}

	private void Score(Player player, int score) {
		gameData.history[player.id.ToString()] = [new HistTurnRecord { Score = score }];
	}

	[Fact]
	public void TheCiv3RulesetHasItsGreatWonders() {
		Assert.Equal(29, wonders.Count);
		Assert.Contains(gameData.victories, v => v is WonderVictory);
	}

	[Fact]
	public void TheGameGoesOnWhileAWonderCanBeBuilt() {
		Building last = wonders.First(w => w.renderedObsoleteBy == null);
		BuildAllBut(last);

		Assert.False(WonderVictory.AllBuilt(gameData));
		Assert.False(victory.HasVictory(victory.Evaluate(builder, gameData)));
	}

	[Fact]
	public void TheLastWonderEndsTheGameAndTheBestScoreWins() {
		Building last = wonders.First(w => w.renderedObsoleteBy == null);
		BuildAllBut(last);
		foreach (Player player in gameData.players.Where(p => !p.isBarbarians)) {
			Score(player, 10);
		}
		Score(rival, 500);

		city.itemBeingProduced = last;
		city.SetStoredShields(builder.ShieldCost(last));
		city.HandleCityProduction(gameData);

		Assert.True(gameData.gameOver);
		Assert.Equal(rival, gameData.winner);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgVictory v && v.victory is WonderVictory);
	}

	[Fact]
	public void AWonderEveryoneHasMadeObsoleteCountsAsDone() {
		Building obsolete = wonders.First(w => w.renderedObsoleteBy != null);
		BuildAllBut(obsolete);
		Assert.True(WonderVictory.CanStillBeBuilt(gameData, obsolete));

		foreach (Player player in gameData.players.Where(p => !p.isBarbarians)) {
			player.knownTechs.Add(obsolete.renderedObsoleteBy.id);
		}

		Assert.False(WonderVictory.CanStillBeBuilt(gameData, obsolete));
		Assert.True(WonderVictory.AllBuilt(gameData));
	}

	[Fact]
	public void TheVictoryStatusCountsTheWonders() {
		gameData.GreatWondersBuilt.Add(wonders[0].name);
		gameData.GreatWondersBuilt.Add(wonders[1].name);
		city.AddBuilding(wonders[0]);

		VictoryStatus status = victory.Evaluate(builder, gameData);
		List<string[]> rows = victory.GenerateStatusRows(status, [victory.Evaluate(rival, gameData)]).ToList();

		Assert.Equal(["Great wonders in all:", "29", "Wonders built:", "2", "", ""], rows[0]);
		Assert.Equal(["", "", "Your wonders:", "1", rival.civilization.name, "0"], rows[1]);
	}
}
