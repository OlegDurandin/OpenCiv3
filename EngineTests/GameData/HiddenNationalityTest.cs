using System;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3 privateers have hidden nationality: they attack and defend without
// showing their flag, so ships can fight them, and they can fight ships,
// without a declaration of war.
public class HiddenNationalityTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player ai;
	private readonly Player other;
	private readonly Random originalRng = C7GameData.GameData.rng;

	private class FixedRandom(double value) : Random {
		public override double NextDouble() => value;
	}

	public HiddenNationalityTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		// An AI player avoids the human-only "unexplored tile" movement rules.
		ai = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		other = gameData.players.First(p => p != ai && !p.isBarbarians);
		ai.EnsureRelationshipExists(other);
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
	}

	private UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, Unit(unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	private static bool IsFreeWater(Tile t) => t != Tile.NONE && t.IsWater() && t.unitsOnTile.Count == 0;

	private (Tile target, Tile attacker) FindOpenWater() {
		foreach (Tile target in gameData.map.tiles.Where(IsFreeWater)) {
			Tile attacker = target.neighbors.Values.FirstOrDefault(IsFreeWater);
			if (attacker != null) {
				return (target, attacker);
			}
		}
		throw new Exception("no open water on the map");
	}

	[Fact]
	public void OnlyThePrivateerHasHiddenNationality() {
		Assert.True(Unit("Privateer").hiddenNationality);
		Assert.False(Unit("Frigate").hiddenNationality);
		Assert.False(Unit("Galleon").hiddenNationality);
	}

	[Fact]
	public void OnlyTheOwnerSeesWhoThePrivateerBelongsTo() {
		(Tile tile, _) = FindOpenWater();
		MapUnit privateer = Spawn(ai, "Privateer", tile);
		MapUnit frigate = Spawn(ai, "Frigate", tile);

		Assert.True(privateer.NationalityVisibleTo(ai));
		Assert.False(privateer.NationalityVisibleTo(other));
		Assert.True(frigate.NationalityVisibleTo(other));
	}

	[Fact]
	public void PrivateerAttacksShipsOfACivAtPeaceWithoutWar() {
		(Tile target, Tile from) = FindOpenWater();
		Spawn(other, "Frigate", target);
		MapUnit privateer = Spawn(ai, "Privateer", from);

		Assert.True(ai.IsAtPeaceWith(other));
		Assert.True(privateer.CanEnter(target, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.Fight, intent);
	}

	[Fact]
	public async Task FightingAPrivateerKeepsThePeace() {
		(Tile target, Tile from) = FindOpenWater();
		MapUnit defender = Spawn(other, "Galley", target);
		MapUnit privateer = Spawn(ai, "Privateer", from);
		C7GameData.GameData.rng = new FixedRandom(0);

		await privateer.Move(from.DirectionTo(target));

		Assert.True(defender.hitPointsRemaining < defender.maxHitPoints || !other.units.Contains(defender));
		Assert.True(ai.IsAtPeaceWith(other));
		Assert.Equal(0, ai.playerRelationships[other.id].warWearinessPoints);
		Assert.Equal(0, other.playerRelationships[ai.id].warWearinessPoints);
	}

	[Fact]
	public void OtherShipsAttackAPrivateerWithoutWar() {
		(Tile target, Tile from) = FindOpenWater();
		Spawn(other, "Privateer", target);
		MapUnit frigate = Spawn(ai, "Frigate", from);

		Assert.True(frigate.CanEnter(target, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.Fight, intent);
	}

	[Fact]
	public void OrdinaryShipsStillNeedADeclarationOfWar() {
		(Tile target, Tile from) = FindOpenWater();
		Spawn(other, "Frigate", target);
		MapUnit frigate = Spawn(ai, "Frigate", from);

		Assert.False(frigate.CanEnter(target, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.WarDeclaration, intent);
	}

	[Fact]
	public void APrivateerDoesNotShieldTheShipsItSailsWith() {
		(Tile target, Tile from) = FindOpenWater();
		Spawn(other, "Privateer", target);
		Spawn(other, "Frigate", target);
		MapUnit frigate = Spawn(ai, "Frigate", from);

		Assert.False(frigate.CanEnter(target, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.WarDeclaration, intent);
	}

	[Fact]
	public void CitiesCannotBeAttackedWithoutWar() {
		(Tile cityTile, Tile from) = FindOpenWater();
		cityTile.cityAtTile = new City(cityTile, other, "Port", ID.None(""));
		Spawn(other, "Frigate", cityTile);
		MapUnit privateer = Spawn(ai, "Privateer", from);

		Assert.False(privateer.CanAttackWithoutWar(cityTile));
	}
}
