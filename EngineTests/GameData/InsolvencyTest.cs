using System;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// What a power loses when it can't pay, as Civ3Conquests.exe does it.
public class InsolvencyTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player us;
	private readonly City city;
	private readonly Random before = C7GameData.GameData.rng;

	public InsolvencyTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		game.gameDifficulty = game.difficulties[2];
		us = game.players.First(p => p.isHuman);
		us.civilization.traits.Clear();
		city = CityInteractions.BuildCity(us.units[0].location, us, "Ours");
		us.gold = 0;
	}

	public void Dispose() {
		C7GameData.GameData.rng = before;
		EngineStorage.messagesToUI.Clear();
	}

	private class Roll(int value) : Random {
		public override int Next(int maxValue) => value % maxValue;
	}

	private Building Add(string name) {
		Building building = game.Buildings.Find(b => b.name == name);
		city.AddBuilding(building);
		return building;
	}

	private MapUnit Unit(string name) {
		int before = us.units.Count;
		city.AddUnit(game.unitPrototypes.Single(u => u.name == name), game);
		return us.units[before];
	}

	private bool Stands(Building building) => city.constructed_buildings.Any(b => b.building == building);

	[Fact]
	public void UnpaidUpkeepSellsOneBuildingForItsPrice() {
		Building temple = Add("Temple"), library = Add("Library");
		Insolvency.PayBills(game, us, 0, 2);
		Assert.True(Stands(temple) ^ Stands(library));
		Assert.Equal(BuildingSales.Price(us, Stands(temple) ? library : temple), us.gold);
		// A forced sale doesn't use up the turn's own sale.
		Assert.Equal(BuildingSales.Refusal.None, BuildingSales.WhyNot(game, us, city, Stands(temple) ? temple : library));
	}

	[Theory]
	[InlineData(1, 0)]
	[InlineData(0, 1)]
	public void TheProceedsPayTheArmyOnlyWhenTheBuildingsComeFirst(int roll, int disbanded) {
		Add("Temple");
		Unit("Warrior");
		int units = us.units.Count;
		C7GameData.GameData.rng = new Roll(roll);
		Insolvency.PayBills(game, us, 1, 1);
		Assert.Equal(disbanded, units - us.units.Count);
		Assert.DoesNotContain(city.constructed_buildings, b => b.building.name == "Temple");
	}

	[Fact]
	public void ThePalaceWondersAndCitySizeBuildingsAreNeverSold() {
		foreach (string name in new[] { "Aqueduct", "Hospital", "The Pyramids", "Heroic Epic" }) Add(name);
		foreach (var cb in city.constructed_buildings) cb.building.maintenanceCost = 1;
		int count = city.constructed_buildings.Count;
		for (int i = 0; i < 20; i++) Insolvency.PayBills(game, us, 0, 5);
		Assert.Equal(count, city.constructed_buildings.Count);
		Assert.Equal(0, us.gold);
	}

	[Fact]
	public void TheLastDefenderAndTheLastWorkerOutlastSpareUnits() {
		foreach (MapUnit old in us.units.ToList()) game.RemoveUnit(old);
		MapUnit spearman = Unit("Spearman"), worker = Unit("Worker"), scout = Unit("Scout"), archer = Unit("Archer");
		Assert.Same(scout, Insolvency.UnitToDisband(game, us));
		game.RemoveUnit(scout);
		Assert.Same(archer, Insolvency.UnitToDisband(game, us));
		int regular = Insolvency.Expendability(game, us, archer);
		archer.experienceLevel = game.experienceLevels[3];
		Assert.True(Insolvency.Expendability(game, us, archer) < regular);
		game.RemoveUnit(archer);
		Assert.Same(worker, Insolvency.UnitToDisband(game, us));
		for (int i = 0; i < 6; i++) Unit("Spearman");
		Assert.Equal("Spearman", Insolvency.UnitToDisband(game, us).unitType.name);
	}

	[Fact]
	public void KingsAndLoadedShipsAreSpared() {
		foreach (MapUnit old in us.units.ToList()) game.RemoveUnit(old);
		MapUnit king = Unit("Warrior");
		Assert.Same(king, Insolvency.UnitToDisband(game, us));
		king.unitType.isKing = true;
		Assert.Null(Insolvency.UnitToDisband(game, us));
		king.unitType.isKing = false;
		MapUnit cargo = Unit("Spearman");
		cargo.loadedOnUnitId = king.id;
		Assert.Same(cargo, Insolvency.UnitToDisband(game, us));
	}

	[Fact]
	public void InterestIsCappedForTheWholeTreasury() {
		Building bank = game.Buildings.First(b => b.HasWonderFlag(SaveBuilding.WonderFlag.TreasuryEarnsInterest));
		city.AddBuilding(bank);
		us.gold = 300;
		Assert.Equal(15, us.AggregateFlows().interest);
		city.AddBuilding(bank);
		Assert.Equal(30, us.AggregateFlows().interest);
		us.gold = 5000;
		Assert.Equal(50, us.AggregateFlows().interest);
	}

	[Fact]
	public void ComputerPlayersAnswerForTheirOwnLevel() {
		Player ai = game.players.First(p => !p.isHuman && !p.isBarbarians);
		game.gameDifficulty = game.difficulties[0];
		ai.corruptionDifficultyIndex = 2;
		Assert.False(us.PaysForDeficits(game));
		Assert.True(ai.PaysForDeficits(game));
		ai.corruptionDifficultyIndex = 0;
		Assert.False(ai.PaysForDeficits(game));
	}
}
