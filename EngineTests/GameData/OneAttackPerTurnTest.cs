using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// In Civ3 a unit can attack (or bombard) only once per turn, unless it has
// the Blitz ability.
public class OneAttackPerTurnTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player barbarians;

	public OneAttackPerTurnTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		// Engine message queue is static; parallelization is disabled repo-wide (XunitSettings.cs)
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		barbarians = gameData.players.First(p => p.isBarbarians);
	}

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(u => u.name == unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	// Puts a unit of ours next to a barbarian warrior on empty land away from
	// our start and returns both, plus the direction from ours to the enemy.
	private (MapUnit ours, MapUnit enemy, TileDirection direction) SetUpBattle(string ourUnit) {
		Tile start = human.units[0].location;

		static bool IsFree(Tile t) => t.IsLand() && t.unitsOnTile.Count == 0 && !t.HasCity();
		foreach (Tile from in start.GetTilesWithinRankDistance(4).Where(t => t.DistanceTo(start) >= 2 && IsFree(t))) {
			foreach (KeyValuePair<TileDirection, Tile> neighbor in from.neighbors) {
				if (!IsFree(neighbor.Value) || neighbor.Value.DistanceTo(start) < 2)
					continue;

				MapUnit ours = Spawn(human, ourUnit, from);
				MapUnit enemy = Spawn(barbarians, "Warrior", neighbor.Value);
				return (ours, enemy, neighbor.Key);
			}
		}
		throw new System.Exception("no free spot for a battle near the human start");
	}

	[Fact]
	public void BlitzIsImportedForTheRightUnits() {
		UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(u => u.name == name);

		Assert.True(Unit("Tank").blitz);
		Assert.True(Unit("Modern Armor").blitz);
		Assert.True(Unit("Cossack").blitz);
		Assert.False(Unit("Warrior").blitz);
		Assert.False(Unit("Cavalry").blitz);
		Assert.False(Unit("Catapult").blitz);
	}

	[Fact]
	public async Task AttackingMarksTheUnit() {
		(MapUnit ours, _, TileDirection direction) = SetUpBattle("Swordsman");
		Assert.True(ours.CanAttackThisTurn());

		await ours.Move(direction);

		Assert.True(ours.hasAttackedThisTurn);
	}

	[Fact]
	public async Task UnitWithoutBlitzCannotAttackTwice() {
		(MapUnit ours, MapUnit enemy, TileDirection direction) = SetUpBattle("Swordsman");
		ours.hasAttackedThisTurn = true;
		Tile startTile = ours.location;
		float movementBefore = ours.movementPoints.remaining;

		bool alive = await ours.Move(direction);

		// No combat happened: nobody was hurt, nothing moved and no movement was spent.
		Assert.True(alive);
		Assert.False(ours.CanAttackThisTurn());
		Assert.Equal(startTile, ours.location);
		Assert.Equal(movementBefore, ours.movementPoints.remaining);
		Assert.Equal(ours.maxHitPoints, ours.hitPointsRemaining);
		Assert.Equal(enemy.maxHitPoints, enemy.hitPointsRemaining);
		Assert.Contains(enemy, barbarians.units);
	}

	[Fact]
	public async Task BlitzUnitCanAttackAgain() {
		(MapUnit ours, MapUnit enemy, TileDirection direction) = SetUpBattle("Tank");
		ours.hasAttackedThisTurn = true;
		Assert.True(ours.CanAttackThisTurn());

		await ours.Move(direction);

		// A fight happened: somebody lost hit points.
		bool someoneHurt = ours.hitPointsRemaining < ours.maxHitPoints || enemy.hitPointsRemaining < enemy.maxHitPoints;
		Assert.True(someoneHurt);
	}

	[Fact]
	public void NewTurnAllowsAnotherAttack() {
		(MapUnit ours, _, _) = SetUpBattle("Swordsman");
		ours.hasAttackedThisTurn = true;

		ours.OnBeginTurn();

		Assert.False(ours.hasAttackedThisTurn);
		Assert.True(ours.CanAttackThisTurn());
	}

	[Fact]
	public void BombardCountsAsTheAttack() {
		(MapUnit catapult, MapUnit enemy, _) = SetUpBattle("Catapult");
		Assert.True(catapult.CanBombardTile(enemy.location));

		catapult.hasAttackedThisTurn = true;

		Assert.False(catapult.CanBombardTile(enemy.location));
	}

	[Fact]
	public void AttackStateIsSaved() {
		(MapUnit ours, _, _) = SetUpBattle("Swordsman");
		ours.hasAttackedThisTurn = true;

		Assert.True(new SaveUnit(ours).hasAttackedThisTurn);
	}
}
