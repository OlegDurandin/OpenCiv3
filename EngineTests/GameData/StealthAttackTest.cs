using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class StealthAttackTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player human, enemy;
	private readonly Tile from, to;

	public StealthAttackTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		human = game.players.First(p => p.isHuman);
		enemy = game.players.First(p => p.isBarbarians);
		static bool Open(Tile t) => Tile.IsTileValid(t) && t.IsWater() && !t.unitsOnTile.Any();
		from = game.map.tiles.First(t => Open(t) && t.neighbors.TryGetValue(TileDirection.EAST, out var next) && Open(next));
		to = from.neighbors[TileDirection.EAST];
		human.tileKnowledge.AddTilesToKnown([from, to], false);
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private MapUnit Spawn(Player owner, string type, Tile tile) {
		game.SpawnUnit(owner, game.unitPrototypes.First(p => p.name == type), tile);
		var unit = owner.units.Last();
		unit.OnBeginTurn();
		unit.hitPointsRemaining = unit.maxHitPoints;
		human.tileKnowledge.activeTiles.Add(to);
		return unit;
	}

	[Fact]
	public void ABarrierInTheCityHidesItsWeakerDefenders() {
		static bool Open(Tile t) => Tile.IsTileValid(t) && t.IsLand() && !t.overlayTerrainType.impassable && !t.unitsOnTile.Any() && !t.HasCity();
		Tile near = game.map.tiles.First(t => Open(t) && t.neighbors.Values.Any(Open));
		var city = CityInteractions.BuildCity(near.neighbors.Values.First(Open), enemy, "Fort");
		human.tileKnowledge.AddTilesToKnown([near, city.location], true);
		var spy = Spawn(human, "Swordsman", near);
		spy.unitType.flags.Add(SaveUnitPrototype.Flag.StealthAttack);
		Spawn(enemy, "Warrior", city.location);
		Spawn(enemy, "Spearman", city.location);
		human.tileKnowledge.activeTiles.Add(city.location);
		Assert.Equal(2, spy.StealthTargets(city.location).Count);
		var wall = game.Buildings.Find(b => b.name == "Barracks");
		city.AddBuilding(wall);
		Assert.Equal(2, spy.StealthTargets(city.location).Count);
		wall.stealthAttackBarrier = true;
		Assert.Empty(spy.StealthTargets(city.location));
	}

	[Fact]
	public void SelectionRespectsVisibilityCargoAndScenarioRules() {
		var sub = Spawn(human, "Nuclear Submarine", from);
		var escort = Spawn(enemy, "Battleship", to);
		Assert.Empty(sub.StealthTargets(to));
		var transport = Spawn(enemy, "Transport", to);
		var cargo = Spawn(enemy, "Warrior", to);
		cargo.loadedOnUnitId = transport.id;
		Assert.Equal(new[] { escort, transport }, sub.StealthTargets(to));
		Assert.Same(escort, sub.PreviewAttack(to).Defender);
		Assert.Same(transport, sub.PreviewAttack(to, transport.id).Defender);
		Assert.Null(sub.PreviewAttack(to, cargo.id));
		Assert.Empty(Spawn(human, "Destroyer", from).StealthTargets(to));
		sub.unitType.stealthTargets.Add("Transport");
		Assert.Empty(sub.StealthTargets(to));
		var second = Spawn(enemy, "Transport", to);
		Assert.Equal(new[] { transport, second }, sub.StealthTargets(to));
		var saved = SaveGame.FromGameData(game).UnitPrototypes.Single(t => t.name == sub.unitType.name);
		Assert.Contains(SaveUnitPrototype.Flag.StealthAttack, saved.flags);
		Assert.Contains("Transport", saved.stealthTargets);
		human.tileKnowledge.activeTiles.Remove(to);
		Assert.Empty(sub.StealthTargets(to));
	}

	[Fact]
	public async Task MissingTargetNeverRedirectsOrSpendsMovement() {
		var sub = Spawn(human, "Submarine", from);
		var escort = Spawn(enemy, "Battleship", to);
		var ship = Spawn(enemy, "Transport", to);
		var missing = Spawn(enemy, "Transport", to);
		to.unitsOnTile.Remove(missing);
		var before = sub.movementPoints.remaining;
		await sub.AttackSelected(to, missing.id);
		Assert.Equal(before, sub.movementPoints.remaining);
		Assert.False(sub.hasAttackedThisTurn);
		Assert.Equal(escort.maxHitPoints, escort.hitPointsRemaining);
		Assert.Equal(ship.maxHitPoints, ship.hitPointsRemaining);
	}

	[Fact]
	public async Task ChoosingATargetDoesNotDeclareWar() {
		var neutral = game.players.First(p => !p.isHuman && !p.isBarbarians);
		human.EnsureRelationshipExists(neutral);
		var sub = Spawn(human, "Submarine", from);
		var ship = Spawn(neutral, "Transport", to);
		Spawn(neutral, "Destroyer", to);
		Assert.Equal(MapUnit.Intent.WarDeclaration, sub.AttackIntentAt(to));
		Assert.Contains(ship, sub.StealthTargets(to));
		await sub.AttackSelected(to, ship.id);
		Assert.True(human.IsAtPeaceWith(neutral));
		Assert.False(sub.hasAttackedThisTurn);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TransportCanBeSunkBehindEscort(bool automated) {
		var sub = Spawn(automated ? game.players.First(p => !p.isHuman && !p.isBarbarians) : human, "Submarine", from);
		var escort = Spawn(enemy, "Battleship", to);
		var ship = Spawn(enemy, "Transport", to);
		// A combat unit with zero defense makes the outcome independent of RNG.
		ship.unitType.attack = 1;
		ship.unitType.defense = 0;
		ship.hitPointsRemaining = 1;
		if (automated) await sub.Move(TileDirection.EAST);
		else await sub.AttackSelected(to, ship.id);
		Assert.DoesNotContain(ship, to.unitsOnTile);
		Assert.Equal(escort.maxHitPoints, escort.hitPointsRemaining);
		Assert.Same(from, sub.location);
		Assert.True(sub.hasAttackedThisTurn);
	}
}
