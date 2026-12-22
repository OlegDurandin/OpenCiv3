using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData.Victory;

// The conquest victory end to end, in a real generated game: "If at any
// time you are the only civilization left standing, you're proclaimed ruler
// of the world" (manual p. 175). A civ that has lost its last city lives on
// while it has a settler (as players report for Civ3).
public class ConquestVictoryGameTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player conqueror;

	public ConquestVictoryGameTest(SaveGameFixture fixture) {
		SaveGame save = fixture.saveGame.Clone();
		save.VictoryConditions = new VictoryConditions { AllowConquestVictory = true };
		gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		conqueror = gameData.players.First(p => p.isHuman);
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private System.Collections.Generic.List<Player> Rivals => gameData.GetRivals(conqueror);

	private City Found(Player owner, string name) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 4));
		return CityInteractions.BuildCity(site, owner, name);
	}

	// Kills every unit of the civ but those the filter keeps.
	private void KillUnits(Player civ, System.Func<MapUnit, bool> keep = null) {
		foreach (MapUnit unit in civ.units.Where(u => keep == null || !keep(u)).ToList()) {
			if (!civ.defeated) {
				gameData.RemoveUnit(unit);
			}
		}
	}

	private void Wipe(Player civ) {
		foreach (City city in civ.cities.ToList()) {
			CityInteractions.CaptureCity(conqueror, city);
		}
		KillUnits(civ);
	}

	[Fact]
	public void TheLastCivStandingWins() {
		foreach (Player rival in Rivals) {
			Found(rival, $"{rival.civilization.name} Town");
		}

		foreach (Player rival in Rivals.ToList()) {
			Assert.False(gameData.gameOver);
			Wipe(rival);
			Assert.True(rival.defeated);
		}

		Assert.True(gameData.gameOver);
		Assert.Equal(conqueror, gameData.winner);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgVictory v && v.victory is ConquestVictory);
	}

	[Fact]
	public void ACivWithoutCitiesLivesOnWhileItHasASettler() {
		Player last = Rivals.Last();
		foreach (Player rival in Rivals.Where(r => r != last).ToList()) {
			Wipe(rival);
		}
		Found(last, "Last Town");
		Assert.Contains(last.units, u => u.unitType.isSettler);

		CityInteractions.CaptureCity(conqueror, last.cities.Single());
		KillUnits(last, keep: u => u.unitType.isSettler);

		Assert.False(last.defeated);
		Assert.False(gameData.gameOver);

		KillUnits(last);

		Assert.True(last.defeated);
		Assert.Empty(last.units);
		Assert.True(gameData.gameOver);
		Assert.Equal(conqueror, gameData.winner);
	}

	[Fact]
	public void TheVictoryStatusCountsTheRivalsLeft() {
		ConquestVictory victory = new(rivalsAliveLimit: 0);
		int before = victory.Evaluate(conqueror, gameData).RivalsAlive;

		Wipe(Rivals.First());

		Assert.Equal(before - 1, victory.Evaluate(conqueror, gameData).RivalsAlive);
	}
}
