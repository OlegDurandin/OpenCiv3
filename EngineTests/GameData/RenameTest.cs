using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class RenameTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player us;
	private readonly MapUnit unit;
	private readonly City city;

	public RenameTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		us = game.players.First(p => p.isHuman);
		CityInteractions.BuildCity(us.units[0].location, us, "Old Town");
		city = us.cities[0];
		unit = game.SpawnUnit(us, game.unitPrototypes.Find(u => u.name == "Warrior"), city.location);
	}

	[Fact]
	public void NamesOfCitiesAndUnitsSurviveSaving() {
		new MsgRenameCity(city.id, us.id, "  New Town ").process();
		new MsgRenameUnit(unit.id, us.id, "Old Guard").process();
		Assert.Equal("New Town", city.name);
		Assert.Equal("Old Guard", unit.GetDisplayName());

		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		Assert.Contains(loaded.cities, c => c.name == "New Town");
		Assert.Contains(loaded.mapUnits, u => u.name == "Old Guard" && u.unitType.name == "Warrior");
	}

	[Fact]
	public void ABlankNameKeepsTheCityAndResetsTheUnit() {
		new MsgRenameCity(city.id, us.id, " \n ").process();
		Assert.Equal("Old Town", city.name);
		new MsgRenameUnit(unit.id, us.id, "Old Guard").process();
		new MsgRenameUnit(unit.id, us.id, "").process();
		Assert.Equal("Warrior", unit.name);
	}

	[Fact]
	public void LongNamesAreCutAndForeignOnesAreLeftAlone() {
		new MsgRenameCity(city.id, us.id, new string('x', 100)).process();
		Assert.Equal(MsgRenameCity.MaxLength, city.name.Length);

		Player them = game.players.First(p => !p.isHuman && !p.isBarbarians);
		string before = city.name;
		new MsgRenameCity(city.id, them.id, "Stolen").process();
		new MsgRenameUnit(unit.id, them.id, "Stolen").process();
		Assert.Equal(before, city.name);
		Assert.Equal("Warrior", unit.name);
	}
}
