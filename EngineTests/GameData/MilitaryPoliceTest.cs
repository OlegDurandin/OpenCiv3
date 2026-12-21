using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Civ3 editor help: the military police limit is how many "military units
// (units with attack rating greater than zero)" in a city reduce unhappiness.
public class MilitaryPoliceTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player human;
	private readonly Player barbarians;
	private readonly City city;

	public MilitaryPoliceTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		human = gameData.players.First(p => p.isHuman);
		barbarians = gameData.players.First(p => p.isBarbarians);

		Tile start = human.units[0].location;
		Tile cityTile = start.GetTilesWithinRankDistance(4)
			.First(t => t.DistanceTo(start) >= 2 && t.IsLand() && t.unitsOnTile.Count == 0 && !t.HasCity());
		city = CityInteractions.BuildCity(cityTile, human, "Policeville");
		human.government.militaryPoliceLimit = 2;
	}

	private UnitPrototype Prototype(string name, int attack, int defense) {
		UnitPrototype prototype = gameData.unitPrototypes.Find(u => u.name == name);
		prototype.attack = attack;
		prototype.defense = defense;
		return prototype;
	}

	private void Garrison(Player owner, UnitPrototype prototype) {
		gameData.SpawnUnit(owner, prototype, city.location);
	}

	[Fact]
	public void UnitsWithAttackServeAsPolice() {
		Garrison(human, Prototype("Warrior", attack: 1, defense: 1));

		Assert.Equal(1, city.MilitaryPoliceCount());
	}

	[Fact]
	public void PureDefendersDoNotServeAsPolice() {
		Garrison(human, Prototype("Warrior", attack: 0, defense: 2));

		Assert.Equal(0, city.MilitaryPoliceCount());
	}

	[Fact]
	public void AttackOnlyUnitsServeAsPolice() {
		Garrison(human, Prototype("Warrior", attack: 2, defense: 0));

		Assert.Equal(1, city.MilitaryPoliceCount());
	}

	[Fact]
	public void ForeignUnitsDoNotServeAsPolice() {
		Garrison(barbarians, Prototype("Warrior", attack: 1, defense: 1));

		Assert.Equal(0, city.MilitaryPoliceCount());
	}

	[Fact]
	public void PoliceIsCappedByTheGovernmentLimit() {
		UnitPrototype warrior = Prototype("Warrior", attack: 1, defense: 1);
		for (int i = 0; i < 4; ++i) {
			Garrison(human, warrior);
		}

		Assert.Equal(2, city.MilitaryPoliceCount());
	}
}
