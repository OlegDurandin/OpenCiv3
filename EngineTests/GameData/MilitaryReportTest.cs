using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;
using static C7GameData.MilitaryReport;

namespace EngineTests.GameData;

// What the Military Advisor lists and says.
public class MilitaryReportTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData gameData;
	private readonly Player us, them;
	private readonly Tile[] field;

	public MilitaryReportTest(SaveGameFixture fixture) {
		EngineStorage.animationsEnabled = false;
		EngineStorage.messagesToUI.Clear();
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		us = gameData.players.First(p => p.isHuman);
		them = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
		foreach (MapUnit unit in gameData.players.SelectMany(p => p.units).ToList()) {
			unit.location.unitsOnTile.Remove(unit);
			unit.owner.units.Remove(unit);
		}
		field = gameData.map.tiles.Where(t => t.IsLand() && !t.HasCity() && !t.HasBarbarianCamp()
			&& t.GetTilesWithinRankDistance(2).All(n => Tile.IsTileValid(n) && !n.HasCity())).ToArray();
		us.EnsureRelationshipExists(them);
	}

	private MapUnit Put(Player player, string type, int at = 0) =>
		gameData.SpawnUnit(player, gameData.unitPrototypes.First(u => u.name == type), field[at]);

	[Fact]
	public void WarShowsTheirUnitsAndASpyTheirTownsToo() {
		Put(them, "Warrior");
		Assert.True(us.IsAtPeaceWith(them));
		Assert.Empty(Forces(us, them));
		Assert.False(SeesCities(us, them));

		us.playerRelationships[them.id].hasSpy = true;
		Assert.Single(Forces(us, them));
		Assert.True(SeesCities(us, them));

		us.playerRelationships[them.id].hasSpy = false;
		us.DeclareWarOn(them, gameData.turn);
		Assert.Single(Forces(us, them));
		Assert.False(SeesCities(us, them));
	}

	[Fact]
	public void CaptivesAndLeadersAreListedApart() {
		Put(us, "Warrior");
		Put(us, "Warrior", 1);
		MapUnit captive = Put(us, "Worker");
		captive.nationality = them.civilization;
		MapUnit leader = gameData.SpawnUnit(us, gameData.unitPrototypes.First(u => u.isLeader), field[0]);

		Force force = Assert.Single(Forces(us, us));
		Assert.Equal(("Warrior", 2), (force.Type.name, force.Units.Count));
		Assert.Equal([leader], Leaders(us));
		Assert.Equal([captive], Captured(us));
		Assert.Equal([captive], Lost(them, gameData));
		Assert.Empty(Lost(us, gameData));
		// The captive is free of charge, and isn't counted at all.
		Assert.Equal(us.units.Count(u => u.RequiresSupport()), Support(us).total);
	}

	[Fact]
	public void PrivateersGiveNothingAway() {
		us.DeclareWarOn(them, gameData.turn);
		gameData.SpawnUnit(them, gameData.unitPrototypes.First(u => u.hiddenNationality), field[0]);
		Assert.Empty(Forces(us, them));
		Assert.Single(Forces(them, them));
	}

	[Fact]
	public void TheBalanceTipsBeyondAFifth() {
		for (int i = 0; i < 4; i++) Put(us, "Warrior", i);
		for (int i = 0; i < 5; i++) Put(them, "Warrior", i);
		// 4/5 of theirs is exactly ours.
		Assert.Equal(Balance.Average, Compare(us, them, gameData));
		Assert.Equal(Balance.Average, Compare(them, us, gameData));
		Put(them, "Warrior", 5);
		Assert.Equal(Balance.Weak, Compare(us, them, gameData));
		Assert.Equal(Balance.Strong, Compare(them, us, gameData));
	}

	[Fact]
	public void WoundsAndEntrenchmentCount() {
		MapUnit unit = Put(us, "Spearman");
		int hp = unit.hitPointsRemaining;
		Assert.Equal(3 * hp + 2 * 2 * hp, Strength(us, gameData));
		unit.hitPointsRemaining = 1;
		Assert.Equal(3 + 4, Strength(us, gameData));
		unit.hitPointsRemaining = hp;
		unit.isFortified = true;
		Assert.True(gameData.fortificationBonus.amount > 0);
		Assert.Equal(3 * hp + 2 * (2 * hp * (100 + (int)(100 * gameData.fortificationBonus.amount)) / 100), Strength(us, gameData));
	}

	[Fact]
	public void AnArmyIsWorthTheAverageOfItsMembers() {
		MapUnit spearman = Put(us, "Spearman"), warrior = Put(us, "Warrior");
		int apart = Strength(us, gameData);
		MapUnit army = gameData.SpawnUnit(us, gameData.unitPrototypes.First(u => u.isArmy), field[0]);
		spearman.loadedOnUnitId = warrior.loadedOnUnitId = army.id;
		int hp = spearman.hitPointsRemaining + warrior.hitPointsRemaining;
		// Attack 1 and 1, defense 2 and 1 rounded up.
		Assert.Equal(apart + 3 * hp + 2 * 2 * hp, Strength(us, gameData));
	}

	[Fact]
	public void AdviceGoesRoundTheTopicsThatApply() {
		gameData.map.barbarianCamps.Clear();
		City city = CityInteractions.BuildCity(field[0], us, "Testville");
		Put(us, "Warrior");
		us.gold = 100;

		// Nobody to compare with, no camps, no spies to send.
		Assert.Equal(Topic.Support, NextAdvice(gameData, us, null, null).topic);
		Assert.Equal(Topic.Support, NextAdvice(gameData, us, null, Topic.Support).topic);

		var (topic, first) = NextAdvice(gameData, us, them, null);
		Assert.Equal((Topic.Balance, Counsel.Strong), (topic, first.Counsel));

		Tile camp = field[0].GetTilesWithinRankDistance(3).First(t => t.IsLand() && t != field[0] && t.continent == field[0].continent);
		gameData.map.barbarianCamps.Add(camp);
		Advice near = NextAdvice(gameData, us, them, Topic.Support).advice;
		Assert.Equal((Counsel.Camp, city), (near.Counsel, near.City));
	}

	[Fact]
	public void AnArmyWeCannotAffordIsTooCostly() {
		CityInteractions.BuildCity(field[0], us, "Testville");
		Put(us, "Warrior");
		us.taxRate = 10;
		us.scienceRate = us.luxuryRate = 0;
		Advice advice = Advise(gameData, us, null, Topic.Support);
		Assert.Equal(0, Support(us).cost);
		Assert.Equal((Counsel.MoreUnits, "Warrior"), (advice.Counsel, advice.Unit?.name));
		for (int i = 0; i < 40; i++) Put(us, "Warrior", i % 5);
		Assert.True(Support(us).cost > 0);
		Assert.Equal(Counsel.TooCostly, Advise(gameData, us, null, Topic.Support).Counsel);
	}
}
