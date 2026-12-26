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
	public async Task TankCanBlitzAfterClearingOpenGround() {
		var (tank, enemy, direction) = SetUpBattle("Tank");
		var target = enemy.location;
		// Keep the opponent a combatant but make every round deterministic.
		enemy.unitType.defense = 0;
		target.overlayTerrainType.movementCost = 1;
		var origin = tank.location;
		human.tileKnowledge.AddTilesToKnown([origin, target], false);
		human.tileKnowledge.activeTiles.Add(target);

		Assert.True(await tank.Move(direction));
		Assert.Same(target, tank.location);
		Assert.True(tank.hasAttackedThisTurn);
		Assert.Equal(1f, tank.movementPoints.remaining);

		Spawn(barbarians, "Warrior", origin);
		human.tileKnowledge.activeTiles.Add(origin);
		Assert.True(await tank.Move(direction.Reversed()));
		Assert.Same(origin, tank.location);
		Assert.False(tank.movementPoints.canMove);
	}

	[Theory]
	[InlineData(Tile.TileOverlays.ROAD, 1f / 3)]
	[InlineData(Tile.TileOverlays.RAILROAD, 0f)]
	public async Task RoadsDiscountTravelButAnAttackStillCostsOneMove(string improvement, float travelCost) {
		var (unit, enemy, direction) = SetUpBattle("Cavalry");
		var origin = unit.location;
		var target = enemy.location;
		enemy.unitType.defense = 0;
		var road = gameData.terrainImprovements.First(i => i.key == improvement);
		origin.overlays.Add(road);
		target.overlays.Add(road);
		human.knownTechs.Add(gameData.techs.First(t => t.EnablesBridges).id);
		human.tileKnowledge.AddTilesToKnown([origin, target], false);
		human.tileKnowledge.activeTiles.Add(target);

		Assert.True(await unit.Move(direction));
		Assert.Same(target, unit.location);
		Assert.Equal(2f, unit.movementPoints.remaining);
		Assert.True(await unit.Move(direction.Reversed()));
		Assert.Same(origin, unit.location);
		Assert.Equal(2f - travelCost, unit.movementPoints.remaining, 5);
	}

	[Theory]
	[InlineData(1, false, 2)]
	[InlineData(2, false, 1)]
	[InlineData(3, false, 0)]
	[InlineData(2, true, 2)]
	public async Task CavalryPaysForTheAdvanceOrOneAttack(int cost, bool anotherDefender, int remaining) {
		var (unit, enemy, direction) = SetUpBattle("Cavalry");
		var origin = unit.location;
		var target = enemy.location;
		enemy.unitType.defense = 0;
		target.overlayTerrainType.movementCost = cost;
		if (anotherDefender) Spawn(barbarians, "Warrior", target);
		human.tileKnowledge.AddTilesToKnown([origin, target], false);
		human.tileKnowledge.activeTiles.Add(target);

		Assert.True(await unit.Move(direction));
		Assert.Same(anotherDefender ? origin : target, unit.location);
		Assert.Equal((float)remaining, unit.movementPoints.remaining);
		Assert.False(unit.CanAttackThisTurn());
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
