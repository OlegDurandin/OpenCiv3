using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;
using static C7GameData.Tile.TileOverlays;

namespace EngineTests.GameData;

// Civ3's Pillage: one improvement at a time, the most advanced first; a
// railroad leaves a road and a barricade a fortress.
public class PillageTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player enemy;
	private readonly Tile square;

	public PillageTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		enemy = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		human.EnsureRelationshipExists(enemy);
		enemy.EnsureRelationshipExists(human);
		square = gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.OwningPlayer() == null && t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity()));
	}

	private TerrainImprovement Improvement(string key) => gameData.terrainImprovements.Find(i => i.key == key);

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(u => u.name == unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	private string[] Improvements(Tile tile) => tile.overlays.GetManMadeImprovements().Select(i => i.key).OrderBy(k => k).ToArray();

	[Fact]
	public void LandCombatUnitsPillage() {
		square.overlays.Add(Improvement(ROAD));

		Assert.True(Spawn(human, "Warrior", square).CanPillage());
		Assert.False(Spawn(human, "Worker", square).CanPillage());
		Assert.Contains(UnitAction.Pillage, Spawn(human, "Spearman", square).GetAvailableActions());
	}

	[Fact]
	public void TheMostAdvancedImprovementGoesFirst() {
		square.overlays.Add(Improvement(RAILROAD));
		square.overlays.Add(Improvement(MINE));
		square.overlays.Add(Improvement(FORTRESS));
		MapUnit warrior = Spawn(human, "Warrior", square);

		string[][] expected = [
			[FORTRESS, MINE, ROAD],
			[FORTRESS, MINE],
			[FORTRESS],
			[],
		];
		foreach (string[] left in expected) {
			Assert.True(warrior.Pillage());
			Assert.Equal(left.OrderBy(k => k).ToArray(), Improvements(square));
			warrior.OnBeginTurn();
		}
		Assert.False(warrior.CanPillage());
	}

	[Fact]
	public void ABarricadeBecomesAFortress() {
		square.overlays.Add(Improvement(FORTRESS));
		square.overlays.Add(Improvement(BARRICADE));

		Assert.True(Spawn(human, "Warrior", square).Pillage());

		Assert.Equal([FORTRESS], Improvements(square));
	}

	[Fact]
	public void PillagingTakesTheTurn() {
		square.overlays.Add(Improvement(ROAD));
		MapUnit horseman = Spawn(human, "Horseman", square);

		horseman.Pillage();

		Assert.False(horseman.movementPoints.canMove);
	}

	[Fact]
	public void NotInACity() {
		CityInteractions.BuildCity(square, human, "Roadtown");
		square.overlays.Add(Improvement(ROAD));

		Assert.False(Spawn(human, "Warrior", square).CanPillage());
	}

	[Fact]
	public void OnlyTheSquaresOfAnEnemy() {
		Tile site = square.neighbors.Values.First(t => t.IsLand());
		CityInteractions.BuildCity(site, enemy, "Fields");
		square.overlays.Add(Improvement(IRRIGATION));
		Assert.Equal(enemy, square.OwningPlayer());
		MapUnit warrior = Spawn(human, "Warrior", square);

		Assert.False(warrior.CanPillage());

		human.DeclareWarOn(enemy, gameData.turn);

		Assert.True(warrior.Pillage());
		Assert.Empty(Improvements(square));
	}

	[Fact]
	public void TheAiPillagesWhereItStandsInEnemyLand() {
		Tile site = square.neighbors.Values.First(t => t.IsLand());
		CityInteractions.BuildCity(site, human, "Victim");
		square.overlays.Add(Improvement(MINE));
		enemy.DeclareWarOn(human, gameData.turn);
		Spawn(enemy, "Warrior", square);

		Assert.Equal(1, PlayerAI.PillageEnemySquares(enemy));
		Assert.Empty(Improvements(square));
	}
}
