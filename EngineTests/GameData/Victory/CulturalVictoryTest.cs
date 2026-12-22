using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData.Victory;

// Civ3's cultural victory in a real generated game.
public class CulturalVictoryTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player leader;
	private readonly Player rival;
	private readonly City capital;
	private readonly City town;
	private readonly City rivalTown;
	private readonly CulturalVictory victory = new();

	public CulturalVictoryTest(SaveGameFixture fixture) {
		SaveGame save = fixture.saveGame.Clone();
		save.VictoryConditions = new VictoryConditions { AllowCulturalVictory = true };
		gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();

		leader = gameData.players.First(p => p.isHuman);
		rival = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		capital = Found(leader, "Athens");
		town = Found(leader, "Sparta");
		rivalTown = Found(rival, "Troy");
		foreach (City city in gameData.cities) {
			city.perPlayerCulture[city.owner] = 0;
		}
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private City Found(Player owner, string name) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 4));
		return CityInteractions.BuildCity(site, owner, name);
	}

	private static void SetCulture(City city, int culture) => city.perPlayerCulture[city.owner] = culture;

	private bool Wins(Player player) => victory.HasVictory(victory.Evaluate(player, gameData));

	[Fact]
	public void TheCiv3NumbersComeFromTheRuleset() {
		Assert.Equal(20000, gameData.rules.OneCityCultureWin);
		Assert.Equal(100000, gameData.rules.AllCitiesCultureWin);
		Assert.Contains(gameData.victories, v => v is CulturalVictory);
	}

	[Theory]
	[InlineData(60, 60000)]
	[InlineData(80, 80000)]
	[InlineData(100, 100000)]
	[InlineData(130, 130000)]
	[InlineData(160, 160000)]
	public void TheCivThresholdFollowsTheMapWidth(int width, int needed) {
		gameData.map.numTilesWide = width;
		Assert.Equal(needed, CulturalVictory.CivCultureNeeded(gameData));
	}

	[Fact]
	public void OneCityWithEnoughCultureWins() {
		SetCulture(capital, 19999);
		SetCulture(rivalTown, 50000);
		Assert.False(Wins(leader));

		// No comparison with rivals for a single city.
		SetCulture(capital, 20000);
		Assert.True(Wins(leader));
	}

	[Fact]
	public void TheWholeCivNeedsTheThresholdAndTwiceAnyRival() {
		// Out of the way, so no single city wins.
		gameData.rules.OneCityCultureWin = 1_000_000;
		int needed = CulturalVictory.CivCultureNeeded(gameData);
		SetCulture(capital, 19000);
		SetCulture(town, needed - 19000 - 1);
		SetCulture(rivalTown, 1000);
		Assert.False(Wins(leader));

		SetCulture(town, needed - 19000);
		Assert.True(Wins(leader));

		SetCulture(rivalTown, needed / 2 + 1);
		Assert.False(Wins(leader));

		SetCulture(rivalTown, needed / 2);
		Assert.True(Wins(leader));
	}

	[Fact]
	public void CheckVictoryDeclaresTheCulturalVictory() {
		SetCulture(town, 25000);

		TurnHandling.CheckVictory(gameData);

		Assert.True(gameData.gameOver);
		Assert.Equal(leader, gameData.winner);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgVictory v && v.victory is CulturalVictory);
	}

	[Fact]
	public void TheVictoryStatusShowsBothConditions() {
		SetCulture(capital, 300);
		SetCulture(town, 700);
		SetCulture(rivalTown, 400);

		VictoryStatus status = victory.Evaluate(leader, gameData);
		List<string[]> rows = victory.GenerateStatusRows(status, [victory.Evaluate(rival, gameData)]).ToList();

		Assert.Equal(["One city:", "20000", "Your best city:", "700", rival.civilization.name, "400"], rows[0]);
		Assert.Equal(["Whole civilization:", $"{CulturalVictory.CivCultureNeeded(gameData)}", "Your culture:", "1000", rival.civilization.name, "400"], rows[1]);
		Assert.Equal(400, status.StrongestRivalCulture);
	}
}
