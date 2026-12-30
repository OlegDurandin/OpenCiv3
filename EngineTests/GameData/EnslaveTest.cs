using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using QueryCiv3.Biq;
using Xunit;

namespace EngineTests.GameData;

// A victorious Privateer, Man-O-War or Javelin Thrower can turn the loser
// into a unit of its own.
public class EnslaveTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player us, them, barbarians;
	private readonly Random originalRng = C7GameData.GameData.rng;

	private class FixedRandom(double value) : Random {
		public override double NextDouble() => value;
	}

	public EnslaveTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		us = game.players.First(p => !p.isHuman && !p.isBarbarians);
		them = game.players.First(p => p != us && !p.isHuman && !p.isBarbarians);
		barbarians = game.players.First(p => p.isBarbarians);
		us.DeclareWarOn(them, 0);
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
		EngineStorage.messagesToUI.Clear();
	}

	private UnitPrototype Unit(string name) => game.unitPrototypes.Find(u => u.name == name);

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		MapUnit unit = game.SpawnUnit(owner, Unit(name), tile);
		unit.OnBeginTurn();
		return unit;
	}

	private (Tile from, Tile to) Battlefield(bool sea) {
		bool Free(Tile t) => Tile.IsTileValid(t) && t.IsWater() == sea && t.unitsOnTile.Count == 0 && !t.HasCity();
		Tile from = game.map.tiles.First(t => Free(t) && t.neighbors.Values.Any(Free));
		return (from, from.neighbors.Values.First(Free));
	}

	[Fact]
	public void TheRulesetHasThreeEnslavers() {
		Assert.Equal(["Javelin Thrower", "Man-O-War", "Privateer"],
			game.unitPrototypes.Where(u => u.enslaves).Select(u => u.name).Order());
		Assert.Equal("Worker", game.rules.SlaveUnit);
	}

	[Theory]
	[InlineData("Javelin Thrower", "Warrior", "Worker", false)]
	[InlineData("Privateer", "Galley", "Privateer", true)]
	[InlineData("Man-O-War", "Galley", "Man-O-War", true)]
	public async Task AWinningAttackerEnslavesTheLoserOnItsOwnTile(string captor, string victim, string slave, bool sea) {
		var (from, to) = Battlefield(sea);
		MapUnit attacker = Spawn(us, captor, from);
		MapUnit defender = Spawn(them, victim, to);
		// The odds of a round are above zero, so the attacker wins them all.
		C7GameData.GameData.rng = new FixedRandom(0);

		Assert.Equal(CombatResult.DefenderKilled, await attacker.Fight(defender));

		Assert.DoesNotContain(defender, game.mapUnits);
		Assert.Empty(to.unitsOnTile);
		MapUnit made = Assert.Single(from.unitsOnTile, u => u != attacker && u.unitType.name == slave);
		Assert.Same(us, made.owner);
		Assert.Same(them.civilization, made.nationality);
		Assert.True(made.IsCaptive());
		Assert.False(made.movementPoints.canMove);
	}

	[Fact]
	public async Task ADefenderEnslavesToo() {
		var (from, to) = Battlefield(sea: false);
		MapUnit attacker = Spawn(them, "Warrior", from);
		MapUnit defender = Spawn(us, "Javelin Thrower", to);
		attacker.hitPointsRemaining = 1;
		// Above any round's odds for the attacker the defender wins, then
		// the enslavement roll must succeed.
		C7GameData.GameData.rng = new SequenceRandom(.99, 0);

		Assert.Equal(CombatResult.AttackerKilled, await attacker.Fight(defender));

		Assert.Single(to.unitsOnTile, u => u.unitType.name == "Worker" && u.owner == us);
	}

	private class SequenceRandom(params double[] values) : Random {
		private int next;
		public override double NextDouble() => values[Math.Min(next++, values.Length - 1)];
	}

	[Theory]
	[InlineData(.32999, 1)]
	[InlineData(.33, 0)]
	public void EnslavementUsesThirtyThreePercent(double roll, int slaves) {
		var (from, to) = Battlefield(sea: false);
		MapUnit winner = Spawn(us, "Javelin Thrower", from);
		MapUnit loser = Spawn(them, "Warrior", to);
		C7GameData.GameData.rng = new FixedRandom(roll);

		winner.RollToEnslave(loser);

		Assert.Equal(slaves, from.unitsOnTile.Count - 1);
	}

	[Theory]
	[InlineData(9184, 32, 1)]
	[InlineData(10879, 33, 0)]
	public void ConquestsEnslavementUsesOneRollAtTheCutoff(int seed, int roll, int slaves) {
		var (from, to) = Battlefield(sea: false);
		MapUnit winner = Spawn(us, "Javelin Thrower", from);
		MapUnit loser = Spawn(them, "Warrior", to);
		var reference = new GameRandom((ulong)seed, true);
		Assert.Equal(roll, reference.Next(100));
		var stream = new GameRandom((ulong)seed, true);
		C7GameData.GameData.rng = stream;
		winner.RollToEnslave(loser);
		Assert.Equal(slaves, from.unitsOnTile.Count - 1);
		Assert.Equal(reference.State, stream.State);
	}

	[Fact]
	public void BarbariansAreEnslavedButDoNotEnslave() {
		var (from, to) = Battlefield(sea: true);
		MapUnit ours = Spawn(us, "Privateer", from);
		MapUnit theirs = Spawn(barbarians, "Privateer", to);
		C7GameData.GameData.rng = new FixedRandom(0);

		theirs.RollToEnslave(ours);
		Assert.Single(to.unitsOnTile);
		ours.RollToEnslave(theirs);
		Assert.Equal(2, from.unitsOnTile.Count);
	}

	[Fact]
	public void OtherUnitsDoNotEnslaveNorDrawARandomNumber() {
		var (from, to) = Battlefield(sea: false);
		MapUnit winner = Spawn(us, "Archer", from);
		MapUnit loser = Spawn(them, "Warrior", to);
		C7GameData.GameData.rng = new ThrowingRandom();
		winner.RollToEnslave(loser);
		Assert.Single(from.unitsOnTile);
	}

	private class ThrowingRandom : Random {
		public override double NextDouble() => throw new InvalidOperationException();
	}

	[Fact]
	public void AScenarioCanNameTheResultAndItSurvivesSaving() {
		Unit("Privateer").enslaveResult = "Galley";
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		Assert.Equal("Galley", loaded.unitPrototypes.Find(u => u.name == "Privateer").enslaveResult);

		var (from, to) = Battlefield(sea: true);
		MapUnit winner = Spawn(us, "Privateer", from);
		MapUnit loser = Spawn(them, "Galley", to);
		C7GameData.GameData.rng = new FixedRandom(0);
		winner.RollToEnslave(loser);
		Assert.Single(from.unitsOnTile, u => u.unitType.name == "Galley" && u.owner == us);

		// A land unit can't appear at sea.
		winner.unitType.enslaveResult = "Worker";
		winner.RollToEnslave(loser);
		Assert.Equal(2, from.unitsOnTile.Count);
	}

	[Fact]
	public void TheHumanPlayerIsTold() {
		Player human = game.players.First(p => p.isHuman);
		var (from, to) = Battlefield(sea: false);
		MapUnit winner = Spawn(human, "Javelin Thrower", from);
		MapUnit loser = Spawn(them, "Warrior", to);
		EngineStorage.messagesToUI.Clear();
		C7GameData.GameData.rng = new FixedRandom(0);
		winner.RollToEnslave(loser);
		var message = Assert.Single(EngineStorage.messagesToUI.OfType<MsgUnitEnslaved>());
		Assert.Equal(("Javelin Thrower", "Worker"), (message.captorName, message.slaveName));
	}

	// The bit the Conquests files set for exactly the enslaving units.
	[Theory]
	[InlineData(0, -1, false, null)]
	[InlineData(4, -1, true, null)]
	[InlineData(4, 0, true, "")]
	[InlineData(4, 9, true, null)]
	public void TheBiqAbilityIsImported(byte abilities, int result, bool enslaves, string expected) {
		PRTO prto = new() { EnslaveResults = result };
		MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref prto, 1))[174] = abilities;
		SaveUnitPrototype target = new();
		ImportCiv3.ImportEnslavement(target, prto, [new PRTO()]);
		Assert.Equal(enslaves, target.flags.Contains(SaveUnitPrototype.Flag.Enslave));
		Assert.Equal(expected, target.enslaveResult);
	}

	[Theory]
	[InlineData(15)]
	[InlineData(17)]
	public void OlderStandardGamesGainTheAbilityButScenariosDoNot(int revision) {
		SaveGame old = fixture.saveGame.Clone();
		old.RulesetRevision = revision;
		foreach (var unit in old.UnitPrototypes)
			unit.flags.Remove(SaveUnitPrototype.Flag.Enslave);
		old.ScenarioSearchPath = "Custom";
		Assert.Same(old, SaveUpgrade.FromRuleset(old, fixture.ruleset));
		old.ScenarioSearchPath = null;
		SaveGame upgraded = SaveUpgrade.FromRuleset(old, fixture.ruleset);
		Assert.Equal(3, upgraded.UnitPrototypes.Count(u => u.flags.Contains(SaveUnitPrototype.Flag.Enslave)));
	}
}
