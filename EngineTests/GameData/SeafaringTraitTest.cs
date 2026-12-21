using System;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3 Seafaring civilizations' ships "move faster" (manual, Civilopedia):
// one extra movement point.
public class SeafaringTraitTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player player;

	public SeafaringTraitTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		player = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
	}

	private void SetSeafaring(bool seafaring) {
		if (seafaring) {
			player.civilization.traits.Add(Civilization.Trait.Seafaring);
		} else {
			player.civilization.traits.Remove(Civilization.Trait.Seafaring);
		}
	}

	private UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(u => u.name == name);

	private MapUnit Spawn(string unitName, Func<Tile, bool> where) {
		Tile tile = gameData.map.tiles.First(t => where(t) && t.unitsOnTile.Count == 0);
		gameData.SpawnUnit(player, Unit(unitName), tile);
		MapUnit unit = player.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	[Fact]
	public void SeafaringShipsGetAnExtraMovementPoint() {
		SetSeafaring(true);
		MapUnit galley = Spawn("Galley", t => t.IsWater());

		Assert.Equal(Unit("Galley").movement + 1, galley.MaxMovementPoints());
		Assert.Equal(Unit("Galley").movement + 1, galley.movementPoints.remaining);
	}

	[Fact]
	public void LandUnitsDoNot() {
		SetSeafaring(true);
		MapUnit warrior = Spawn("Warrior", t => t.IsLand());

		Assert.Equal(Unit("Warrior").movement, warrior.MaxMovementPoints());
		Assert.Equal(Unit("Warrior").movement, warrior.movementPoints.remaining);
	}

	[Fact]
	public void OtherCivsShipsDoNot() {
		SetSeafaring(false);
		MapUnit galley = Spawn("Galley", t => t.IsWater());

		Assert.Equal(Unit("Galley").movement, galley.MaxMovementPoints());
		Assert.Equal(Unit("Galley").movement, galley.movementPoints.remaining);
	}
}
