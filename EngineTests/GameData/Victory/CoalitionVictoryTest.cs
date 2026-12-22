using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData.Victory;

// Civ3's coalition victory: in a scenario whose locked alliances play as a
// coalition, "the criteria are summed for all the players of a locked
// alliance; as soon as the coalition meets the victory conditions the game
// ends, and all the allies are winners" (Civilopedia
// GCON_Locked_Alliances).
public class CoalitionVictoryTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private C7GameData.GameData gameData;
	private Player us;
	private Player ally;
	private List<Player> enemies;

	public CoalitionVictoryTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.messagesToUI.Clear();
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	// A game where we and our ally share a locked alliance.
	private void Start(bool coalition, VictoryConditions conditions = null) {
		SaveGame save = fixture.saveGame.Clone();
		save.VictoryConditions = conditions ?? new VictoryConditions { AllowConquestVictory = true };
		save.VictoryConditions.CoalitionVictory = coalition;
		gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);

		us = gameData.players.First(p => p.isHuman);
		List<Player> rivals = gameData.GetRivals(us);
		Assert.True(rivals.Count >= 2);
		ally = rivals[0];
		enemies = rivals.Skip(1).ToList();

		Alliance allies = new(1, "Allies");
		us.alliance = allies;
		ally.alliance = allies;
	}

	private City Found(Player owner, string name) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 4));
		return CityInteractions.BuildCity(site, owner, name);
	}

	private void Wipe(Player civ) {
		foreach (City city in civ.cities.ToList()) {
			CityInteractions.CaptureCity(us, city);
		}
		foreach (MapUnit unit in civ.units.ToList()) {
			if (!civ.defeated) {
				gameData.RemoveUnit(unit);
			}
		}
		Assert.True(civ.defeated);
	}

	[Fact]
	public void TheLastAllianceStandingWinsTogether() {
		Start(coalition: true);

		foreach (Player enemy in enemies) {
			Assert.False(gameData.gameOver);
			Wipe(enemy);
		}

		Assert.True(gameData.gameOver);
		Assert.False(ally.defeated);
		Assert.Equal(new[] { us, ally }, gameData.Winners().OrderBy(p => p == ally));
		MsgVictory message = EngineStorage.messagesToUI.OfType<MsgVictory>().Single();
		Assert.IsType<ConquestVictory>(message.victory);
		Assert.Contains(us, message.winners);
		Assert.Contains(ally, message.winners);
	}

	[Fact]
	public void AnAllyDestroyedOnTheWayStillWins() {
		Start(coalition: true);

		Wipe(ally);
		foreach (Player enemy in enemies) {
			Wipe(enemy);
		}

		Assert.True(gameData.gameOver);
		Assert.Equal(us, gameData.winner);
		Assert.Contains(ally, gameData.Winners());
	}

	[Fact]
	public void PlayingIndividuallyTheAllyIsStillARival() {
		Start(coalition: false);

		foreach (Player enemy in enemies) {
			Wipe(enemy);
		}

		Assert.False(gameData.gameOver);
		Assert.Equal(1, new ConquestVictory(0).Evaluate(us, gameData).RivalsAlive);
	}

	[Fact]
	public void ACivOutsideTheAlliancesPlaysForItself() {
		Start(coalition: true);
		Player loner = enemies[0];

		Assert.False(Coalition.SameSide(gameData, us, loner));
		Assert.Equal(new[] { loner }, Coalition.Members(gameData, loner));
		Assert.Equal(enemies.Count, Coalition.OtherSides(gameData, us).Count);
		Assert.Single(Coalition.OtherSides(gameData, loner), side => side.Contains(us) && side.Contains(ally));
	}

	[Fact]
	public void TheCoalitionsLandAndPeopleAreSummed() {
		Start(coalition: true, new VictoryConditions { AllowDominationVictory = true });
		Found(us, "Ours");
		Found(ally, "Theirs");
		DominationVictory domination = new(66, 66);

		VictoryStatus coalition = domination.Evaluate(us, gameData);
		gameData.victoryConditions.CoalitionVictory = false;
		VictoryStatus alone = domination.Evaluate(us, gameData);
		VictoryStatus allyAlone = domination.Evaluate(ally, gameData);

		Assert.True(coalition.DominationPopulation > alone.DominationPopulation);
		Assert.InRange(coalition.DominationPopulation, alone.DominationPopulation + allyAlone.DominationPopulation - 1,
			alone.DominationPopulation + allyAlone.DominationPopulation + 1);
		// A city's land is well under one percent of the world: count it.
		int land = gameData.map.tiles.Count(t => t.IsCountedForDomination());
		int ours = us.tileKnowledge.DominationTiles().Count;
		int theirs = ally.tileKnowledge.DominationTiles().Count;
		Assert.True(theirs > 0);
		Assert.Equal(float.Floor(ours * 100f / land), alone.DominationArea);
		Assert.Equal(float.Floor((ours + theirs) * 100f / land), coalition.DominationArea);
	}

	[Fact]
	public void TheCoalitionsCultureIsSummed() {
		Start(coalition: true, new VictoryConditions { AllowCulturalVictory = true });
		City ours = Found(us, "Ours");
		City theirs = Found(ally, "Theirs");
		City enemyTown = Found(enemies[0], "Enemy Town");
		foreach (City city in gameData.cities) {
			city.perPlayerCulture[city.owner] = 0;
		}
		ours.perPlayerCulture[us] = 40_000;
		theirs.perPlayerCulture[ally] = 30_000;
		enemyTown.perPlayerCulture[enemies[0]] = 35_000;
		gameData.rules.OneCityCultureWin = 1_000_000;
		gameData.rules.AllCitiesCultureWin = 1;
		CulturalVictory culture = new();

		VictoryStatus status = culture.Evaluate(us, gameData);
		Assert.Equal(70_000, status.CivCulture);
		Assert.Equal(35_000, status.StrongestRivalCulture);
		Assert.True(culture.HasVictory(status));

		// Alone neither has twice the enemy's culture.
		gameData.victoryConditions.CoalitionVictory = false;
		Assert.False(culture.HasVictory(culture.Evaluate(us, gameData)));
	}

	// At the time limit, or when the last wonder is built, the best score
	// wins: a coalition's summed.
	[Fact]
	public void TheBestSummedScoreWinsAtTheEnd() {
		Player rome = new() { id = ID.FromString("player-2"), civilization = new Civilization("Rome") };
		Player greece = new() { id = ID.FromString("player-3"), civilization = new Civilization("Greece") };
		Player egypt = new() { id = ID.FromString("player-4"), civilization = new Civilization("Egypt") };
		Difficulty difficulty = new();
		C7GameData.GameData gd = new() {
			turn = 10,
			difficulties = [difficulty],
			gameDifficulty = difficulty,
			history = new Dictionary<string, List<HistTurnRecord>>(),
			victoryConditions = new VictoryConditions { CoalitionVictory = true },
		};
		foreach ((Player p, int score) in new[] { (rome, 10), (greece, 15), (egypt, 20) }) {
			gd.players.Add(p);
			gd.history[p.id.ToString()] = [new HistTurnRecord { Score = score }];
		}
		Alliance league = new(1, "League");
		rome.alliance = league;
		greece.alliance = league;
		gd.victories.Add(new ScoreVictory());
		gd.victories.Add(new TimeLimitVictory(10));

		Assert.Equal(25, new ScoreVictory().Evaluate(rome, gd).Score);

		TurnHandling.CheckVictory(gd);

		Assert.True(gd.gameOver);
		Assert.Equal(new[] { rome, greece }, gd.Winners());
		Assert.DoesNotContain(egypt, gd.Winners());
	}
}
