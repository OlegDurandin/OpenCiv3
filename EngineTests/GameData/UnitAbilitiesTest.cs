using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3 unit abilities imported from the BIQ: amphibious attacks, moving
// through all terrain as if along roads, and transports that only carry foot
// soldiers.
public class UnitAbilitiesTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player ai;
	private readonly Player barbarians;

	public UnitAbilitiesTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		// An AI player avoids the human-only "unexplored tile" movement rules.
		ai = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		barbarians = gameData.players.First(p => p.isBarbarians);
	}

	private UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private MapUnit Spawn(Player owner, string unitName, Tile tile) {
		gameData.SpawnUnit(owner, Unit(unitName), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		return unit;
	}

	private static bool IsFree(Tile t) => t.unitsOnTile.Count == 0 && !t.HasCity();

	// A free water square next to a free land square.
	private (Tile sea, Tile shore) FindShore() {
		foreach (Tile sea in gameData.map.tiles.Where(t => t.IsWater() && IsFree(t))) {
			Tile shore = sea.neighbors.Values.FirstOrDefault(t => t.IsLand() && IsFree(t));
			if (shore != null) {
				return (sea, shore);
			}
		}
		throw new Exception("no shore on the map");
	}

	[Fact]
	public void AbilitiesAreImportedForTheRightUnits() {
		Assert.True(Unit("Marine").amphibious);
		Assert.False(Unit("Swordsman").amphibious);
		Assert.True(Unit("Explorer").allTerrainAsRoads);
		Assert.False(Unit("Scout").allTerrainAsRoads);
		Assert.True(Unit("Spearman").footSoldier);
		Assert.False(Unit("Horseman").footSoldier);
	}

	private (MapUnit passenger, Tile shore) PassengerNextToEnemy(string passengerName) {
		(Tile sea, Tile shore) = FindShore();
		MapUnit transport = Spawn(ai, "Galleon", sea);
		MapUnit passenger = Spawn(ai, passengerName, sea);
		passenger.loadedOnUnitId = transport.id;
		Spawn(barbarians, "Warrior", shore);
		return (passenger, shore);
	}

	[Fact]
	public void OnlyAmphibiousUnitsAttackFromAShip() {
		(MapUnit swordsman, Tile shore) = PassengerNextToEnemy("Swordsman");
		Assert.False(swordsman.CanEnter(shore));

		(MapUnit marine, Tile marineShore) = PassengerNextToEnemy("Marine");
		Assert.True(marine.CanEnter(marineShore, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.Fight, intent);
	}

	[Fact]
	public void UnitsOnLandStillAttackNormally() {
		Tile land = gameData.map.tiles.First(t => t.IsLand() && IsFree(t)
			&& t.neighbors.Values.Any(n => n.IsLand() && IsFree(n)));
		Tile target = land.neighbors.Values.First(n => n.IsLand() && IsFree(n));
		MapUnit swordsman = Spawn(ai, "Swordsman", land);
		Spawn(barbarians, "Warrior", target);

		Assert.True(swordsman.CanEnter(target, out MapUnit.Intent intent));
		Assert.Equal(MapUnit.Intent.Fight, intent);
	}

	[Fact]
	public void ExplorersTreatAllTerrainAsRoads() {
		// Find a step onto roadless land that normally costs at least 1.
		foreach (Tile from in gameData.map.tiles.Where(t => t.IsLand() && IsFree(t))) {
			foreach (KeyValuePair<TileDirection, Tile> step in from.neighbors) {
				Tile to = step.Value;
				if (!to.IsLand() || !IsFree(to) || to.overlays.MovementCost() != -1 || from.overlays.MovementCost() != -1) {
					continue;
				}
				MapUnit explorer = Spawn(ai, "Explorer", from);
				MapUnit scout = Spawn(ai, "Scout", from);

				Assert.True(TilePath.GetMovementCost(scout, from, step.Key, to) >= 1);
				Assert.Equal(1f / 3, TilePath.GetMovementCost(explorer, from, step.Key, to), 3);
				return;
			}
		}
		throw new Exception("no roadless land on the map");
	}

	[Fact]
	public void FootOnlyTransportsCarryOnlyFootSoldiers() {
		(Tile sea, Tile shore) = FindShore();
		Unit("Galleon").canCarryFootUnitsOnly = true;
		Spawn(ai, "Galleon", sea);
		MapUnit spearman = Spawn(ai, "Spearman", shore);
		MapUnit horseman = Spawn(ai, "Horseman", shore);

		Assert.NotEmpty(spearman.GetTransportsToBoard(sea));
		Assert.Empty(horseman.GetTransportsToBoard(sea));
	}
}
