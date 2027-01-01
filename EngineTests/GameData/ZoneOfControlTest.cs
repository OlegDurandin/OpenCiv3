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
	[InlineData(6, 2, 162.0 / 1024)] // misses on 862 of 1024
	[InlineData(8, 1, 342.0 / 1024)]
	[InlineData(1, 100, 1.0 / 1024)]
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
		Assert.Equal(0, Spawn(enemy, "Galley", from).PassingFire(from, from.neighbors[step]).strength);
	}

	private City EnemyTown(Tile site) {
		Player enemy = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		enemy.DeclareWarOn(human, 0);
		return CityInteractions.BuildCity(site, enemy, "Fort");
	}

	private Building NamedBuilding(string name) => gameData.Buildings.Find(b => b.name == name);

	[Fact]
	public void BatteriesAddUpAndIgnoreResisters() {
		var (shore, from, to, _) = Strait();
		City city = EnemyTown(shore);
		city.AddBuilding(NamedBuilding("Coastal Fortress"));
		MapUnit ship = Spawn(human, "Galley", from);
		Assert.Equal((city, null, 8), ship.PassingFire(from, to));

		NamedBuilding("Barracks").navalPower = 3;
		city.AddBuilding(NamedBuilding("Barracks"));
		foreach (CityResident r in city.residents) r.isResisting = true;
		Assert.Equal((city, null, 11), ship.PassingFire(from, to));
	}

	[Fact]
	public void AShipEnteringOrLeavingAPortIsNotShotAt() {
		var (shore, from, port) = (from land in gameData.map.tiles.Where(t => Tile.IsTileValid(t) && IsFree(t))
			from water in land.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsWater() && t.unitsOnTile.Count == 0)
			from harbor in water.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsLand() && t != land && land.neighbors.Values.Contains(t))
			select (land, water, harbor)).First();
		City city = EnemyTown(shore);
		city.AddBuilding(NamedBuilding("Coastal Fortress"));
		MapUnit ship = Spawn(human, "Galley", from);
		Assert.Equal(0, ship.PassingFire(from, port).strength);
		Assert.Equal(0, ship.PassingFire(port, from).strength);
	}

	[Fact]
	public void OnlyASubmarineInSightIsShotAt() {
		var (shore, from, to, _) = Strait();
		City city = EnemyTown(shore);
		city.AddBuilding(NamedBuilding("Coastal Fortress"));
		MapUnit submarine = Spawn(human, "Submarine", from);
		Assert.Equal(0, submarine.PassingFire(from, to).strength);

		MapUnit destroyer = Spawn(city.owner, "Destroyer", shore);
		Assert.True(destroyer.unitType.detectInvisible);
		// The destroyer itself is stronger than the battery, if it has the ability.
		Assert.True(submarine.PassingFire(from, to).strength >= 8);
	}

	[Fact]
	public async Task OnlyTheStrongestOfAllFires() {
		(Tile guard, Tile from, Tile to, _, TileDirection fromToTo, _) = FindSquares();
		MapUnit cavalry = Spawn(barbarians, "Cavalry", guard);
		Spawn(barbarians, "Cavalry", guard);
		MapUnit mover = Spawn(human, "Swordsman", from);
		Tile other = from.neighbors.Values.FirstOrDefault(t => t != guard && to.neighbors.Values.Contains(t) && IsFree(t));
		if (other != null) Spawn(barbarians, "Cossack", other);
		Assert.Equal(cavalry.ZoneOfControlStrength(), mover.PassingFire(from, to).strength);
		C7GameData.GameData.rng = new FixedRandom(0);

		await mover.Move(fromToTo);

		Assert.Equal(mover.maxHitPoints - 1, mover.hitPointsRemaining);
	}

	[Fact]
	public void UnitsInAWalledTownIntercept() {
		(Tile guard, Tile from, Tile to, _, _, _) = FindSquares();
		City town = EnemyTown(guard);
		MapUnit warrior = Spawn(town.owner, "Warrior", guard);
		MapUnit mover = Spawn(human, "Swordsman", from);
		Assert.Null(mover.PassingFire(from, to).unit);

		town.AddBuilding(NamedBuilding("Walls"));
		Assert.Equal(warrior, mover.PassingFire(from, to).unit);
	}

	[Fact]
	public void ACruiseMissileHasNoZoneOfControl() {
		Assert.Equal(0, new MapUnit { unitType = gameData.unitPrototypes.Find(u => u.cruiseMissile) }.ZoneOfControlStrength());
	}

	[Fact]
	public async Task UnitsWithoutDefenseAreNotShotAt() {
		(Tile guard, Tile from, _, _, TileDirection fromToTo, _) = FindSquares();
		Spawn(barbarians, "Cavalry", guard);
		MapUnit mover = Spawn(human, "Swordsman", from);
		mover.unitType = gameData.unitPrototypes.Find(u => u.attack > 0 && u.defense == 0 && u.categories.Contains("Land") && !u.cruiseMissile)
			?? mover.unitType;
		mover.unitType.defense = 0;
		C7GameData.GameData.rng = new FixedRandom(0);

		await mover.Move(fromToTo);

		Assert.Equal(mover.maxHitPoints, mover.hitPointsRemaining);
	}
}
