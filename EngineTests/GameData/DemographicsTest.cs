using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;
using static C7GameData.Demographics;

namespace EngineTests.GameData;

public class DemographicsTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player us;
	private readonly Player them;
	private readonly City city;

	public DemographicsTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		us = game.players.First(p => p.isHuman);
		them = game.players.First(p => !p.isHuman && !p.isBarbarians);
		city = Found(us, "Ours");
		Found(them, "Theirs");
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private City Found(Player player, string name) {
		CityInteractions.BuildCity(player.units[0].location, player, name);
		return player.cities.Last();
	}

	private Entry Ours(Measure measure) => For(game, us).Single(e => e.Measure == measure);

	private void Build(City where, Func<Building, bool> which) {
		foreach (Building b in game.Buildings.Where(b => !b.IsGreatWonder() && !b.isSmallWonder && which(b))) {
			where.AddBuilding(b);
		}
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(1, 10000)]
	[InlineData(2, 30000)]
	[InlineData(6, 210000)]
	public void PeopleGrowFasterThanCitySize(int size, int people) => Assert.Equal(people, People(size));

	[Fact]
	public void ListsAllMeasuresWithRanksWithinTheWorld() {
		List<Entry> entries = For(game, us);
		Assert.Equal(Enum.GetValues<Measure>(), entries.Select(e => e.Measure));
		int nations = game.players.Count(p => !p.isBarbarians && !p.defeated);
		Assert.All(entries, e => Assert.InRange(e.Rank, 1, nations));
		Assert.Equal(city.GetTilesWithinBorders().Count * 100, Ours(Measure.LandArea).Value);
	}

	[Fact]
	public void ANationWithNoCitiesHasNoMeasuresToFailOn() {
		Player landless = game.players.First(p => !p.isBarbarians && p.cities.Count == 0);
		Assert.All(For(game, landless), e => Assert.True(double.IsFinite(e.Value)));
	}

	[Fact]
	public void PopulationRanksTheLargerNationFirstAndTiesTogether() {
		Assert.Equal(1, Ours(Measure.Population).Rank);
		them.cities[0].AddDefaultCitizen(game);
		Assert.Equal(2, Ours(Measure.Population).Rank);
		city.AddDefaultCitizen(game);
		Assert.Equal(1, Ours(Measure.Population).Rank);
	}

	[Fact]
	public void LiteracyAndLifeExpectancyComeFromBuildings() {
		Assert.Equal(0, Ours(Measure.Literacy).Value);
		Assert.Equal(20, Ours(Measure.LifeExpectancy).Value);
		Build(city, b => b.name == "Library");
		Assert.Equal(100.0 / 3, Ours(Measure.Literacy).Value, 3);
		Build(city, b => b.name is "University" or "Research Lab" or "Granary" or "Aqueduct" or "Hospital");
		Assert.Equal(100, Ours(Measure.Literacy).Value, 3);
		Assert.Equal(99, Ours(Measure.LifeExpectancy).Value);
	}

	[Fact]
	public void LessPollutionRanksHigher() {
		Assert.Equal(1, Ours(Measure.Pollution).Rank);
		Tile dirty = city.GetTilesWithinBorders().First(t => t.CanReceivePollution());
		dirty.Pollute();
		Assert.Equal(1, Ours(Measure.Pollution).Value);
		Assert.NotEqual(1, Ours(Measure.Pollution).Rank);
	}

	[Fact]
	public void MilitaryServiceCountsFightersPerCitizen() {
		int before = us.units.Count(u => u.unitType.attack > 0 || u.unitType.defense > 0);
		game.SpawnUnit(us, game.unitPrototypes.Find(u => u.name == "Warrior"), city.location);
		game.SpawnUnit(us, game.unitPrototypes.Find(u => u.name == "Worker"), city.location);
		Assert.Equal(10.0 * (before + 1) / city.residents.Count, Ours(Measure.MilitaryService).Value);
	}

	[Fact]
	public void TopCitiesAreTheMostCultured() {
		City cultured = them.cities[0];
		cultured.perPlayerCulture[them] = 500;
		Assert.Same(cultured, TopCities(game)[0]);
		city.perPlayerCulture[us] = 900;
		Assert.Same(city, TopCities(game)[0]);
		Assert.Single(TopCities(game, 1));
	}

	[Fact]
	public void PowerUsesOnlyFieldedUnitsAndIndependentDomainMaxima() {
		var infantry = new UnitPrototype { name = "infantry", categories = ["Land"], attack = 3, defense = 2, bombard = 1 };
		var artillery = new UnitPrototype { name = "artillery", categories = ["Land"], attack = 7, defense = 1, bombard = 6 };
		var ship = new UnitPrototype { name = "ship", categories = ["Sea"], attack = 30, defense = 20, bombard = 10 };
		game.SpawnUnit(us, infantry, city.location);
		game.SpawnUnit(them, ship, them.cities[0].location);
		var before = new PowerTable(game);
		Assert.Equal(100, before.UnitValue(infantry));
		game.SpawnUnit(them, artillery, them.cities[0].location);
		var after = new PowerTable(game);
		Assert.Equal(17 + 40 + 3, after.UnitValue(infantry));
		Assert.Equal(100, after.UnitValue(ship));
		ship.nuclearWeapon = true;
		Assert.Equal(200, after.UnitValue(ship));
	}

	[Fact]
	public void PowerUsesTreasuryPerCityPlusOneAndCurrentCultureGain() {
		us.gold = 0;
		int before = Power(us);
		us.gold = 11;
		city.perPlayerCulture[us] = 600;
		Assert.Equal(before + 5, Power(us));
	}

	[Fact]
	public void HistoryRecordsPowerAsItChanges() {
		us.UpdateHistory(game);
		int before = game.history[us.id.ToString()].Last().Power;
		game.SpawnUnit(us, game.unitPrototypes.Find(u => u.name == "Warrior"), city.location);
		us.UpdateHistory(game);
		Assert.True(game.history[us.id.ToString()].Last().Power > before);
	}
}
