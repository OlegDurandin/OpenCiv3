using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3's retreat: a fast unit losing to a slow one gets away with its last
// hit point, with the chance its retreat bonus over 50 plus the opponent's;
// a defender goes to the square behind it or one beside that.
public class RetreatTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player enemy;
	private readonly Tile from;
	private readonly Tile target;
	private readonly TileDirection direction;

	public RetreatTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		enemy = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		human.DeclareWarOn(enemy, 0);

		// A battlefield of free land two squares around.
		target = gameData.map.tiles.First(t => t.IsLand() && !t.HasCity() && t.unitsOnTile.Count == 0
			&& t.GetTilesWithinRankDistance(3).All(n => Tile.IsTileValid(n) && n.IsLand() && !n.HasCity() && n.unitsOnTile.Count == 0));
		direction = TileDirection.EAST;
		from = target.neighbors[direction.Reversed()];
	}

	private UnitPrototype Proto(string name) => gameData.unitPrototypes.Find(p => p.name == name);

	private ExperienceLevel Level(int index) => gameData.experienceLevels[index];

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		MapUnit unit = gameData.SpawnUnit(owner, Proto(name), tile);
		unit.OnBeginTurn();
		return unit;
	}

	// A fast unit that gets away whenever it may.
	private MapUnit CertainRetreater(Player owner, Tile tile) {
		MapUnit horseman = Spawn(owner, "Horseman", tile);
		horseman.experienceLevel = new ExperienceLevel("test", "Test", 3, 1.0, 0.0);
		horseman.hitPointsRemaining = 3;
		return horseman;
	}

	private MapUnit Overwhelming(Player owner, string name, Tile tile) {
		MapUnit unit = Spawn(owner, name, tile);
		unit.hitPointsRemaining = 1000;
		return unit;
	}

	[Theory]
	[InlineData(true, 0, CombatResult.AttackerRetreated)]
	[InlineData(false, 1154, CombatResult.DefenderRetreated)]
	public async Task FastUnitWithdrawsOnReachingOneHpBeforeAnotherRound(bool attacking, int seed, CombatResult result) {
		var fast = CertainRetreater(attacking ? human : enemy, attacking ? from : target);
		var slow = Spawn(attacking ? enemy : human, "Warrior", attacking ? target : from);
		slow.experienceLevel = Level(1);
		fast.hitPointsRemaining = slow.hitPointsRemaining = 2;
		var attacker = attacking ? fast : slow;
		var defender = attacking ? slow : fast;
		human.tileKnowledge.AddTilesToKnown([from, target], false);
		human.tileKnowledge.activeTiles.Add(target);
		var previous = C7GameData.GameData.rng;
		try {
			var stream = new GameRandom((ulong)seed, true);
			C7GameData.GameData.rng = stream;
			var reference = new GameRandom((ulong)seed, true);
			Assert.Equal(attacking ? 0 : 1023, reference.Next(1024));
			reference.Next(100);

			double p = MapUnit.RoundWinChance(attacker.StrengthVersus(defender, CombatRole.Attack, direction),
				defender.StrengthVersus(attacker, CombatRole.Defense, direction));
			// With two HP each, a first hit on the fast unit ends combat.
			double win = attacking ? p * (p + (1 - p) * p) : p + (1 - p) * p * p;
			Assert.Equal(win, attacker.PreviewAttack(target).WinChance.Value, 10);
			Assert.Equal((ulong)seed, stream.State);
			Assert.Equal(result, await attacker.Fight(defender));
			Assert.Equal((1, 2), (fast.hitPointsRemaining, slow.hitPointsRemaining));
			Assert.Equal(reference.State, stream.State);
		} finally {
			C7GameData.GameData.rng = previous;
		}
	}

	[Fact]
	public void ForecastOnlyRulesOutRetreatWhenTheBlockersAreVisible() {
		var attacker = Spawn(human, "Warrior", from);
		var defender = CertainRetreater(enemy, target);
		Tile[] exits = [target.neighbors[direction], target.neighbors[direction.RotatedClockwise45Degrees()],
			target.neighbors[direction.RotatedCounterClockwise45Degrees()]];
		human.tileKnowledge.AddTilesToKnown([from, target, .. exits], false);
		human.tileKnowledge.activeTiles.Add(target);
		double open = attacker.PreviewAttack(target).WinChance.Value;
		var third = gameData.players.First(p => p.isBarbarians);
		foreach (var tile in exits) {
			Spawn(third, "Warrior", tile);
			human.tileKnowledge.activeTiles.Remove(tile);
		}
		Assert.Null(defender.RetreatDirection(direction));
		Assert.Equal(open, attacker.PreviewAttack(target).WinChance.Value);
		foreach (var tile in exits)
			human.tileKnowledge.activeTiles.Add(tile);
		Assert.True(attacker.PreviewAttack(target).WinChance.Value < open);
	}

	[Fact]
	public void ForecastRespectsWheeledExitsOnlyWhenTheRoadIsVisible() {
		var attacker = Spawn(human, "Warrior", from);
		var defender = CertainRetreater(enemy, target);
		defender.unitType.flags.Add(SaveUnitPrototype.Flag.Wheeled);
		Tile[] exits = [target.neighbors[direction], target.neighbors[direction.RotatedClockwise45Degrees()],
			target.neighbors[direction.RotatedCounterClockwise45Degrees()]];
		human.tileKnowledge.AddTilesToKnown([from, target, .. exits], false);
		human.tileKnowledge.activeTiles.Add(target);
		var mountains = gameData.terrainTypes.First(t => t.Key == "mountains");
		foreach (var tile in exits) {
			tile.overlayTerrainType = mountains;
			tile.overlays.Clear();
			human.tileKnowledge.activeTiles.Add(tile);
		}
		Assert.Null(defender.RetreatDirection(direction));
		double blocked = attacker.PreviewAttack(target).WinChance.Value;
		human.tileKnowledge.activeTiles.Remove(exits[0]);
		double unknown = attacker.PreviewAttack(target).WinChance.Value;
		Assert.True(unknown > blocked);
		exits[0].overlays.Add(gameData.Terraforms.First(t => t.ProvidesRoad()).Improvement);
		Assert.Equal(direction, defender.RetreatDirection(direction));
		Assert.Equal(unknown, attacker.PreviewAttack(target).WinChance.Value);
		human.tileKnowledge.activeTiles.Add(exits[0]);
		Assert.Equal(unknown, attacker.PreviewAttack(target).WinChance.Value);

		// Opening the road doesn't waive another terrain restriction.
		defender.unitType.flags.Add(SaveUnitPrototype.Flag.Enslave);
		mountains.impassableTo[SaveUnitPrototype.Flag.Enslave] = [];
		Assert.Null(defender.RetreatDirection(direction));
		Assert.Equal(blocked, attacker.PreviewAttack(target).WinChance.Value);
	}

	[Fact]
	public void BarbarianHorsemenCannotWithdraw() {
		var barbarians = gameData.players.First(p => p.isBarbarians);
		var horseman = CertainRetreater(barbarians, target);
		Assert.Equal(0, horseman.RetreatChance(Spawn(human, "Warrior", from), false));
	}

	[Fact]
	public void TheChanceIsTheBonusOverFiftyPlusTheOpponents() {
		Assert.Equal([0.34, 0.5, 0.58, 0.66], gameData.experienceLevels.Select(l => l.retreatChance));
		MapUnit horseman = Spawn(human, "Horseman", target);
		MapUnit spearman = Spawn(enemy, "Spearman", from);

		horseman.experienceLevel = Level(1);
		spearman.experienceLevel = Level(1);
		Assert.Equal(0.5, horseman.RetreatChance(spearman, false), 3);

		horseman.experienceLevel = Level(3);
		spearman.experienceLevel = Level(0);
		Assert.Equal(66.0 / 84, horseman.RetreatChance(spearman, false), 3);

		horseman.experienceLevel = Level(0);
		spearman.experienceLevel = Level(3);
		Assert.Equal(34.0 / 116, horseman.RetreatChance(spearman, false), 3);
	}

	[Fact]
	public void OnlyTheFastRetreatAndNotFromTheFast() {
		MapUnit horseman = Spawn(human, "Horseman", target);
		Assert.Equal(0, horseman.RetreatChance(Spawn(enemy, "Horseman", from), false));
		Assert.Equal(0, Spawn(enemy, "Spearman", from).RetreatChance(horseman, true));
		Assert.True(horseman.RetreatChance(Spawn(enemy, "Spearman", from), false) > 0);
	}

	[Fact]
	public async Task ADefenderGetsAwayToTheSquareBehindIt() {
		MapUnit attacker = Overwhelming(enemy, "Spearman", from);
		MapUnit horseman = CertainRetreater(human, target);

		Assert.Equal(CombatResult.DefenderRetreated, await attacker.Fight(horseman));

		Assert.Equal(target.neighbors[direction], horseman.location);
		Assert.Equal(1, horseman.hitPointsRemaining);
	}

	[Fact]
	public async Task ExhaustedDefenderActuallyLeavesTheBattlefield() {
		MapUnit attacker = Overwhelming(enemy, "Spearman", from);
		MapUnit horseman = CertainRetreater(human, target);
		horseman.movementPoints.onConsumeAll();
		Assert.False(await horseman.Move(direction));
		Assert.Equal(CombatResult.DefenderRetreated, await attacker.Fight(horseman));
		Assert.DoesNotContain(horseman, target.unitsOnTile);
		Assert.Same(target.neighbors[direction], horseman.location);
		Assert.Contains(horseman, horseman.location.unitsOnTile);
		Assert.False(horseman.movementPoints.canMove);
		Assert.False(attacker.wonWithoutPromotion);
	}

	[Fact]
	public async Task ForcedRetreatCancelsOrdersFromTheOldSquare() {
		MapUnit attacker = Overwhelming(enemy, "Spearman", from);
		MapUnit horseman = CertainRetreater(human, target);
		Tile step = target.neighbors[TileDirection.NORTHWEST];
		horseman.path = new TilePath(step, new System.Collections.Generic.Queue<Tile>([step])) { GroupId = System.Guid.NewGuid() };
		horseman.isAutomated = true;
		horseman.automation = MapUnit.AutomationMode.Explore;

		Assert.Equal(CombatResult.DefenderRetreated, await attacker.Fight(horseman));
		Assert.Same(TilePath.NONE, horseman.path);
		Assert.False(horseman.isAutomated);
		Assert.Equal(MapUnit.AutomationMode.None, horseman.automation);
	}

	[Fact]
	public async Task NeutralTroopsCannotCoverTheDefendersWorker() {
		Player neutral = gameData.players.First(p => !p.isBarbarians && p != human && p != enemy);
		MapUnit attacker = Overwhelming(enemy, "Spearman", from);
		MapUnit horseman = CertainRetreater(human, target);
		MapUnit worker = Spawn(human, "Worker", target);
		MapUnit bystander = Spawn(neutral, "Warrior", target);

		Assert.Equal(CombatResult.DefenderKilled, await attacker.Fight(horseman));
		Assert.Same(enemy, worker.owner);
		Assert.Same(neutral, bystander.owner);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ForeignWorkersDoNotBlockRetreatAndSurrenderOnlyToTheirEnemy(bool atWar) {
		Player third = gameData.players.First(p => !p.isBarbarians && p != human && p != enemy);
		if (atWar) enemy.DeclareWarOn(third, 0);
		MapUnit attacker = Overwhelming(enemy, "Spearman", from);
		MapUnit horseman = CertainRetreater(human, target);
		MapUnit worker = Spawn(third, "Worker", target);

		Assert.Equal(CombatResult.DefenderRetreated, await attacker.Fight(horseman));
		Assert.Same(target, worker.location);
		Assert.Same(atWar ? enemy : third, worker.owner);
	}

	[Fact]
	public async Task WithTheSquareBehindTakenItGoesToOneBeside() {
		Tile behind = target.neighbors[direction];
		Spawn(enemy, "Warrior", behind);
		MapUnit attacker = Overwhelming(enemy, "Spearman", from);
		MapUnit horseman = CertainRetreater(human, target);

		Assert.Equal(CombatResult.DefenderRetreated, await attacker.Fight(horseman));

		Assert.Contains(horseman.location, new[] {
			target.neighbors[direction.RotatedClockwise45Degrees()],
			target.neighbors[direction.RotatedCounterClockwise45Degrees()],
		});
		Assert.DoesNotContain(horseman, behind.unitsOnTile);
	}

	[Fact]
	public async Task SurroundedItFightsToTheEnd() {
		foreach (TileDirection d in new[] { direction, direction.RotatedClockwise45Degrees(), direction.RotatedCounterClockwise45Degrees() }) {
			Spawn(enemy, "Warrior", target.neighbors[d]);
		}
		MapUnit attacker = Overwhelming(enemy, "Spearman", from);
		MapUnit horseman = CertainRetreater(human, target);

		Assert.Equal(CombatResult.DefenderKilled, await attacker.Fight(horseman));
	}

	[Fact]
	public async Task NoRetreatFromAnOpponentDownToItsLastHitPoint() {
		MapUnit attacker = Spawn(enemy, "Spearman", from);
		attacker.hitPointsRemaining = 1;
		MapUnit horseman = CertainRetreater(human, target);
		horseman.hitPointsRemaining = 2;
		// The horseman loses the first round and would get away; the
		// spearman, already at one hit point, doesn't let it.
		attacker.experienceLevel = new ExperienceLevel("test", "Test", 1, 0, 0);
		Proto("Spearman").attack = 1000;

		CombatResult result = await attacker.Fight(horseman);

		Assert.NotEqual(CombatResult.DefenderRetreated, result);
	}

	[Fact]
	public async Task AUnitStartingAtOneHitPointDoesntRetreat() {
		MapUnit attacker = CertainRetreater(human, from);
		attacker.hitPointsRemaining = 1;
		MapUnit defender = Overwhelming(enemy, "Spearman", target);

		Assert.Equal(CombatResult.AttackerKilled, await attacker.Fight(defender));
	}

	[Fact]
	public async Task AnAttackerGetsAwayWhereItStood() {
		MapUnit attacker = CertainRetreater(human, from);
		MapUnit defender = Overwhelming(enemy, "Spearman", target);

		Assert.Equal(CombatResult.AttackerRetreated, await attacker.Fight(defender));

		Assert.Equal(from, attacker.location);
		Assert.Equal(1, attacker.hitPointsRemaining);
	}

	[Fact]
	public async Task ADefenderInACityStands() {
		CityInteractions.BuildCity(target, human, "Holdout");
		MapUnit attacker = Overwhelming(enemy, "Spearman", from);
		MapUnit horseman = CertainRetreater(human, target);

		Assert.Equal(CombatResult.DefenderKilled, await attacker.Fight(horseman));
	}
}
