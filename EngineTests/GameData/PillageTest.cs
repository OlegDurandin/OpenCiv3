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

	private class AlwaysHits : System.Random {
		public override double NextDouble() => 0;
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async System.Threading.Tasks.Task ShellingStripsRailsThenFieldsThenFortifications(bool craters) {
		square.overlays.Add(Improvement(RAILROAD));
		square.overlays.Add(Improvement(MINE));
		square.overlays.Add(Improvement(FORTRESS));
		var gun = Spawn(human, "Catapult", square.neighbors.Values.First());
		if (craters) gun.unitType.flags.Add(C7GameData.Save.SaveUnitPrototype.Flag.CreateCraters);
		else gun.unitType.flags.Remove(C7GameData.Save.SaveUnitPrototype.Flag.CreateCraters);
		var rng = C7GameData.GameData.rng;
		try {
			C7GameData.GameData.rng = new AlwaysHits();
			await gun.Bombard(square);
			Assert.True(square.HasRoad());
			Assert.False(square.HasRailroad());
			Assert.Contains(MINE, Improvements(square));
			Assert.False(square.HasCraters());
			gun.OnBeginTurn();
			await gun.Bombard(square);
			Assert.Equal([FORTRESS], Improvements(square));
			Assert.Equal(craters, square.HasCraters());
			gun.OnBeginTurn();
			await gun.Bombard(square);
			Assert.Empty(Improvements(square));
		} finally {
			C7GameData.GameData.rng = rng;
		}
	}

	[Fact]
	public async System.Threading.Tasks.Task ForeignAirfieldOutsideBordersNeedsWarAndRespectsLockedPeace() {
		square.overlays.Add(Improvement(AIRFIELD));
		square.airfieldOwner = enemy.id;
		var gun = Spawn(human, "Catapult", square.neighbors.Values.First());
		Assert.Null(square.OwningPlayer());
		Assert.True(gun.CanBombardTile(square, out var kind));
		Assert.Same(enemy, gun.BombardVictim(square, kind));
		await gun.Bombard(square);
		Assert.False(gun.hasAttackedThisTurn);
		Assert.True(square.HasAirfield);
		human.alliance = enemy.alliance = new Alliance(1, "League");
		Assert.False(gun.CanBombardTile(square));
	}

	[Fact]
	public void AQueuedStrikeDoesNotSwitchFromAnArmyToTheRoadUnderIt() {
		human.DeclareWarOn(enemy, gameData.turn);
		var gun = Spawn(human, "Catapult", square.neighbors.Values.First());
		square.overlays.Add(Improvement(ROAD));
		var soldier = Spawn(enemy, "Infantry", square);
		Assert.True(gun.CanBombardTile(square, out var kind));
		Assert.Equal(MapUnit.BombardTarget.Unit, kind);
		var order = new MsgBombard(gun, square, kind);
		square.unitsOnTile.Remove(soldier);
		order.process();
		Assert.False(gun.hasAttackedThisTurn);
		Assert.True(square.HasRoad());
	}

	[Fact]
	public async System.Threading.Tasks.Task NeutralSoldiersCanBePreviewedButNotHitUntilWarIsDeclared() {
		var gun = Spawn(human, "Catapult", square.neighbors.Values.First());
		Spawn(enemy, "Infantry", square);
		Assert.True(gun.CanBombardTile(square, out var kind));
		Assert.Same(enemy, gun.BombardVictim(square, kind));
		await gun.Bombard(square);
		Assert.False(gun.hasAttackedThisTurn);
		human.DeclareWarOn(enemy, gameData.turn);
		await gun.Bombard(square);
		Assert.True(gun.hasAttackedThisTurn);
	}

	[Fact]
	public void LoadedSoldiersAreNeverSeparateBombardmentTargets() {
		var sea = gameData.map.tiles.First(t => t.IsWater() && !t.unitsOnTile.Any());
		var ship = Spawn(enemy, "Galley", sea);
		var passenger = Spawn(enemy, "Infantry", sea);
		passenger.loadedOnUnitId = ship.id;
		var gun = Spawn(human, "Catapult", square.neighbors.Values.First());
		Assert.Same(ship, sea.FindTopDefenderForBombard(gun));
		ship.hitPointsRemaining = 1;
		Assert.Same(MapUnit.NONE, sea.FindTopDefenderForBombard(gun));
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

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async System.Threading.Tasks.Task AttackingAnImprovementCallsTheDefensivePartner(bool shelling) {
		CityInteractions.BuildCity(square.neighbors.Values.First(t => t.IsLand()), enemy, "Fields");
		square.overlays.Add(Improvement(ROAD));
		var partner = gameData.players.First(p => p != human && p != enemy && !p.isBarbarians && p.isIncludedInGame);
		partner.EnsureRelationshipExists(enemy);
		partner.EnsureRelationshipExists(human);
		Treaties.Sign(gameData, partner, enemy, new TradeOffer { mutualProtection = true });
		human.DeclareWarOn(enemy, gameData.turn);
		Assert.False(PlayerRelationship.AtWar(partner, human));
		if (shelling)
			await Spawn(human, "Catapult", square.neighbors.Values.First(t => !t.HasCity())).Bombard(square);
		else
			Assert.True(Spawn(human, "Warrior", square).Pillage());
		Assert.True(PlayerRelationship.AtWar(partner, human));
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
