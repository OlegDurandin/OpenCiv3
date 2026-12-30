using System.Linq;
using C7Engine;
using C7Engine.Pathing;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class CombatPreviewTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player human, enemy;
	private readonly Tile from, to;

	public CombatPreviewTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		human = game.players.First(p => p.isHuman);
		enemy = game.players.First(p => p.isBarbarians);
		static bool Open(Tile t) => Tile.IsTileValid(t) && t.IsLand() && !t.HasCity() && !t.unitsOnTile.Any();
		from = game.map.tiles.First(t => Open(t) && t.neighbors.TryGetValue(TileDirection.EAST, out var next) && Open(next));
		to = from.neighbors[TileDirection.EAST];
		to.riverWest = false;
		human.tileKnowledge.AddTilesToKnown([from, to], false);
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private MapUnit Spawn(Player owner, string type, Tile tile, int hp = 3) {
		game.SpawnUnit(owner, game.unitPrototypes.First(p => p.name == type), tile);
		var unit = owner.units.Last();
		unit.OnBeginTurn();
		unit.hitPointsRemaining = hp;
		human.tileKnowledge.activeTiles.Add(to);
		return unit;
	}

	private static double ExpectedHit(double a, double d) {
		int threshold = (int)(1024m * (decimal)d / ((decimal)a + (decimal)d));
		return 1 - System.Math.Clamp(threshold, 1, 1023) / 1024.0;
	}

	private static double Round(MapUnit attacker, MapUnit defender) {
		double a = attacker.StrengthVersus(defender, CombatRole.Attack, TileDirection.EAST);
		double d = defender.StrengthVersus(attacker, CombatRole.Defense, TileDirection.EAST);
		return ExpectedHit(a, d);
	}

	[Theory]
	[InlineData(2, 1, 683)]
	[InlineData(1, 2, 342)]
	[InlineData(1, 1.35, 436)]
	[InlineData(1, 10000, 1)]
	[InlineData(10000, 1, 1023)]
	public void DefenderGetsTheLowRollsOnThe1024PointScale(double attack, double defense, int wins) {
		Assert.Equal(wins / 1024.0, MapUnit.RoundWinChance(attack, defense));
	}

	[Theory]
	[InlineData(24, 340, CombatResult.AttackerKilled)]
	[InlineData(565, 341, CombatResult.DefenderKilled)]
	public async System.Threading.Tasks.Task ConquestsRoundUsesTheExactThreshold(int seed, int roll, CombatResult result) {
		game.gameDifficulty.AttackBonusAgainstBarbarians = 0;
		to.overlayTerrainType.defenseBonus = default;
		var attacker = Spawn(human, "Archer", from, 1);
		var defender = Spawn(enemy, "Warrior", to, 1);
		Assert.Equal(roll, new GameRandom((ulong)seed, true).Next(1024));
		var previous = C7GameData.GameData.rng;
		try {
			var stream = new GameRandom((ulong)seed, true);
			C7GameData.GameData.rng = stream;
			Assert.Equal(683 / 1024.0, attacker.PreviewAttack(to).WinChance);
			Assert.Equal((ulong)seed, stream.State);
			Assert.Equal(result, await attacker.Fight(defender));
		} finally {
			C7GameData.GameData.rng = previous;
		}
	}

	[Fact]
	public void DefensiveShotIgnoresTheAttackersTerrainAndFortification() {
		game.gameDifficulty.AttackBonusAgainstBarbarians = 0;
		var attacker = Spawn(human, "Warrior", from);
		var support = Spawn(enemy, "Catapult", to);
		attacker.isFortified = true;
		from.overlayTerrainType.defenseBonus = new StrengthBonus("Test terrain", 0.5);
		Assert.Equal(1, attacker.StrengthVersus(support, CombatRole.DefensiveBombardDefense, TileDirection.WEST));
		Assert.True(attacker.StrengthVersus(support, CombatRole.BombardDefense, TileDirection.WEST) > 1);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(25)]
	[InlineData(800)]
	public void DifficultyAgainstBarbariansAffectsBothSidesOfRegularCombatAndPreview(int percent) {
		var ours = Spawn(human, "Warrior", from, 1);
		var barbarian = Spawn(enemy, "Warrior", to, 1);
		var rival = game.players.First(p => !p.isHuman && !p.isBarbarians);
		rival.corruptionDifficultyIndex = game.difficulties.Count;
		game.difficulties.Add(new Difficulty { AttackBonusAgainstBarbarians = 200 });
		var theirs = Spawn(rival, "Warrior", from);
		game.gameDifficulty.AttackBonusAgainstBarbarians = percent;
		double bonus = percent / 100.0;

		Assert.Equal(1 + bonus, ours.StrengthVersus(barbarian, CombatRole.Attack, null), 8);
		Assert.Equal(3, theirs.StrengthVersus(barbarian, CombatRole.Attack, null), 8);
		Assert.Equal(1, barbarian.StrengthVersus(ours, CombatRole.Attack, null), 8);
		Assert.Equal(1, ours.StrengthVersus(theirs, CombatRole.Attack, null), 8);
		double normal = ours.StrengthVersus(theirs, CombatRole.Defense, null);
		Assert.Equal(normal + bonus, ours.StrengthVersus(barbarian, CombatRole.Defense, null), 8);
		double defense = barbarian.StrengthVersus(ours, CombatRole.Defense, TileDirection.EAST);
		Assert.Equal(ExpectedHit(1 + bonus, defense), ours.PreviewAttack(to).WinChance.Value, 8);
	}

	// Exercise the actual battle loop. A forecast is for the first
	// defender, including retreat, not for occupation of the square.
	[Theory]
	[InlineData("Warrior", false, false, false)]
	[InlineData("Warrior", false, false, true)]
	[InlineData("Horseman", true, false, false)]
	[InlineData("Horseman", true, false, true)]
	[InlineData("Swordsman", true, true, false)]
	[InlineData("Swordsman", true, true, true)]
	public async System.Threading.Tasks.Task ForecastMatchesSeededBattles(string type, bool river, bool fire, bool conquests) {
		const int trials = 1024;
		var previous = C7GameData.GameData.rng;
		C7GameData.GameData.rng = new GameRandom(20261227, conquests);
		try {
			game.gameDifficulty.AttackBonusAgainstBarbarians = 0;
			to.riverWest = river;
			double expected = 0;
			int wins = 0;
			for (int i = 0; i < trials; i++) {
				var attacker = Spawn(human, type, from);
				var defender = Spawn(enemy, "Spearman", to);
				defender.isFortified = fire;
				var artillery = fire ? Spawn(enemy, "Catapult", to) : null;
				var preview = attacker.PreviewAttack(to);
				Assert.Same(defender, preview?.Defender);
				expected += preview.WinChance.Value;
				var result = await attacker.Fight(defender);
				Assert.NotEqual(CombatResult.Impossible, result);
				if (result.AttackerWon()) ++wins;
				foreach (var unit in new[] { attacker, defender, artillery })
					if (unit != null && game.mapUnits.Contains(unit)) game.RemoveUnit(unit);
				EngineStorage.messagesToUI.Clear();
			}
			// Four standard deviations even at p = 0.5.
			Assert.InRange(wins, expected - 2 * System.Math.Sqrt(trials), expected + 2 * System.Math.Sqrt(trials));
		} finally {
			C7GameData.GameData.rng = previous;
		}
	}

	[Fact]
	public void PreviewUsesAllRoundsAndDoesNotAdvanceTheGame() {
		var attacker = Spawn(human, "Swordsman", from, 2);
		var defender = Spawn(enemy, "Spearman", to, 2);
		double p = Round(attacker, defender);
		var state = game.RandomState;
		// Best of three. A round win alone is not a battle win.
		for (int i = 0; i < 5; i++)
			Assert.Equal(p * p + 2 * p * p * (1 - p), attacker.PreviewAttack(to).WinChance.Value, 10);
		Assert.Equal(state, game.RandomState);
		Assert.False(attacker.hasAttackedThisTurn);
		Assert.Equal(2, defender.hitPointsRemaining);
		Assert.Equal(2, attacker.hitPointsRemaining);
		Assert.True(attacker.CanBeActive());
	}

	[Fact]
	public void UsesTheActualDefenderAndDirectionalBonuses() {
		var attacker = Spawn(human, "Warrior", from);
		Spawn(enemy, "Warrior", to, 1);
		var defender = Spawn(enemy, "Spearman", to);
		var open = attacker.PreviewAttack(to);
		Assert.Same(defender, open.Defender);
		defender.isFortified = true;
		var fortified = attacker.PreviewAttack(to);
		Assert.True(fortified.WinChance < open.WinChance);
		to.riverWest = true;
		Assert.True(attacker.PreviewAttack(to).WinChance < fortified.WinChance);
	}

	[Fact]
	public void DefensiveFireIsWeightedWithoutExpendingTheShot() {
		var attacker = Spawn(human, "Warrior", from, 2);
		Spawn(enemy, "Spearman", to);
		double unhurt = attacker.PreviewAttack(to).WinChance.Value;
		attacker.hitPointsRemaining = 1;
		double hurt = attacker.PreviewAttack(to).WinChance.Value;
		var support = Spawn(enemy, "Catapult", to);
		Assert.Equal(hurt, attacker.PreviewAttack(to).WinChance.Value);
		attacker.hitPointsRemaining = 2;
		double shot = support.StrengthVersus(attacker, CombatRole.DefensiveBombard, TileDirection.WEST);
		double resistance = attacker.StrengthVersus(support, CombatRole.DefensiveBombardDefense, TileDirection.WEST);
		double chance = ExpectedHit(shot, resistance);
		Assert.Equal(chance * hurt + (1 - chance) * unhurt, attacker.PreviewAttack(to).WinChance.Value, 10);
		Assert.Equal(1, support.defensiveBombardsRemaining);
		support.defensiveBombardsRemaining = 0;
		Assert.Equal(unhurt, attacker.PreviewAttack(to).WinChance.Value);
	}

	[Fact]
	public void DefensiveFireUsesTheResistanceOfTheMemberWhoWouldTakeTheHit() {
		var army = Spawn(human, "Army", from);
		var attacker = Spawn(human, "Archer", from, 2);
		var guard = Spawn(human, "Pikeman", from, 2);
		attacker.BoardTransport(army);
		guard.BoardTransport(army);
		army.Wake();
		army.movementPoints.reset(1);
		Spawn(enemy, "Spearman", to, 2);
		double full = army.PreviewAttack(to).WinChance.Value;
		guard.hitPointsRemaining--;
		double wounded = army.PreviewAttack(to).WinChance.Value;
		guard.hitPointsRemaining++;
		var support = Spawn(enemy, "Catapult", to);
		double shot = support.StrengthVersus(guard, CombatRole.DefensiveBombard, TileDirection.WEST);
		double resistance = guard.StrengthVersus(support, CombatRole.DefensiveBombardDefense, TileDirection.WEST);
		Assert.True(full > wounded);
		double chance = ExpectedHit(shot, resistance);
		Assert.Equal(chance * wounded + (1 - chance) * full, army.PreviewAttack(to).WinChance.Value, 10);
		Assert.Equal(1, support.defensiveBombardsRemaining);
		Assert.Equal(4, army.CombatHitPoints());
	}

	[Fact]
	public void ArmyUsesTheHealthiestMemberAndBreaksTiesByStrength() {
		var army = Spawn(human, "Army", from);
		var weak = Spawn(human, "Warrior", from, 2);
		var strong = Spawn(human, "Swordsman", from, 1);
		weak.BoardTransport(army);
		strong.BoardTransport(army);
		army.Wake();
		army.movementPoints.reset(1);
		var defender = Spawn(enemy, "Spearman", to, 1);
		double weakLoss = 1 - Round(weak, defender);
		double strongLoss = 1 - Round(strong, defender);
		Assert.Equal(1 - weakLoss * strongLoss * weakLoss, army.PreviewAttack(to).WinChance.Value, 10);
		Assert.Equal(3, army.CombatHitPoints());
	}

	[Fact]
	public void HighlightsRespectFogAttackLimitsAndPeacefulGroups() {
		var attacker = Spawn(human, "Warrior", from);
		var other = Spawn(human, "Warrior", from);
		Spawn(enemy, "Warrior", to);
		var range = new MovementRange(attacker);
		Assert.Equal(MapUnit.Intent.Fight, range.AttackAt(to));
		Assert.False(range.Contains(to));
		Assert.Equal(MapUnit.Intent.Disabled, new MovementRange(attacker, new GroupMove([attacker, other])).AttackAt(to));
		attacker.hasAttackedThisTurn = true;
		Assert.False(range.Matches(attacker));
		Assert.Null(attacker.PreviewAttack(to));
		var tank = Spawn(human, "Tank", from);
		tank.hasAttackedThisTurn = true;
		Assert.NotNull(tank.PreviewAttack(to));
		human.tileKnowledge.activeTiles.Remove(to);
		Assert.Null(tank.PreviewAttack(to));
		Assert.Equal(MapUnit.Intent.Disabled, new MovementRange(tank).AttackAt(to));
	}

	[Fact]
	public void AForeignWorkerIsNotACombatAndPreviewDoesNotDeclareWar() {
		var attacker = Spawn(human, "Warrior", from);
		var neutral = game.players.First(p => !p.isHuman && !p.isBarbarians && p.IsAtPeaceWith(human));
		var worker = Spawn(neutral, "Worker", to);
		Assert.Equal(MapUnit.Intent.WarDeclaration, new MovementRange(attacker).AttackAt(to));
		var preview = attacker.PreviewAttack(to);
		Assert.Same(worker, preview.Defender);
		Assert.Null(preview.WinChance);
		Assert.True(human.IsAtPeaceWith(neutral));
	}
}
