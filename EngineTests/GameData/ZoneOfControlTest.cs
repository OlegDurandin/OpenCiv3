using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3 zones of control: units with the ability (or in a fortress) take a free
// shot, worth at most one hit point, at enemies moving from one square next to
// them to another.
public class ZoneOfControlTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player barbarians;
	private readonly Random originalRng = C7GameData.GameData.rng;

	private class FixedRandom(double value) : Random {
		public override double NextDouble() => value;
	}

	public ZoneOfControlTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		barbarians = gameData.players.First(p => p.isBarbarians);
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
	}

	private static bool IsFree(Tile t) => t.IsLand() && t.unitsOnTile.Count == 0 && !t.HasCity();

	// Finds land squares: `guard` with neighbors `from` and `to`, which are
	// next to each other, and `outside`, next to `from` but not to `guard`.
	private (Tile guard, Tile from, Tile to, Tile outside, TileDirection fromToTo, TileDirection outsideToFrom) FindSquares() {
		Tile start = human.units[0].location;
		foreach (Tile guard in start.GetTilesWithinRankDistance(6).Where(t => t.DistanceTo(start) >= 3 && IsFree(t))) {
			List<Tile> around = guard.neighbors.Values.Where(IsFree).ToList();
			foreach (Tile from in around) {
				foreach (KeyValuePair<TileDirection, Tile> step in from.neighbors) {
					if (!around.Contains(step.Value)) {
						continue;
					}
					foreach (KeyValuePair<TileDirection, Tile> back in from.neighbors) {
						Tile outside = back.Value;
						if (outside == guard || !IsFree(outside) || guard.neighbors.Values.Contains(outside)) {
							continue;
						}
						TileDirection outsideToFrom = outside.neighbors.First(n => n.Value == from).Key;
						return (guard, from, step.Value, outside, step.Key, outsideToFrom);
					}
				}
			}
		}
		throw new Exception("no suitable squares near the human start");
	}

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, gameData.unitPrototypes.Find(u => u.name == unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	[Fact]
	public void ZoneOfControlIsImportedForTheRightUnits() {
		UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(u => u.name == name);

		Assert.True(Unit("Cavalry").zoneOfControl);
		Assert.True(Unit("Tank").zoneOfControl);
		Assert.True(Unit("Cossack").zoneOfControl);
		Assert.True(Unit("AEGIS Cruiser").zoneOfControl);
		Assert.False(Unit("Warrior").zoneOfControl);
		Assert.False(Unit("Knight").zoneOfControl);
	}

	[Theory]
	[InlineData(16, 1, 0.5)]
	[InlineData(6, 2, 6.0 / 38)]
	[InlineData(0, 1, 0)]
	public void HitChance(double strength, double defense, double expected) {
		Assert.Equal(expected, MapUnit.ZoneOfControlHitChance(strength, defense), 6);
	}

	[Fact]
	public async Task PassingByTakesOneHitPoint() {
		(Tile guard, Tile from, _, _, TileDirection fromToTo, _) = FindSquares();
		Spawn(barbarians, "Cavalry", guard);
		MapUnit mover = Spawn(human, "Swordsman", from);
		C7GameData.GameData.rng = new FixedRandom(0);

		await mover.Move(fromToTo);

		Assert.Equal(mover.maxHitPoints - 1, mover.hitPointsRemaining);
	}

	[Fact]
	public async Task MissedRollDoesNoDamage() {
		(Tile guard, Tile from, _, _, TileDirection fromToTo, _) = FindSquares();
		Spawn(barbarians, "Cavalry", guard);
		MapUnit mover = Spawn(human, "Swordsman", from);
		C7GameData.GameData.rng = new FixedRandom(0.999);

		await mover.Move(fromToTo);

		Assert.Equal(mover.maxHitPoints, mover.hitPointsRemaining);
	}

	[Fact]
	public async Task EnteringTheZoneFromOutsideIsFree() {
		(Tile guard, Tile from, _, Tile outside, _, TileDirection outsideToFrom) = FindSquares();
		Spawn(barbarians, "Cavalry", guard);
		MapUnit mover = Spawn(human, "Swordsman", outside);
		C7GameData.GameData.rng = new FixedRandom(0);

		await mover.Move(outsideToFrom);

		Assert.Equal(from, mover.location);
		Assert.Equal(mover.maxHitPoints, mover.hitPointsRemaining);
	}

	[Fact]
	public async Task UnitsWithoutTheAbilityDoNotIntercept() {
		(Tile guard, Tile from, _, _, TileDirection fromToTo, _) = FindSquares();
		Spawn(barbarians, "Warrior", guard);
		MapUnit mover = Spawn(human, "Swordsman", from);
		C7GameData.GameData.rng = new FixedRandom(0);

		await mover.Move(fromToTo);

		Assert.Equal(mover.maxHitPoints, mover.hitPointsRemaining);
	}

	[Fact]
	public async Task UnitsInAFortressIntercept() {
		(Tile guard, Tile from, _, _, TileDirection fromToTo, _) = FindSquares();
		guard.overlays.Add(gameData.terrainImprovements.Find(i => i.key == Tile.TileOverlays.FORTRESS));
		Spawn(barbarians, "Warrior", guard);
		MapUnit mover = Spawn(human, "Swordsman", from);
		C7GameData.GameData.rng = new FixedRandom(0);

		await mover.Move(fromToTo);

		Assert.Equal(mover.maxHitPoints - 1, mover.hitPointsRemaining);
	}

	[Fact]
	public async Task ZoneOfControlNeverKills() {
		(Tile guard, Tile from, _, _, TileDirection fromToTo, _) = FindSquares();
		Spawn(barbarians, "Cavalry", guard);
		MapUnit mover = Spawn(human, "Swordsman", from);
		mover.hitPointsRemaining = 1;
		C7GameData.GameData.rng = new FixedRandom(0);

		bool alive = await mover.Move(fromToTo);

		Assert.True(alive);
		Assert.Equal(1, mover.hitPointsRemaining);
	}

	[Fact]
	public async Task NonCombatUnitsAreNotShotAt() {
		(Tile guard, Tile from, _, _, TileDirection fromToTo, _) = FindSquares();
		Spawn(barbarians, "Cavalry", guard);
		MapUnit worker = Spawn(human, "Worker", from);
		int hitPoints = worker.hitPointsRemaining;
		C7GameData.GameData.rng = new FixedRandom(0);

		await worker.Move(fromToTo);

		Assert.Equal(hitPoints, worker.hitPointsRemaining);
	}

	// Two water squares next to each other and to a land square.
	private (Tile shore, Tile from, Tile to, TileDirection step) Strait() {
		bool Water(Tile t) => Tile.IsTileValid(t) && t.IsWater() && t.unitsOnTile.Count == 0;
		foreach (Tile shore in gameData.map.tiles.Where(t => Tile.IsTileValid(t) && IsFree(t))) {
			foreach (Tile from in shore.neighbors.Values.Where(Water)) {
				foreach (var (step, to) in from.neighbors) {
					if (Water(to) && shore.neighbors.Values.Contains(to)) return (shore, from, to, step);
				}
			}
		}
		throw new Exception("no strait on the map");
	}

	[Fact]
	public async Task ACoastalFortressFiresAtShipsPassingTheCity() {
		var (shore, from, _, step) = Strait();
		Player enemy = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		enemy.DeclareWarOn(human, 0);
		CityInteractions.BuildCity(shore, enemy, "Fort");
		City city = enemy.cities.Single();

		C7GameData.GameData.rng = new FixedRandom(0);
		MapUnit ship = Spawn(human, "Galley", from);
		int health = ship.hitPointsRemaining;
		await ship.Move(step);
		Assert.Equal(health, ship.hitPointsRemaining);

		city.AddBuilding(gameData.Buildings.Find(b => b.civilopediaEntry == "BLDG_Coastal_Fortress"));
		ship = Spawn(human, "Galley", from);
		await ship.Move(step);
		Assert.Equal(health - 1, ship.hitPointsRemaining);

		// It never sinks a ship, and leaves its own civilization's alone.
		ship = Spawn(human, "Galley", from);
		ship.hitPointsRemaining = 1;
		await ship.Move(step);
		Assert.Equal(1, ship.hitPointsRemaining);
		Assert.Empty(Spawn(enemy, "Galley", from).CoastalBatteries(from, from.neighbors[step]));
	}
}
