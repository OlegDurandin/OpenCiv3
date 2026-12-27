using System.Linq;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

public class ModernizationAITest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData game;
	private readonly Player ai;
	private readonly City capital;
	private readonly City other;

	public ModernizationAITest(SaveGameFixture fixture) {
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		ai = game.players.First(p => !p.isHuman && !p.isBarbarians);
		ai.eraCivilopediaName = EraUtils.MODERN_ERA_CVLPD;
		ai.gold = 500;
		ai.government.allUnitsFree = true;
		foreach (var tech in game.techs)
			ai.knownTechs.Add(tech.id);
		capital = Found("Capital");
		other = Found("Port");
		EngineStorage.messagesToUI.Clear();
	}

	private City Found(string name) {
		var tile = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any()
			&& game.cities.All(c => t.RankDistanceTo(c.location) > 5));
		return CityInteractions.BuildCity(tile, ai, name);
	}

	private UnitPrototype Unit(string name) => game.unitPrototypes.Single(u => u.name == name);

	[Fact]
	public void NuclearProjectNeedsWarAnIndustrialBaseAndBothResources() {
		var project = game.Buildings.Single(ModernizationAI.OpensNuclearProgram);
		var missile = Unit("ICBM");
		var factory = game.Buildings.Single(b => b.name == "Factory");
		factory.productionBonus = 25;
		capital.AddBuilding(factory);
		capital.AddUnit(Unit("Infantry"), game);
		capital.location.Resource = game.Resources.Single(r => r.Key == "Uranium");
		game.InvalidateCachedTradeNetwork();
		Assert.False(ModernizationAI.CanUseNuclearProgram(capital, project, game));
		var mine = capital.location.neighbors.Values.First(t => t.IsLand() && t.OwningPlayer() == ai);
		mine.Resource = game.Resources.Single(r => r.Key == "Aluminum");
		mine.overlays.Add(game.Terraforms.First(t => t.ProvidesRoad()).Improvement);
		game.InvalidateCachedTradeNetwork();
		Assert.True(ModernizationAI.CanUseNuclearProgram(capital, project, game));
		Assert.True(ChooseProducible.Score(capital, ai, project) < -1000);
		var rival = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(rival);
		rival.DeclareWarOn(ai, game.turn);
		Assert.True(ChooseProducible.Score(capital, ai, project) > 0);
		Assert.False(missile.CanProduce(capital, capital.GetAccessibleResources(game)));
		capital.SetItemBeingProduced(project);
		capital.SetStoredShields(ai.ShieldCost(project));
		capital.HandleCityProduction(game);
		Assert.True(missile.CanProduce(capital, capital.GetAccessibleResources(game)));
		Assert.True(ChooseProducible.Score(capital, ai, missile) > 0);
		int turn = game.turn;
		game.turn = game.timeOptions.turnLimit - 1;
		Assert.True(ChooseProducible.Score(capital, ai, missile) < -1000);
		game.turn = turn;

		// Let the city's normal production choices run after the wonder.
		for (int i = 0; i < 50 && !ai.units.Any(u => u.unitType.nuclearWeapon); i++) {
			game.turn++;
			capital.HandleCityProduction(game);
		}
		Assert.Contains(ai.units, u => u.unitType.nuclearWeapon);
	}

	[Fact]
	public void AirOrdersRequireGroundDefenseAndCountAircraftAlreadyOnOrder() {
		var fighter = Unit("Fighter");
		var bomber = Unit("Bomber");
		other.SetItemBeingProduced(Unit("Infantry"));
		Assert.True(ChooseProducible.Score(capital, ai, fighter) < -1000);
		capital.AddUnit(Unit("Infantry"), game);
		Assert.True(ChooseProducible.Score(capital, ai, fighter) > -1000);
		Assert.True(ChooseProducible.Score(capital, ai, bomber) < -1000);
		other.SetItemBeingProduced(fighter);
		Assert.True(ChooseProducible.Score(capital, ai, fighter) < -1000);

		Player enemy = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(enemy);
		ai.playerRelationships[enemy.id].multiTurnDeals.Clear();
		enemy.playerRelationships[ai.id].multiTurnDeals.Clear();
		Assert.True(ChooseProducible.Score(capital, ai, bomber) > -1000);
	}

	[Fact]
	public void DuplicateInterceptorsCoverTheCapitalAndKeepTheOriginalBase() {
		var fighter = Unit("Fighter");
		fighter.operationalRange = 8;
		other.AddUnit(fighter, game);
		var plane = ai.units.Last();
		plane.OnBeginTurn();
		Assert.Null(C7Engine.AI.UnitAI.AirAI.PatrolBase(ai, plane));
		other.AddUnit(fighter, game);
		Assert.Same(capital.location, C7Engine.AI.UnitAI.AirAI.PatrolBase(ai, plane));
		plane.Rebase(capital.location);
		Assert.Null(C7Engine.AI.UnitAI.AirAI.PatrolBase(ai, ai.units.Last()));
	}

	[Fact]
	public void AirThreatIncreasesAirDefensePriorityOnlyInRangeAndInSight() {
		var enemy = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(enemy);
		enemy.DeclareWarOn(ai, game.turn);
		capital.AddUnit(Unit("Infantry"), game);
		var baseTile = game.map.tiles.First(t => t.IsLand() && t.DistanceTo(capital.location) == 4);
		var bomber = game.SpawnUnit(enemy, Unit("Bomber"), baseTile);
		bomber.unitType.operationalRange = 4;
		var battery = game.Buildings.First(b => b.airPower > 0);
		var flak = Unit("Mobile SAM");
		ai.tileKnowledge.activeTiles.Remove(baseTile);
		var baseScore = ChooseProducible.Score(capital, ai, battery);
		var mobileScore = ChooseProducible.Score(capital, ai, flak);
		ai.tileKnowledge.activeTiles.Add(baseTile);
		Assert.True(ChooseProducible.Score(capital, ai, battery) > baseScore);
		Assert.True(ChooseProducible.Score(capital, ai, flak) > mobileScore);
		bomber.unitType.operationalRange = 3;
		Assert.Equal(baseScore, ChooseProducible.Score(capital, ai, battery));
	}

	[Fact]
	public void MobileReservesMatterWhenWarBreaksOut() {
		var tank = Unit("Tank");
		var effects = new TechEffects(game, tank.requiredTech, ai.civilization);
		effects.Units.Clear();
		effects.Units.Add(tank);
		Assert.True(ModernizationAI.Research(ai, effects, true) > ModernizationAI.Research(ai, effects, false));
		capital.AddUnit(tank, game);
		Assert.Equal(ModernizationAI.Research(ai, effects, true), ModernizationAI.Research(ai, effects, false));
	}

	[Theory]
	[InlineData(true, true, false, true)]
	[InlineData(false, true, false, false)]
	[InlineData(true, false, false, false)]
	[InlineData(true, true, true, false)]
	public void HooverForecastMatchesActualNetShields(bool sameContinent, bool factory, bool nuclear, bool gains) {
		var dam = game.Buildings.Single(b => b.name == "Hoover Dam");
		var mill = game.Buildings.Single(b => b.name == "Factory");
		other.location.continent = capital.location.continent + (sameContinent ? 0 : 1);
		capital.location.overlayTerrainType.baseShieldProduction = 20;
		other.location.overlayTerrainType.baseShieldProduction = 20;
		capital.AddBuilding(mill);
		if (factory) other.AddBuilding(mill);
		if (nuclear) other.AddBuilding(game.Buildings.Single(b => b.name == "Nuclear Plant"));
		ai.DoCorruptionCalculations(game);
		int here = capital.SustainedProduction(), there = other.SustainedProduction();
		var local = capital.ExtraOutput(dam);
		var empire = capital.ExtraOutputElsewhere(dam);
		Assert.Equal(here, capital.SustainedProduction());
		Assert.Equal(there, other.SustainedProduction());
		capital.AddBuilding(dam);
		Assert.True(capital.SustainedProduction() > here);
		Assert.Equal(gains, other.SustainedProduction() > there);
		Assert.Equal(capital.SustainedProduction() - here, local.shields);
		Assert.Equal(other.SustainedProduction() - there, empire.shields);
		Assert.Equal((0, 0, 0), capital.ExtraOutputElsewhere(dam));
	}

	[Fact]
	public void RecyclingChangesThePriceOfAdditionalIndustrialPollution() {
		var factory = game.Buildings.Single(b => b.name == "Factory");
		var coal = game.Buildings.Single(b => b.name == "Coal Plant");
		capital.AddBuilding(factory);
		capital.SetStoredShields(ai.ShieldCost(coal) - 5);
		int dirty = ModernizationAI.Industry(capital, coal, 4, game);
		capital.AddBuilding(game.Buildings.Single(b => b.name == "Recycling Center"));
		int capped = ModernizationAI.Industry(capital, coal, 4, game);
		Assert.True(capped > dirty);
		Assert.Equal(1, CityPollution.Points(capital, ai.rules));
		Assert.DoesNotContain(coal, capital.ActiveBuildings());
	}

	[Fact]
	public void ForecastReplacesTheOldPlantWithoutChangingTheCity() {
		Building Plant(string name, double bonus, int pollution = 0) => new(new SaveBuilding {
			name = name, productionBonus = bonus, maintenanceCost = 3, pollution = pollution,
			flags = { SaveBuilding.Flag.ReplacesOtherBuildings }
		}, game);
		var coal = Plant("Coal", .5, 2);
		var solar = Plant("Solar", .5);
		var nuclear = Plant("Nuclear", 2);
		capital.AddBuilding(coal);
		Assert.True(ModernizationAI.Industry(capital, solar, 0, game) > 0);
		capital.AddBuilding(nuclear);
		int before = capital.CurrentProductionYield().useful;
		int delta = capital.ExtraOutput(solar).shields;
		Assert.True(delta < 0);
		Assert.Contains(nuclear, capital.ActiveBuildings());
		Assert.DoesNotContain(solar, capital.ActiveBuildings());
		capital.AddBuilding(solar);
		Assert.Equal(before + delta, capital.CurrentProductionYield().useful);
	}

	[Fact]
	public void EqualPowerNeedsRealSavingsBeforeTheLastTurn() {
		var factory = game.Buildings.Single(b => b.name == "Factory");
		var coal = game.Buildings.Single(b => b.name == "Coal Plant");
		var hydro = game.Buildings.Single(b => b.name == "Hydro Plant");
		capital.AddBuilding(factory);
		capital.AddBuilding(coal);
		capital.SetStoredShields(ai.ShieldCost(hydro) - 1);
		Assert.Equal(0, capital.ExtraOutput(hydro).shields);
		Assert.True(ModernizationAI.Industry(capital, hydro, 0, game) > 0);
		game.turn = game.timeOptions.turnLimit - 1;
		Assert.True(ModernizationAI.Industry(capital, hydro, 0, game) < 0);
		game.turn = 100;
		capital.AddBuilding(game.Buildings.Single(b => b.name == "Recycling Center"));
		Assert.Equal(0, CityPollution.PointsSavedBy(capital, hydro));
		Assert.True(ModernizationAI.Industry(capital, hydro, 0, game) < 0);
		Assert.Contains(coal, capital.ActiveBuildings());
	}

	[Fact]
	public void IndustryRequiresUsefulShieldsAndTimeToPayBack() {
		var factory = game.Buildings.Single(b => b.name == "Factory");
		Assert.True(ModernizationAI.Industry(capital, factory, 0, game) < 0);
		capital.SetStoredShields(ai.ShieldCost(factory) - 5);
		Assert.True(ModernizationAI.Industry(capital, factory, 4, game) > 0);
		game.turn = game.timeOptions.turnLimit - 1;
		Assert.True(ModernizationAI.Industry(capital, factory, 4, game) < 0);
	}
}
