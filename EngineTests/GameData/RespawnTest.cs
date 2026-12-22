using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// The "Respawn AI players" option: a computer civilization destroyed for the
// first time comes back once, somewhere nobody is (see Respawn).
public class RespawnTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private C7GameData.GameData gameData;
	private Player human;
	private Player rival;

	public RespawnTest(SaveGameFixture fixture) {
		this.fixture = fixture;
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private void Start(VictoryConditions conditions) {
		SaveGame save = fixture.saveGame.Clone();
		save.VictoryConditions = conditions;
		gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		human = gameData.players.First(p => p.isHuman);
		rival = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		human.DeclareWarOn(rival, 0);
	}

	private City Found(Player owner, string name) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 4));
		return CityInteractions.BuildCity(site, owner, name);
	}

	// Leaves `player` with a single city and no units, then has the human
	// take it.
	private Tile LoseLastCity(Player player) {
		City town = Found(player, "Last Stand");
		foreach (MapUnit unit in player.units.ToList()) {
			gameData.RemoveUnit(unit);
		}
		CityInteractions.CaptureCity(human, town);
		return town.location;
	}

	[Fact]
	public void ADestroyedComputerCivIsRebornOnce() {
		Start(new VictoryConditions { RespawnAI = true });
		Tile lost = LoseLastCity(rival);

		Assert.False(rival.defeated);
		Assert.True(rival.hasRespawned);
		City reborn = Assert.Single(rival.cities);
		Assert.True(reborn.IsCapital());
		Assert.Equal(lost.continent, reborn.location.continent);
		Assert.NotEqual(lost, reborn.location);
		// Nobody else is around the new city.
		Assert.All(reborn.location.GetTilesWithinRankDistance(Respawn.ClearRadius).Where(t => t != null && t != Tile.NONE), t => {
			Assert.DoesNotContain(t.unitsOnTile, u => u.owner != rival);
			Assert.True(t.OwningPlayer() == null || t.OwningPlayer() == rival);
		});

		// Its units are new, all in the city: three defenders, an attacker,
		// the start units and the difficulty level's extras.
		Assert.All(rival.units, u => Assert.Equal(reborn.location, u.location));
		Difficulty difficulty = gameData.gameDifficulty;
		int expected = Respawn.DefensiveUnits + Respawn.OffensiveUnits + 2
			+ difficulty.ExtraStartUnit1 + difficulty.ExtraStartUnit2
			+ difficulty.NumberOfAIDefensiveStartingUnits + difficulty.NumberOfAIOffensiveStartingUnits;
		Assert.Equal(expected, rival.units.Count);
		Assert.Contains(rival.units, u => u.unitType.name == gameData.rules.StartUnitType1);
		Assert.Contains(rival.units, u => u.unitType.name == gameData.rules.StartUnitType2);
		// Ten times the starting treasury, less what the capture took.
		Assert.True(rival.gold >= 10 * gameData.rules.StartingTreasury, $"{rival.gold}");

		// The war goes on.
		Assert.True(human.playerRelationships.ContainsKey(rival.id));
		Assert.False(human.IsAtPeaceWith(rival));
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgCivilizationReborn r && r.civilization == rival.civilization);
		Assert.DoesNotContain(EngineStorage.messagesToUI, m => m is MsgCivilizationDestroyed);

		// The second time is the end.
		CityInteractions.CaptureCity(human, reborn);
		foreach (MapUnit unit in rival.units.ToList()) {
			gameData.RemoveUnit(unit);
		}
		Assert.True(rival.defeated);
	}

	[Fact]
	public void TheLastSettlerDyingCountsToo() {
		Start(new VictoryConditions { RespawnAI = true });
		Assert.Empty(rival.cities);
		List<MapUnit> units = rival.units.ToList();
		Tile where = units.Last().location;

		foreach (MapUnit unit in units) {
			gameData.RemoveUnit(unit);
		}

		Assert.False(rival.defeated);
		Assert.Equal(where.continent, Assert.Single(rival.cities).location.continent);
	}

	[Fact]
	public void TheOptionIsOffByDefault() {
		Start(new VictoryConditions());
		LoseLastCity(rival);
		Assert.True(rival.defeated);
		Assert.False(new VictoryConditions().RespawnAI);
	}

	[Fact]
	public void HumansAreNeverReborn() {
		Start(new VictoryConditions { RespawnAI = true });
		rival.isHuman = true;

		LoseLastCity(rival);

		Assert.True(rival.defeated);
		Assert.False(rival.hasRespawned);
	}

	[Fact]
	public void NoRebirthUnderRegicideOrElimination() {
		Start(new VictoryConditions { RespawnAI = true, Regicide = true });
		LoseLastCity(rival);
		Assert.True(rival.defeated);

		Start(new VictoryConditions { RespawnAI = true, CityElimination = true });
		LoseLastCity(rival);
		Assert.True(rival.defeated);
	}

	[Fact]
	public void NoRebirthWithoutRoom() {
		Start(new VictoryConditions { RespawnAI = true });
		City town = Found(rival, "Last Stand");
		foreach (MapUnit unit in rival.units.ToList()) {
			gameData.RemoveUnit(unit);
		}
		// Barbarians everywhere on the continent.
		UnitPrototype warrior = gameData.unitPrototypes.Find(p => p.name == "Warrior");
		Player barbarians = gameData.players.First(p => p.isBarbarians);
		foreach (Tile t in gameData.map.tiles.Where(t => t.continent == town.location.continent && t.unitsOnTile.Count == 0 && t != town.location)) {
			if (t.XCoordinate % 4 == 0 && t.YCoordinate % 4 == 0) {
				gameData.SpawnUnit(barbarians, warrior, t);
			}
		}

		CityInteractions.CaptureCity(human, town);

		Assert.True(rival.defeated);
	}

	[Fact]
	public void TheRebirthIsSaved() {
		Start(new VictoryConditions { RespawnAI = true });
		LoseLastCity(rival);

		Player loaded = new SavePlayer(rival).ToPlayer(gameData.map, gameData.players.Select(p => p.civilization).ToList(),
			gameData.governments, gameData.techs, gameData.rules, new HashSet<Alliance>());
		Assert.True(loaded.hasRespawned);
		Assert.Equal(10, fixture.ruleset.Rules.StartingTreasury);
	}
}
