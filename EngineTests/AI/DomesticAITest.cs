using System.Linq;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

public class DomesticAITest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player ai;
	private readonly City capital;

	public DomesticAITest(SaveGameFixture fixture) {
		this.fixture = fixture;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		ai = game.players.First(p => !p.isHuman && !p.isBarbarians);
		ai.knownTechs.Clear();
		ai.civilization.traits.Clear();
		ai.civilization.favoriteGovernment = ai.civilization.shunnedGovernment = null;
		ai.ResearchQueue.Clear();
		ai.SetCurrentlyResearchedTech(null);
		Tile tile = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any());
		capital = CityInteractions.BuildCity(tile, ai, "Capital");
		EngineStorage.messagesToUI.Clear();
	}

	[Fact]
	public void AiCitizensUseTheirOwnLevelEvenWhenTheHumanPlaysOnChieftain() {
		game.gameDifficulty.NumberOfCitizensBornContent = 4;
		ai.corruptionDifficultyIndex = game.difficulties.Count;
		game.difficulties.Add(new Difficulty { NumberOfCitizensBornContent = 2 });
		ai.luxuryRate = 0;
		ai.government.militaryPoliceLimit = 0;
		var laborer = capital.residents.Single().citizenType;
		for (int i = 0; i < 2; i++)
			capital.residents.Add(new CityResident { city = capital, citizenType = laborer, nationality = ai.civilization });

		Assert.Equal(City.Mood.Unhappy, capital.RecalculateCitizenMoods(game));
		Assert.Equal(2, capital.residents.Count(r => r.mood == CityResident.Mood.Content));
		ai.isHuman = true;
		Assert.Equal(City.Mood.Happy, capital.RecalculateCitizenMoods(game));
		Assert.All(capital.residents, r => Assert.Equal(CityResident.Mood.Content, r.mood));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(10)]
	public void RecoveredCommerceIsAllocatedBeforeBuildingBonuses(int scienceRate) {
		ai.scienceRate = scienceRate;
		ai.taxRate = 10 - scienceRate;
		ai.luxuryRate = 0;
		capital.itemBeingProduced = new Inflow(new SaveInflow {
			name = "Recover commerce",
			localYield = [new(InflowYield.corruption, "inflows.result.wealth.commerce")]
		}, fixture.behaviors);
		capital.AddBuilding(game.Buildings.Single(b => b.name == "Library"));
		capital.AddBuilding(game.Buildings.Single(b => b.name == "Marketplace"));
		ai.DoCorruptionCalculations(game);
		var intact = capital.CurrentCommerceYieldRaw();
		Assert.True(intact.taxes + intact.beakers > 0);
		Assert.Equal(intact, capital.CurrentCommerceYield());
		capital.corruption = 1f / capital.TileCommerce(ai.government);
		Assert.Equal(1, capital.CurrentCommerceYieldRaw().corrupted);
		Assert.Equal(intact, capital.CurrentCommerceYield());
		var flows = ai.AggregateFlows();
		Assert.Equal(intact.taxes, flows.taxes);
		Assert.Equal(intact.beakers, flows.beakers);
		Assert.Equal(0, flows.corrupted);
		Assert.Equal(intact.taxes, capital.TaxesAtScienceRate(scienceRate));
		capital.isInCivilDisorder = true;
		Assert.Equal(capital.CurrentCommerceYieldRaw(), capital.CurrentCommerceYield());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ArmyBudgetUsesCitySizesAfterResettlementOnlyOnce(bool metropolis) {
		var next = game.governments.Single(g => g.forcedResettlement);
		next.prerequisiteTech = null;
		next.allUnitsFree = false;
		next.freeUnits = 0;
		next.freeUnitsPerTown = 1;
		next.freeUnitsPerCity = 3;
		next.freeUnitsPerMetropolis = 5;
		next.unitCost = 2;
		game.gameDifficulty.AdditionalFreeUnitSupport = 1;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 1;
		int threshold = metropolis ? game.rules.MaximumLevel2CitySize : game.rules.MaximumLevel1CitySize;
		while (capital.residents.Count <= threshold)
			capital.residents.Add(new CityResident { city = capital, citizenType = capital.residents[0].citizenType, nationality = ai.civilization });
		var troop = game.unitPrototypes.Single(u => u.name == "Spearman");
		for (int i = 0; i < 10; i++) game.SpawnUnit(ai, troop, capital.location);
		capital.SetItemBeingProduced(game.Buildings.Single(b => b.name == "Temple"));
		ai.government = game.governments.First(g => g.transitionType);
		ai.inAnarchyUntilTurn = game.turn;
		int expected = (ai.units.Count(u => u.RequiresSupport()) - 2 - (metropolis ? 3 : 1)) * 2;
		var forecast = DomesticAI.Forecast(ai, game, next);
		Assert.Equal(threshold + 1, capital.residents.Count);
		Assert.Equal(expected, forecast.Support);
		Assert.True(ai.AdoptGovernment(game, next));
		Assert.Equal(threshold + 1 - (metropolis ? 3 : 2), capital.residents.Count);
		Assert.Equal(expected, DomesticAI.Forecast(ai, game, next).Support);
		ai.gold = 100;
		var flows = ai.AggregateFlows();
		Assert.Equal(expected, flows.unitSupport);
		ai.DoPerTurnFinanceUpdates(game);
		Assert.Equal(100 + flows.taxes + flows.taxmenTaxes - flows.maintenance - expected, ai.gold);
	}

	[Fact]
	public void MaintenanceReliefCannotPayGoldWhenThereIsNoBill() {
		// Use a positive yield from the fixture as a scenario maintenance discount.
		capital.itemBeingProduced = new Inflow(new SaveInflow {
			name = "Upkeep relief",
			localYield = [new(InflowYield.maintenance, "inflows.result.wealth.commerce")]
		}, fixture.behaviors);
		Assert.True(capital.CurrentProductionYield().useful > 0);
		Assert.Equal(0, capital.MaintenanceCostsRaw());
		Assert.Equal(0, capital.MaintenanceCosts());
		capital.AddBuilding(game.Buildings.Single(b => b.name == "Temple"));
		Assert.True(capital.MaintenanceCostsRaw() > capital.MaintenanceCosts());
		ai.government.requiresMaintenance = false;
		Assert.Equal(0, ai.AggregateFlows().maintenance);
	}

	[Fact]
	public void UpkeepFollowsTheGovernmentEvenDuringTransition() {
		var temple = game.Buildings.Single(b => b.name == "Temple");
		capital.AddBuilding(temple);
		var original = ai.government;
		var anarchy = game.governments.Single(g => g.transitionType);
		Assert.True(capital.MaintenanceOf(temple) > 0);
		Assert.Equal(temple.maintenanceCost, capital.NominalMaintenance(anarchy));
		Assert.Equal(0, capital.MaintenanceCostsRaw(anarchy));
		ai.government = anarchy;
		ai.gold = 30;
		ai.DoPerTurnFinanceUpdates(game);
		Assert.Equal(30, ai.gold);
		anarchy.requiresMaintenance = true;
		ai.DoPerTurnFinanceUpdates(game);
		Assert.Equal(30 - temple.maintenanceCost, ai.gold);
		ai.government = original;
		Assert.Equal(temple.maintenanceCost, ai.AggregateFlows().maintenance);
		original.requiresMaintenance = false;
		Assert.Equal(0, ai.AggregateFlows().maintenance);
	}

	[Fact]
	public void LeaderCorruptionLevelSurvivesReloadWithoutChangingArmyAllowances() {
		game.map.optimalNumberOfCities = 20;
		ai.government.corruptionType = Government.CorruptionType.Problematic;
		game.gameDifficulty.PercentageOfOptimalCities = 100;
		game.gameDifficulty.AdditionalFreeUnitSupport = 3;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 2;
		game.rules.AiCorruptionDifficulty = null;
		ai.corruptionDifficultyIndex = null;
		Assert.Equal(21, ai.GetAdjustedOptimalCityNumber(game));
		var support = ai.TotalUnitsAllowedUnitsAndSupportCostRaw();
		int index = game.difficulties.Count;
		game.difficulties.Add(new Difficulty { PercentageOfOptimalCities = 90, CorruptionPercentage = 50 });
		game.rules.AiCorruptionDifficulty = index;
		Assert.Equal(18, ai.GetAdjustedOptimalCityNumber(game));
		Assert.Same(game.gameDifficulty, game.players.First(p => p.isHuman).PersonalDifficulty(game));

		ai.corruptionDifficultyIndex = index;
		game.rules.AiCorruptionDifficulty = null;
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(game.luaBehaviorEngine);
		EngineStorage.InitializeGameDataForTests(loaded);
		Player rival = loaded.GetPlayer(ai.id);
		Assert.Equal(18, rival.GetAdjustedOptimalCityNumber(loaded));
		rival.DoCorruptionCalculations(loaded);
		City city = rival.cities.Single();
		city.rankIndex = 9;
		city.capital = false; // a capital loses nothing
		city.CalculateCorruption(loaded);
		float maximum = (loaded.map.numTilesWide + loaded.map.numTilesTall) / 4;
		Assert.Equal(.125f + 1 / maximum, city.corruption, 5);
		Assert.Equal(support, rival.TotalUnitsAllowedUnitsAndSupportCostRaw());
		rival.corruptionDifficultyIndex = -1;
		Assert.Same(loaded.gameDifficulty, rival.PersonalDifficulty(loaded));
	}

	[Fact]
	public void SupportExemptUnitsAndFixedAllowanceSurviveReload() {
		var govt = ai.government;
		govt.allUnitsFree = false;
		govt.freeUnitsPerTown = 0;
		govt.unitCost = 3;
		game.gameDifficulty.AdditionalFreeUnitSupport = 0;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		govt.freeUnits = ai.units.Count(u => u.RequiresSupport());
		var free = game.unitPrototypes.Single(u => u.name == "Warrior");
		free.flags.Add(SaveUnitPrototype.Flag.NoSupport);
		var unit = game.SpawnUnit(ai, free, capital.location);
		Assert.Equal(0, ai.AggregateFlows().unitSupport);
		capital.SetItemBeingProduced(free);
		Assert.Equal(0, DomesticAI.Forecast(ai, game, govt).Support);
		var paid = game.unitPrototypes.Single(u => u.name == "Spearman");
		game.SpawnUnit(ai, paid, capital.location);
		Assert.Equal(3, ai.AggregateFlows().unitSupport);
		unit.nationality = game.players.Single(p => p.isHuman).civilization;
		Assert.Equal(3, ai.AggregateFlows().unitSupport);
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(game.luaBehaviorEngine);
		EngineStorage.InitializeGameDataForTests(loaded);
		Assert.False(loaded.GetUnit(unit.id).unitType.requiresSupport);
		Assert.Equal(3, loaded.GetPlayer(ai.id).AggregateFlows().unitSupport);
	}

	[Fact]
	public void ResearchCapRedirectsExcessToTaxesAndAppliesToSlidersAndAI() {
		ai.scienceRate = 8;
		ai.luxuryRate = 1;
		ai.taxRate = 1;
		var next = game.governments.Single(g => g.name == "Monarchy");
		next.scienceRateCap = 6;
		ai.government = next;
		new MsgChangeSliders(ai.id, MsgChangeSliders.DomesticPolicyChoice.MoreScience).process();
		Assert.Equal((6, 1, 3), (ai.scienceRate, ai.luxuryRate, ai.taxRate));
		ai.SetCurrentlyResearchedTech(game.techs.First().id);
		next.scienceRateCap = 0;
		DomesticAI.SetResearchBudget(ai, game, 0);
		Assert.Equal((0, 1, 9), (ai.scienceRate, ai.luxuryRate, ai.taxRate));
		Assert.Equal(0, DomesticAI.Forecast(ai, game, next).Science);
	}

	[Fact]
	public void MobilizationUsesWorkedShieldsAndAllowsAnExistingProjectToFinish() {
		Assert.False(ai.MobilizeEconomy());
		ai.knownTechs.Add(game.techs.Single(t => t.EnablesMobilization).id);
		var warrior = game.unitPrototypes.Single(t => t.name == "Warrior");
		var worker = game.unitPrototypes.Single(t => t.name == "Worker");
		var market = new Building(new SaveBuilding { name = "Market" }, game);
		var temple = new Building(new SaveBuilding { name = "Temple", culturePerTurn = 4 }, game);
		capital.AddBuilding(temple);
		capital.SetItemBeingProduced(market);
		int before = capital.CurrentProductionYield().useful;
		int tiles = capital.residents.Where(r => r.tileWorked != Tile.NONE)
			.Select(r => r.tileWorked).Append(capital.location).Count(t => t.ProductionYield(capital).yield > 0);
		int culture = capital.GetCulturePerTurnRaw();
		Assert.True(ai.MobilizeEconomy());
		Assert.False(ai.MobilizeEconomy());
		Assert.Equal(culture / 2, capital.GetCulturePerTurnRaw());
		Assert.True(market.CanProduce(capital, []));
		Assert.Equal(before, capital.CurrentProductionYield().useful);
		capital.SetItemBeingProduced(warrior);
		Assert.False(market.CanProduce(capital, []));
		Assert.True(game.Buildings.Single(b => b.name == "Barracks").CanProduce(capital, []));
		Assert.Equal(before + tiles, capital.CurrentProductionYield().useful);
		int militaryTurns = capital.TurnsToProduce(warrior);
		capital.SetItemBeingProduced(worker);
		Assert.Equal(militaryTurns, capital.TurnsToProduce(warrior));
		Assert.Equal(before, capital.CurrentProductionYield().useful);
		Assert.False(game.unitPrototypes.Single(t => t.name == "Galley").ReceivesMobilizationBonus);
		Assert.True(game.unitPrototypes.Single(t => t.name == "Carrier").ReceivesMobilizationBonus);
	}

	[Fact]
	public void WarEconomySurvivesSavingAndEndsWithPeace() {
		var rival = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(rival);
		if (ai.IsAtPeaceWith(rival)) ai.DeclareWarOn(rival, game.turn);
		ai.knownTechs.Add(game.techs.Single(t => t.EnablesMobilization).id);
		Assert.True(ai.MobilizeEconomy());
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(game.luaBehaviorEngine);
		EngineStorage.InitializeGameDataForTests(loaded);
		var ruler = loaded.GetPlayer(ai.id);
		Assert.True(ruler.mobilized);
		PlayerRelationship.SignPeaceAfterWar(ruler, loaded.GetPlayer(rival.id), loaded);
		Assert.False(ruler.mobilized);
	}

	[Fact]
	public void WealthUsesNetShieldsAndReachesTreasuryOnce() {
		capital.SetItemBeingProduced(game.Inflows.First());
		capital.AddBuilding(new Building(new SaveBuilding { name = "Industry", productionBonus = 10 }, game));
		int shields = capital.CurrentProductionYield().useful;
		Assert.True(shields >= 4);
		game.rules.ShieldCostPerGold = 4;
		Assert.Equal(shields / 4, capital.CurrentCommerceYield().wealth);
		var economics = game.techs.Single(t => t.DoublesWealthProduction);
		ai.knownTechs.Add(economics.id);
		Assert.Equal(shields / 2, capital.CurrentCommerceYield().wealth);
		ai.gold = 100;
		Assert.Equal(shields / 2, ai.AggregateFlows().wealthProduction);
		int expected = ai.gold + ai.CalculateGoldPerTurn();
		ai.DoPerTurnFinanceUpdates(game);
		Assert.Equal(expected, ai.gold);
		capital.isInCivilDisorder = true;
		Assert.Equal(0, capital.CurrentCommerceYield().wealth);
		capital.isInCivilDisorder = false;
		ai.government = game.governments.First(g => g.transitionType);
		Assert.Equal(0, ai.AggregateFlows().wealthProduction);
	}

	private void StartWar() {
		Player enemy = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(enemy);
		ai.playerRelationships[enemy.id].multiTurnDeals.Clear();
		enemy.playerRelationships[ai.id].multiTurnDeals.Clear();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void OnlyAiResumesBuildingWhenWealthNoLongerNeeded(bool human) {
		ai.isHuman = human;
		ai.gold = 500;
		game.turn = 10;
		var wealth = game.Inflows.First();
		capital.SetItemBeingProduced(wealth);
		capital.HandleCityProduction(game);
		Assert.Equal(human, capital.itemBeingProduced == wealth);
		Assert.Equal(0, capital.shieldsStored);
	}

	[Fact]
	public void ScienceCannotConsumeTransitionSavingsOrNextArmyPayment() {
		ai.gold = 20;
		ai.government.allUnitsFree = false;
		ai.government.freeUnitsPerTown = 0;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		game.gameDifficulty.AdditionalFreeUnitSupport = ai.units.Count;
		ai.government.unitCost = 2;
		var warrior = game.unitPrototypes.Single(u => u.name == "Warrior");
		capital.SetItemBeingProduced(warrior);
		capital.SetStoredShields(0);
		Assert.Equal(-2, DomesticAI.ResearchIncomeFloor(ai, 0));
		capital.SetStoredShields(ai.ShieldCost(warrior) - 1);
		// The unit completes after settlement. The following nine bills
		// cost 18 in total, leaving exactly one payment in reserve.
		Assert.Equal(0, DomesticAI.ResearchIncomeFloor(ai, 0));
		Assert.Equal(2, DomesticAI.ResearchIncomeFloor(ai, 15));
		Assert.Equal(3, DomesticAI.ResearchIncomeFloor(ai, 25));
	}

	[Fact]
	public void ResearchAccountsForACompletedFactoryAndTheLastForeignPayment() {
		ai.gold = 10;
		ai.government.allUnitsFree = true;
		ai.government.requiresMaintenance = true;
		var factory = new Building(new SaveBuilding { name = "Mill", maintenanceCost = 3, shieldCost = 40 }, game);
		capital.SetItemBeingProduced(factory);
		capital.SetStoredShields(ai.ShieldCost(factory) - 1);
		Assert.Equal(2, DomesticAI.ResearchIncomeFloor(ai, 0));
		var other = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(other);
		var deal = new MultiTurnDeal(DealType.Gold, DealSubType.GoldPerTurn, DealDetails.Inbound,
			goldPerTurn: 5, dealDuration: 5, turnStartDeal: game.turn);
		ai.playerRelationships[other.id].multiTurnDeals.Add(deal);
		// Nine turns of upkeep and five missing payments, minus our ten gold.
		Assert.Equal(5, DomesticAI.ResearchIncomeFloor(ai, 0));
		capital.isInCivilDisorder = true;
		Assert.Equal(2, DomesticAI.ResearchIncomeFloor(ai, 0));
		Assert.Equal(10, ai.gold);
		Assert.DoesNotContain(factory, capital.ActiveBuildings());
	}

	[Theory]
	[InlineData(0, 2, 0)]
	[InlineData(6, 2, -3)]
	[InlineData(30, 2, -7)]
	[InlineData(30, 10, -3)]
	[InlineData(30, 2, -3, 1)]
	public void ResearchCanUseSavingsOnlyAfterTheLastInstallment(int gold, int duration, int floor, int supplyId = 0) {
		ai.gold = gold;
		ai.government.allUnitsFree = true;
		var other = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(other);
		var deal = new MultiTurnDeal(DealType.Gold, DealSubType.GoldPerTurn, DealDetails.Outbound,
			goldPerTurn: 5, dealDuration: duration, turnStartDeal: game.turn, supplyId: supplyId);
		ai.playerRelationships[other.id].multiTurnDeals.Add(deal);
		Assert.Equal(floor, DomesticAI.ResearchIncomeFloor(ai, 0));
		Assert.Equal(duration, deal.TurnsRemaining(game.turn));
		Assert.Equal(gold, ai.gold);
	}

	[Theory]
	[InlineData(0, 0, true)]
	[InlineData(9, 0, true)]
	[InlineData(10, 0, false)]
	[InlineData(0, 1, false)]
	[InlineData(0, 0, true, true)]
	[InlineData(9, 0, true, true)]
	[InlineData(10, 0, false, true)]
	[InlineData(0, 1, false, true)]
	[InlineData(10, 0, true, false, 2)]
	[InlineData(10, 1, false, false, 2)]
	public void ResearchCanBuyOneTurnWhileProtectingReserves(int elapsed, int reserve, bool funded, bool revolution = false, int treasury = 1) {
		var enemy = game.players.Single(p => p.isHuman);
		StartWar();
		if (revolution)
			ai.inAnarchyUntilTurn = game.turn = 50;
		else
			PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		game.turn += elapsed;
		ai.government.allUnitsFree = true;
		ai.SetCurrentlyResearchedTech(game.techs.First().id);
		ai.gold = treasury;
		ai.taxRate = 10;
		ai.scienceRate = ai.luxuryRate = 0;
		int payment = ai.CalculateGoldPerTurn();
		Assert.True(payment > 0);
		PlayerRelationship.RegisterMultiTurnDeal(ai, enemy, new MultiTurnDeal(DealType.Gold,
			DealSubType.GoldPerTurn, DealDetails.Outbound, goldPerTurn: payment, dealDuration: 20, turnStartDeal: game.turn));
		DomesticAI.SetResearchBudget(ai, game, reserve);
		Assert.Equal(funded, ai.AggregateFlows().beakers > 0);
		Assert.Equal(10, ai.taxRate + ai.scienceRate + ai.luxuryRate);
		Assert.Equal(treasury, ai.gold);
		foreach (Player p in game.players) p.DoPerTurnFinanceUpdates(game);
		Assert.Equal(treasury - (funded ? 1 : 0), ai.gold);
		Assert.Equal(0, ai.LastSettlement.Value.Shortfall);
		DomesticAI.SetResearchBudget(ai, game, reserve);
		Assert.Equal(0, ai.scienceRate);
	}

	[Fact]
	public void ScienceRecoversAsTheLastTwoPaymentsComeDue() {
		ai.government.allUnitsFree = true;
		ai.SetCurrentlyResearchedTech(game.techs.First().id);
		ai.taxRate = 10;
		ai.scienceRate = ai.luxuryRate = 0;
		int payment = ai.CalculateGoldPerTurn();
		Assert.True(payment > 0);
		ai.gold = payment * 2;
		var other = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(other);
		var deal = new MultiTurnDeal(DealType.Gold, DealSubType.GoldPerTurn, DealDetails.Outbound,
			goldPerTurn: payment, dealDuration: 10, turnStartDeal: game.turn);
		PlayerRelationship.RegisterMultiTurnDeal(ai, other, deal);
		DomesticAI.SetResearchBudget(ai, game, 0);
		int before = ai.AggregateFlows().beakers;

		game.turn += 8;
		DomesticAI.SetResearchBudget(ai, game, 0);
		Assert.True(ai.AggregateFlows().beakers > before);
		for (int i = 0; i < 2; i++) {
			foreach (Player p in game.players) p.DoPerTurnFinanceUpdates(game);
			Assert.True(ai.gold >= 0);
			Assert.Contains(deal, ai.playerRelationships[other.id].multiTurnDeals);
			game.turn++;
			Trade.ExpireDeals(game);
		}
		Assert.DoesNotContain(deal, ai.playerRelationships[other.id].multiTurnDeals);
		Assert.True(ai.CalculateGoldPerTurn() >= 0);
	}

	[Fact]
	public void ResearchMustCoverTheGapBetweenSalesAndPurchases() {
		ai.gold = 12;
		ai.government.allUnitsFree = true;
		var other = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(other);
		var deals = ai.playerRelationships[other.id].multiTurnDeals;
		deals.Add(new MultiTurnDeal(DealType.Gold, DealSubType.GoldPerTurn, DealDetails.Inbound,
			goldPerTurn: 4, dealDuration: 2, turnStartDeal: game.turn));
		deals.Add(new MultiTurnDeal(DealType.Gold, DealSubType.GoldPerTurn, DealDetails.Outbound,
			goldPerTurn: 8, dealDuration: 6, turnStartDeal: game.turn));
		// Turn six needs 16 beyond current expenses. Turn ten breaks even.
		Assert.Equal(1, DomesticAI.ResearchIncomeFloor(ai, 0));
	}

	[Fact]
	public void ProlongedWarProtectsAnExtraPayrollUntilPeace() {
		ai.gold = 20;
		ai.government.allUnitsFree = false;
		ai.government.freeUnitsPerTown = 0;
		ai.government.freeUnits = 0;
		ai.government.unitCost = 3;
		game.gameDifficulty.AdditionalFreeUnitSupport = ai.units.Count(u => u.RequiresSupport());
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		capital.AddUnit(game.unitPrototypes.Single(u => u.name == "Warrior"), game);
		var enemy = game.players.Single(p => p.isHuman);
		game.turn = 40;
		ai.EnsureRelationshipExists(enemy);
		PlayerRelationship.DeclareWar(ai, enemy, false, game.turn, 0);
		Assert.Equal(17, DomesticAI.SpendableGold(ai, game));
		game.turn += Trade.DealDuration(game);
		Assert.Equal(14, DomesticAI.SpendableGold(ai, game));
		Assert.Equal(3, ai.AggregateFlows().unitSupport);
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		Assert.Equal(17, DomesticAI.SpendableGold(ai, game));
	}

	[Fact]
	public void LosingTheCapitalCanTurnAFreeArmyIntoAPaidOne() {
		var other = CityInteractions.BuildCity(PayrollCrisis(), ai, "Last town");
		game.turn += Trade.DealDuration(game);
		capital.AddDefaultCitizen(game);
		capital.AddDefaultCitizen(game);
		var field = capital.GetWorkableTiles().First();
		var enemy = game.players.Single(p => p.isHuman);
		game.SpawnUnit(enemy, game.unitPrototypes.Single(u => u.name == "Warrior"), field);
		ai.tileKnowledge.activeTiles.Add(field);
		game.SpawnUnit(ai, game.unitPrototypes.Single(u => u.name == "Spearman"), other.location);
		game.SpawnUnit(ai, game.unitPrototypes.Single(u => u.name == "Spearman"), other.location);
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 1;
		ai.government.freeUnits = ai.units.Count(u => u.RequiresSupport()) - 2;
		Assert.Equal(0, ai.TotalUnitsAllowedUnitsAndSupportCostRaw().Item3);
		int after = ai.TotalUnitsAllowedUnitsAndSupportCostRaw(ai.government, lostCity: capital).Item3;
		Assert.Equal(8, after);
		ai.gold = 16;
		Assert.Equal(0, DomesticAI.SpendableGold(ai, game));
		Assert.InRange(ai.gold - capital.goldOnDestruction, after, ai.gold);
		Assert.Equal(32, DomesticAI.ArmyReserve(ai, game, after, recruits: 1));
		Assert.Equal(2, ai.cities.Count);
		ai.government.allUnitsFree = true;
		Assert.Equal(16, DomesticAI.SpendableGold(ai, game));
	}

	[Fact]
	public void BesiegedEmpireKeepsOneArmyPaymentAfterTheLargerTownFalls() {
		var site = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any()
			&& t.DistanceTo(capital.location) >= 5);
		var island = CityInteractions.BuildCity(site, ai, "Island");
		site.continent = capital.location.continent + 1;
		capital.AddDefaultCitizen(game);
		capital.AddDefaultCitizen(game);
		var enemy = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(enemy);
		PlayerRelationship.DeclareWar(ai, enemy, false, game.turn, 0);
		var field = capital.GetWorkableTiles().First();
		game.SpawnUnit(enemy, game.unitPrototypes.Single(u => u.name == "Warrior"), field);
		ai.tileKnowledge.activeTiles.Add(field);
		Assert.Equal(5, DomesticAI.ArmyReserve(ai, game, 5));
		game.turn += Trade.DealDuration(game);
		long reserve = DomesticAI.ArmyReserve(ai, game, 5);
		Assert.Equal(10, reserve);
		ai.gold = (int)reserve;
		Assert.InRange(ai.gold - capital.goldOnDestruction, 5, ai.gold);
		ai.tileKnowledge.activeTiles.Remove(field);
		Assert.Equal(10, DomesticAI.ArmyReserve(ai, game, 5));
		ai.tileKnowledge.activeTiles.Add(field);
		island.AddDefaultCitizen(game);
		Assert.Equal(10, DomesticAI.ArmyReserve(ai, game, 5));
	}

	[Fact]
	public void GovernorCountsTheOtherCitiesWhenScoringASecondPalace() {
		var palace = game.Buildings.Single(b => b.name == "Forbidden Palace");
		ai.civilization.noSmallWonders = false;
		ai.government = game.governments.First(g => g.corruptionType == Government.CorruptionType.Communal);
		game.map.optimalNumberOfCities = 8;
		ai.corruptionDifficultyIndex = -1;
		game.gameDifficulty.PercentageOfOptimalCities = game.gameDifficulty.CorruptionPercentage = 100;
		for (int i = 1; i < 12; i++) {
			var site = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any()
				&& ai.cities.All(c => c.location.DistanceTo(t) >= 4));
			CityInteractions.BuildCity(site, ai, $"Province {i}");
		}
		var host = ai.cities[1];
		var others = ai.cities.Skip(2).ToArray();
		foreach (var city in others)
			city.location.overlayTerrainType.baseShieldProduction = 12;
		ai.DoCorruptionCalculations(game);
		var local = host.ExtraOutput(palace);
		float normal = ChooseProducible.Score(host, ai, palace);
		var gains = host.ExtraOutputElsewhere(palace);
		Assert.True(gains.shields > 0);
		foreach (var city in others) city.isInCivilDisorder = true;
		Assert.Equal(local, host.ExtraOutput(palace));
		// Disorder stops production, but the commerce saved still counts.
		Assert.Equal((gains.taxes, gains.science, 0), host.ExtraOutputElsewhere(palace));
		Assert.True(normal > ChooseProducible.Score(host, ai, palace));
		Assert.Same(capital, Assert.Single(ai.citiesWithCorruptionWonders));
	}

	[Fact]
	public void GovernorValuesExtraOutputAtCurrentRatesWithoutBuildingAnything() {
		var library = new Building(new SaveBuilding { name = "Research", researchBonus = 1 }, game);
		var market = new Building(new SaveBuilding { name = "Trade", commerceBonus = 1 }, game);
		var factory = new Building(new SaveBuilding { name = "Industry", productionBonus = 1 }, game);
		int buildings = capital.constructed_buildings.Count;
		ai.scienceRate = 10;
		ai.luxuryRate = ai.taxRate = 0;
		int science = capital.CurrentCommerceYieldRaw().beakers;
		Assert.True(science > 0);
		Assert.Equal((0, science, 0), capital.ExtraOutput(library));
		Assert.Equal((0, 0, 0), capital.ExtraOutput(market));
		Assert.True(ChooseProducible.Score(capital, ai, library) > ChooseProducible.Score(capital, ai, market));
		ai.taxRate = 10;
		ai.scienceRate = 0;
		Assert.True(ChooseProducible.Score(capital, ai, library) < ChooseProducible.Score(capital, ai, market));
		Assert.Equal((0, 0, capital.CurrentProductionYield().useful), capital.ExtraOutput(factory));
		Assert.Equal(buildings, capital.constructed_buildings.Count);
	}

	[Theory]
	[InlineData(4, 0, 2, 0, true)]
	[InlineData(1, 0, 2, 0, false)]
	[InlineData(1, 2, 0, 5, true)]
	public void WealthComparesNetGoldWhenSwitchingBetweenCommerceAndShields(
			int ratio, int trade, int otherTrade, int otherShields, bool paid) {
		ai.taxRate = 10;
		ai.gold = ai.luxuryRate = ai.scienceRate = 0;
		game.rules.ShieldCostPerGold = ratio;
		capital.SetItemBeingProduced(game.Inflows.First());
		var farmer = capital.residents.Single();
		var original = farmer.tileWorked;
		var alternative = capital.GetWorkableTiles().First(t => t != original);
		foreach (var t in capital.GetWorkableTiles()) {
			t.overlays.Clear();
			t.Resource = Resource.NONE;
			t.riverNortheast = t.riverNorthwest = t.riverSoutheast = t.riverSouthwest = false;
			t.riverNorth = t.riverSouth = t.riverEast = t.riverWest = false;
			t.baseTerrainType = t.overlayTerrainType = new TerrainType { Key = "plains", baseFoodProduction = 1 };
		}
		original.overlayTerrainType.baseCommerceProduction = trade;
		original.overlayTerrainType.baseShieldProduction = 2;
		alternative.overlayTerrainType.baseCommerceProduction = otherTrade;
		alternative.overlayTerrainType.baseShieldProduction = otherShields;
		ai.government = game.governments.Single(g => g.name == "Monarchy");
		ai.government.allUnitsFree = true;
		capital.AddBuilding(new Building(new SaveBuilding {
			name = "Upkeep", maintenanceCost = ai.CalculateGoldPerTurn() + 1
		}, game));
		Assert.Equal(-1, ai.CalculateGoldPerTurn());
		Assert.Equal(paid, CityTileAssignmentAI.CoverPayroll(ai, game, _ => 0));
		Assert.Equal(paid, ai.CalculateGoldPerTurn() >= 0);
		Assert.Same(paid ? alternative : original, farmer.tileWorked);
		Assert.Same(farmer, farmer.tileWorked.personWorkingTile);
		Assert.Null((paid ? original : alternative).personWorkingTile);
	}

	[Theory]
	[InlineData(100, true)]
	[InlineData(1, false)]
	public void EmergencyCollectorMustImproveNetRevenueAfterWealthConversion(int ratio, bool paid) {
		ai.government.allUnitsFree = true;
		ai.taxRate = 10;
		ai.gold = ai.luxuryRate = ai.scienceRate = 0;
		game.rules.ShieldCostPerGold = ratio;
		capital.SetItemBeingProduced(game.Inflows.First());
		var worker = capital.residents.Single();
		var field = worker.tileWorked;
		Assert.NotSame(Tile.NONE, field);
		field.overlayTerrainType.baseShieldProduction = 2;
		capital.AddBuilding(new Building(new SaveBuilding { name = "Factory", productionBonus = 5 }, game));
		var collector = new CitizenType { Taxes = 6 };
		game.citizenTypes.Add(collector);
		capital.AddBuilding(new Building(new SaveBuilding {
			name = "Upkeep", maintenanceCost = ai.CalculateGoldPerTurn() + 1
		}, game));
		Assert.Equal(-1, ai.CalculateGoldPerTurn());

		DomesticAI.SetResearchBudget(ai, game, 0);
		Assert.Equal(paid, ai.CalculateGoldPerTurn() >= 0);
		Assert.Same(paid ? Tile.NONE : field, worker.tileWorked);
		Assert.Same(paid ? null : worker, field.personWorkingTile);
	}

	[Fact]
	public void WealthDependsOnProjectedDeficitInsteadOfSlidersAlone() {
		ai.gold = 0;
		ai.taxRate = 10;
		ai.scienceRate = ai.luxuryRate = 0;
		capital.AddUnit(game.unitPrototypes.First(p => p.name == "Warrior"), game);
		var wealth = game.Inflows.First();
		Assert.True(ChooseProducible.Score(capital, ai, wealth) < 0);
		capital.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 25 }, game));
		Assert.True(ChooseProducible.Score(capital, ai, wealth) > 0);
		capital.SetItemBeingProduced(wealth);
		game.turn = 5;
		capital.HandleCityProduction(game);
		Assert.Same(wealth, capital.itemBeingProduced);
	}

	[Fact]
	public void AnExtraWorkerWaitsWhenTheEmpireCannotPayForIt() {
		ai.gold = 0;
		ai.government.allUnitsFree = false;
		ai.government.unitCost = 20;
		ai.government.freeUnitsPerTown = 0;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		game.gameDifficulty.AdditionalFreeUnitSupport = 0;
		capital.AddDefaultCitizen(game);
		capital.AddUnit(game.unitPrototypes.First(p => p.name == "Warrior"), game);
		var worker = game.unitPrototypes.First(p => p.name == "Worker");
		if (!ai.units.Any(u => u.unitType.isWorker))
			capital.AddUnit(worker, game);
		float paid = ChooseProducible.Score(capital, ai, worker);
		Assert.True(paid < ChooseProducible.Score(capital, ai, game.Inflows.First()));

		ai.government.allUnitsFree = true;
		Assert.True(ChooseProducible.Score(capital, ai, worker) > paid);
	}

	[Fact]
	public void LibraryBeakersCannotPayForAnExtraGarrison() {
		var warrior = game.unitPrototypes.Single(u => u.name == "Warrior");
		capital.AddUnit(warrior, game);
		capital.AddBuilding(new Building(new SaveBuilding { name = "Academy", researchBonus = 5 }, game));
		ai.SetCurrentlyResearchedTech(game.techs.First().id);
		ai.scienceRate = 10;
		ai.luxuryRate = ai.taxRate = 0;
		ai.government.allUnitsFree = false;
		ai.government.freeUnitsPerTown = 0;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		game.gameDifficulty.AdditionalFreeUnitSupport = ai.units.Count;
		ai.government.unitCost = capital.TaxesAtScienceRate(3) + 1;
		Assert.True(ai.government.unitCost <= capital.TaxesAtScienceRate(1));
		Assert.True(ai.AggregateFlows().beakers > 3 * ai.government.unitCost);
		var wealth = game.Inflows.First();
		Assert.True(ChooseProducible.Score(capital, ai, warrior) < ChooseProducible.Score(capital, ai, wealth));
		StartWar();
		Assert.True(ChooseProducible.Score(capital, ai, warrior) > ChooseProducible.Score(capital, ai, wealth));
		game.turn += Trade.DealDuration(game);
		Assert.True(ChooseProducible.Score(capital, ai, warrior) < ChooseProducible.Score(capital, ai, wealth));
		Assert.Equal(10, ai.scienceRate);
	}

	[Fact]
	public void OtherCitiesCompeteForTheSameFreeUnitSlots() {
		var warrior = game.unitPrototypes.Single(u => u.name == "Warrior");
		var tile = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any()
			&& t.RankDistanceTo(capital.location) > 5 && t.cityAtTile == null);
		var town = CityInteractions.BuildCity(tile, ai, "Town");
		capital.AddUnit(warrior, game);
		capital.SetItemBeingProduced(warrior);
		town.SetItemBeingProduced(game.Inflows.First());
		ai.government.allUnitsFree = false;
		ai.government.unitCost = 10;
		ai.government.freeUnitsPerTown = 0;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		game.gameDifficulty.AdditionalFreeUnitSupport = ai.units.Count + 1;
		float free = ChooseProducible.Score(capital, ai, warrior);
		town.SetItemBeingProduced(warrior);
		Assert.Equal(0, ai.AggregateFlows().unitSupport);
		Assert.True(ChooseProducible.Score(capital, ai, warrior) < free);
		ai.government.allUnitsFree = true;
		Assert.Equal(free, ChooseProducible.Score(capital, ai, warrior));
	}

	[Fact]
	public void CourthouseForecastMatchesActualLocalGainsWithoutChangingTheCity() {
		var court = game.Buildings.First(b => b.reducesCorruption);
		ai.government.hasTilePenalty = false;
		ai.taxRate = 10;
		ai.scienceRate = ai.luxuryRate = 0;
		game.map.optimalNumberOfCities = 10;
		game.gameDifficulty.PercentageOfOptimalCities = 100;
		// Enough output for the savings to add up to whole units.
		foreach (var terrain in game.terrainTypes) {
			terrain.baseCommerceProduction = 6;
			terrain.baseShieldProduction = 6;
		}
		// A capital loses nothing, nor does anyone without one.
		Tile site = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.HasCity() && !t.unitsOnTile.Any()
			&& t.DistanceTo(capital.location) >= 4);
		CityInteractions.BuildCity(site, ai, "Seat").capital = true;
		capital.capital = false;
		ai.DoCorruptionCalculations(game);
		capital.rankIndex = 10;
		capital.CalculateCorruption(game);
		var before = capital.CurrentCommerceYieldRaw();
		int shields = capital.CurrentProductionYield().useful;
		var projected = capital.ExtraOutput(court);
		Assert.True(projected.taxes > 0);
		Assert.Equal(before, capital.CurrentCommerceYieldRaw());
		Assert.DoesNotContain(court, capital.ActiveBuildings());
		capital.AddBuilding(court);
		capital.CalculateCorruption(game);
		Assert.Equal(capital.CurrentCommerceYieldRaw().taxes - before.taxes, projected.taxes);
		Assert.Equal(capital.CurrentProductionYield().useful - shields, projected.shields);
		Assert.Equal((0, 0, 0), capital.ExtraOutput(court));
	}

	private static Tech Advance(int id, int cost = 5) => new() {
		id = ID.FromString($"tech-{id}"), Name = $"Advance {id}",
		Cost = cost, EraCivilopediaName = EraUtils.ANCIENT_TIMES_CVLPD,
	};

	[Fact]
	public void WarFavorsMilitaryResearchButOnlyForUnitsWeCanBuild() {
		var science = Advance(501);
		var defense = Advance(502, 6);
		game.Buildings.First(b => b.researchBonus > 0).requiredTech = science;
		var unit = new UnitPrototype { requiredTech = defense, defense = 3, producibleBy = [ai.civilization] };
		game.unitPrototypes.Add(unit);
		Assert.Same(science, DomesticAI.ChooseResearch(ai, game, [science, defense]));
		StartWar();
		Assert.Same(defense, DomesticAI.ChooseResearch(ai, game, [science, defense]));
		unit.producibleBy.Clear();
		Assert.Same(science, DomesticAI.ChooseResearch(ai, game, [science, defense]));
	}

	[Fact]
	public void CatchUpUsesKnownPricesAndPrioritizesAdvancingAnEra() {
		var optional = Advance(501, 10);
		var common = Advance(502, 10);
		var required = Advance(503, 28);
		required.RequiredForEraAdvancement = true;
		var rival = game.players.Single(p => p.isHuman);
		rival.knownTechs.Clear();
		rival.knownTechs.Add(common.id);
		ai.playerRelationships.Remove(rival.id);
		Assert.Same(optional, DomesticAI.ChooseResearch(ai, game, [optional, common]));
		ai.EnsureRelationshipExists(rival);
		Assert.Same(common, DomesticAI.ChooseResearch(ai, game, [optional, common]));
		Assert.Same(common, DomesticAI.ChooseResearch(ai, game, [common, required]));
		rival.eraCivilopediaName = EraUtils.MIDDLE_AGES_CVLPD;
		Assert.Same(required, DomesticAI.ChooseResearch(ai, game, [common, required]));
	}

	[Fact]
	public void IndustrialResearchFollowsAircraftPrerequisitesUntilFlightIsKnown() {
		var bomber = game.unitPrototypes.Single(u => u.name == "Bomber");
		var flight = bomber.requiredTech;
		Assert.Empty(ModernizationAI.AviationPath(ai, game));
		ai.eraCivilopediaName = EraUtils.INDUSTRIAL_AGE_CVLPD;
		var path = ModernizationAI.AviationPath(ai, game);
		Assert.Contains(flight, path);
		Assert.All(flight.Prerequisites, tech => Assert.Contains(tech, path));
		ai.knownTechs.Add(flight.id);
		Assert.Empty(ModernizationAI.AviationPath(ai, game));
	}

	[Fact]
	public void FreeAdvancesPreferTheCostlierOfTwoEquivalentOptions() {
		var cheap = Advance(501);
		var expensive = Advance(502, 12);
		var locked = Advance(503, 50);
		locked.Prerequisites.Add(cheap);
		Assert.Same(cheap, DomesticAI.ChooseResearch(ai, game, [cheap, expensive, locked]));
		Assert.Same(expensive, DomesticAI.ChooseResearch(ai, game, [cheap, expensive, locked], free: true));
	}

	[Fact]
	public void ExistingResearchAndQueuedChoicesArePreserved() {
		var queued = game.techs.Last(t => t.Prerequisites.Count == 0);
		ai.AddTechItemToResearchQueue(queued);
		PlayerAI.MaybePickTechToResearch(ai, game.techs);
		ai.beakers = 11;
		PlayerAI.MaybePickTechToResearch(ai, game.techs);
		Assert.Equal(queued.id, ai.currentlyResearchedTech);
		Assert.Equal(11, ai.beakers);
		Assert.Same(queued, Assert.Single(ai.ResearchQueue));
	}

	[Theory]
	[InlineData("Republic")]
	[InlineData("Monarchy")]
	[InlineData("Communism")]
	public void ForecastMatchesActualFinancesWithoutChangingTheEmpire(string name) {
		var tile = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any()
			&& t.RankDistanceTo(capital.location) > 5 && t.cityAtTile == null);
		CityInteractions.BuildCity(tile, ai, "Town");
		foreach (var city in ai.cities)
			city.SetItemBeingProduced(game.Buildings.Single(b => b.name == "Temple"));
		capital.AddBuilding(new Building(new SaveBuilding {
			name = "Exchange", maintenanceCost = 1, commerceBonus = 1, researchBonus = 1
		}, game));
		var other = game.players.Single(p => p.isHuman);
		ai.EnsureRelationshipExists(other);
		PlayerRelationship.RegisterMultiTurnDeal(ai, other, new MultiTurnDeal(DealType.DiplomaticAgreement,
			DealSubType.GoldPerTurn, DealDetails.Outbound, goldPerTurn: 1, turnStartDeal: game.turn));
		ai.luxuryRate = 2;
		ai.taxRate = 5;
		ai.scienceRate = 3;
		ai.DoCorruptionCalculations(game);
		var old = ai.government;
		var before = ai.AggregateFlows();
		var corruption = ai.cities.Select(c => c.corruption).ToArray();
		var candidate = game.governments.Single(g => g.name == name);
		var forecast = DomesticAI.Forecast(ai, game, candidate);
		Assert.Same(old, ai.government);
		Assert.Equal((2, 5, 3), (ai.luxuryRate, ai.taxRate, ai.scienceRate));
		Assert.Equal(before, ai.AggregateFlows());
		Assert.Equal(corruption, ai.cities.Select(c => c.corruption).ToArray());

		ai.government = candidate;
		ai.DoCorruptionCalculations(game);
		int best = 0;
		for (int rate = 0; rate <= 8; ++rate) {
			ai.scienceRate = rate;
			ai.taxRate = 8 - rate;
			var flows = ai.AggregateFlows();
			if (rate == 0)
				Assert.Equal(flows.Netflows(), forecast.Balance);
			if (flows.Netflows() >= 0)
				best = System.Math.Max(best, flows.beakers);
		}
		Assert.True(best > 0);
		Assert.Equal(best, forecast.Science);
	}

	[Fact]
	public void AlternativeLuxuryForecastLeavesActualRatesUntouched() {
		ai.luxuryRate = 5;
		ai.taxRate = 3;
		ai.scienceRate = 2;
		var preview = DomesticAI.Forecast(ai, game, ai.government, 0);
		Assert.Equal((5, 3, 2), (ai.luxuryRate, ai.taxRate, ai.scienceRate));
		ai.luxuryRate = 0;
		ai.taxRate = 8;
		Assert.Equal(preview, DomesticAI.Forecast(ai, game, ai.government));
	}

	[Fact]
	public void RevolutionWaitsOneTurnForAnImminentDiscovery() {
		UnlockGovernments();
		var tech = game.techs.First(t => !ai.HasTech(t.id));
		ai.SetCurrentlyResearchedTech(tech.id);
		ai.turnsResearched = ai.rules.MinimumResearchTime - 1;
		ai.beakers = game.TechCostFor(tech, ai) - 1;
		ai.scienceRate = 10;
		ai.taxRate = ai.luxuryRate = 0;
		Assert.Equal(1, ai.EstimateTurnsToResearch(game, tech));
		DomesticAI.ConsiderRevolution(ai, game);
		Assert.False(ai.government.transitionType);
		ai.SetCurrentlyResearchedTech(null);
		game.turn++;
		DomesticAI.ConsiderRevolution(ai, game);
		Assert.True(ai.government.transitionType);
	}

	[Fact]
	public void RecruitmentCanEraseTheRepublicsTradeAdvantage() {
		UnlockGovernments();
		var monarchy = game.governments.Single(g => g.name == "Monarchy");
		var republic = game.governments.Single(g => g.name == "Republic");
		ai.government = monarchy;
		capital.SetItemBeingProduced(game.unitPrototypes.Single(u => u.name == "Warrior"));
		var current = DomesticAI.Forecast(ai, game, monarchy);
		var projected = DomesticAI.Forecast(ai, game, republic);
		Assert.True(projected.Support > current.Support);
		Assert.True(projected.Science < current.Science);
		DomesticAI.ConsiderRevolution(ai, game);
		Assert.Same(monarchy, ai.government);
	}

	[Fact]
	public void PlayerRevolutionSurvivesReloadAndRejectsDuplicateOrPrematureOrders() {
		UnlockGovernments();
		ai.isHuman = true;
		ai.civilization.traits.Add(Civilization.Trait.Religious);
		game.turn = 20;
		var original = ai.government;
		var republic = game.governments.Single(g => g.name == "Republic");
		new SelectGovernmentMsg(ai, republic).process();
		Assert.Same(original, ai.government);
		new StartGovernmentTransitionMsg(ai).process();
		Assert.True(ai.government.transitionType);
		Assert.Equal(22, ai.inAnarchyUntilTurn);
		Assert.Equal(0, capital.CurrentProductionYield().useful);
		game.turn++;
		new StartGovernmentTransitionMsg(ai).process();
		new SelectGovernmentMsg(ai, republic).process();
		Assert.True(ai.government.transitionType);
		Assert.Equal(22, ai.inAnarchyUntilTurn);

		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var ruler = loaded.GetPlayer(ai.id);
		Assert.Equal(22, ruler.inAnarchyUntilTurn);
		loaded.turn = 22;
		var next = loaded.governments.Single(g => g.name == "Republic");
		new SelectGovernmentMsg(ruler, loaded.governments.First(g => !ruler.HasTech(g.prerequisiteTech))).process();
		new SelectGovernmentMsg(ruler, ruler.government).process();
		Assert.True(ruler.government.transitionType);
		var city = ruler.cities.First();
		city.corruption = -1;
		new SelectGovernmentMsg(ruler, next).process();
		Assert.Same(next, ruler.government);
		Assert.True(city.corruption >= 0);
		Assert.True(city.CurrentProductionYield().useful > 0);
		Assert.Equal(22, ruler.inAnarchyUntilTurn);
	}

	[Fact]
	public void ExhaustedFrontBlocksFragileGovernmentUntilPeace() {
		UnlockGovernments();
		var republic = game.governments.Single(g => g.name == "Republic");
		republic.warWeariness = 2;
		StartWar();
		var enemy = game.players.Single(p => p.isHuman);
		ai.playerRelationships[enemy.id].warWearinessPoints = 91;
		Assert.True(ai.BeginRevolution(game));
		game.turn = ai.inAnarchyUntilTurn;
		Assert.DoesNotContain(republic, ai.GetAvailableGovernments(game));
		Assert.False(ai.AdoptGovernment(game, republic));
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		Assert.True(ai.AdoptGovernment(game, republic));
	}

	[Fact]
	public void RevolutionRefreshesLuxuryHappinessWithoutSettlingAnExtraTurn() {
		UnlockGovernments();
		ai.scienceRate = ai.taxRate = 0;
		ai.luxuryRate = 10;
		ai.PersonalDifficulty(game).NumberOfCitizensBornContent = 1;
		var worker = capital.residents.First(r => r.IsLaborer);
		ai.RecalculateCitizenMoods(game);
		Assert.Equal(CityResident.Mood.Happy, worker.mood);
		Assert.True(ai.BeginRevolution(game));
		Assert.Equal(CityResident.Mood.Content, worker.mood);
		game.turn = ai.inAnarchyUntilTurn;
		capital.isInCivilDisorder = true;
		capital.turnsInCivilDisorder = 2;
		Assert.True(ai.AdoptGovernment(game, game.governments.Single(g => g.name == "Republic")));
		Assert.Equal(CityResident.Mood.Happy, worker.mood);
		Assert.True(capital.isInCivilDisorder);
		Assert.Equal(2, capital.turnsInCivilDisorder);
		Assert.Equal(500, ai.gold);
	}

	private void UnlockGovernments() {
		foreach (var g in game.governments.Where(g => g.name is "Republic" or "Monarchy"))
			ai.knownTechs.Add(g.prerequisiteTech);
		ai.gold = 500;
	}

	[Fact]
	public void VoluntaryRevolutionWaitsForNewlyCapturedResidents() {
		UnlockGovernments();
		game.gameDifficulty.AdditionalFreeUnitSupport = 2;
		capital.lastConquestTurn = game.turn;
		var resident = capital.residents.Single();
		resident.isResisting = true;
		DomesticAI.ConsiderRevolution(ai, game);
		Assert.False(ai.government.transitionType);
		resident.isResisting = false;
		DomesticAI.ConsiderRevolution(ai, game);
		Assert.True(ai.government.transitionType);
	}

	[Theory]
	[InlineData(false, "Republic")]
	[InlineData(true, "Monarchy")]
	public void AnarchySurvivesReloadAndEndsAccordingToCurrentWarStatus(bool war, string expected) {
		UnlockGovernments();
		// Make trade profitable even after the capital trains its first defender.
		game.gameDifficulty.AdditionalFreeUnitSupport = 2;
		DomesticAI.ConsiderRevolution(ai, game);
		Assert.True(ai.government.transitionType);
		if (war) StartWar();
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		Player ruler = loaded.GetPlayer(ai.id);
		loaded.turn = ai.inAnarchyUntilTurn - 1;
		DomesticAI.FinishRevolution(ruler, loaded);
		Assert.True(ruler.government.transitionType);
		loaded.turn++;
		DomesticAI.FinishRevolution(ruler, loaded);
		Assert.Equal(expected, ruler.government.name);
	}

	[Fact]
	public void ARecentRevolutionPreventsSwitchingRightBack() {
		UnlockGovernments();
		game.gameDifficulty.AdditionalFreeUnitSupport = 2;
		ai.government = game.governments.Single(g => g.name == "Monarchy");
		ai.inAnarchyUntilTurn = 10;
		game.turn = 29;
		DomesticAI.ConsiderRevolution(ai, game);
		Assert.Equal("Monarchy", ai.government.name);
		game.turn++;
		DomesticAI.ConsiderRevolution(ai, game);
		Assert.True(ai.government.transitionType);
	}

	[Fact]
	public void StandardAnarchyDoesNotReserveMaintenanceFromTheOldGovernment() {
		UnlockGovernments();
		ai.gold = 0;
		capital.AddBuilding(game.Buildings.Single(b => b.name == "Temple"));
		Assert.True(ai.AggregateFlows().maintenance > 0);
		Assert.Equal(0, DomesticAI.ConsiderRevolution(ai, game));
		Assert.True(ai.government.transitionType);
	}

	[Fact]
	public void RevolutionWaitsForFundsAndDoesNotInterruptAGoldenAge() {
		UnlockGovernments();
		game.governments.Single(g => g.transitionType).requiresMaintenance = true;
		ai.gold = 0;
		capital.AddBuilding(game.Buildings.Single(b => b.name == "Temple"));
		int needed = DomesticAI.ConsiderRevolution(ai, game);
		Assert.True(needed > 0);
		Assert.False(ai.government.transitionType);
		ai.SetCurrentlyResearchedTech(game.techs.First().id);
		DomesticAI.SetResearchBudget(ai, game, needed);
		Assert.True(ai.CalculateGoldPerTurn() > 0);
		ai.gold = needed;
		ai.goldenAgeEnds = game.turn + 5;
		DomesticAI.ConsiderRevolution(ai, game);
		Assert.False(ai.government.transitionType);
		game.turn += 5;
		DomesticAI.ConsiderRevolution(ai, game);
		Assert.True(ai.government.transitionType);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async System.Threading.Tasks.Task TechnologyTradesCannotSpendTheTransitionFund(bool buyerInitiates) {
		var seller = game.players.First(p => p != ai && !p.isHuman && !p.isBarbarians);
		game.players.RemoveAll(p => p != ai && p != seller);
		seller.gold = 0;
		seller.knownTechs.Clear();
		var tech = game.techs.First(t => t.Cost > 0);
		seller.knownTechs.Add(tech.id);
		ai.EnsureRelationshipExists(seller);
		ai.government = game.governments.Single(g => g.transitionType);
		ai.government.requiresMaintenance = true; // Custom transition with ongoing upkeep.
		ai.inAnarchyUntilTurn = game.turn + 7;
		capital.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 40 }, game));
		ai.gold = 280;
		var initiator = buyerInitiates ? ai : seller;
		await PlayerAI.AttemptTrading(initiator);
		Assert.Equal(280, ai.gold);
		Assert.DoesNotContain(tech.id, ai.knownTechs);

		// The reserve remains untouched once the actual asking price is available.
		ai.gold += Trade.TechnologyValue(game, tech, ai);
		await PlayerAI.AttemptTrading(initiator);
		Assert.Contains(tech.id, ai.knownTechs);
		Assert.True(ai.gold >= 280);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void LastMinuteLossOnlyCutsNecessaryAiScience(bool human) {
		ai.isHuman = human;
		ai.gold = 0;
		ai.scienceRate = 10;
		ai.luxuryRate = ai.taxRate = 0;
		capital.AddBuilding(game.Buildings.Single(b => b.name == "Temple"));
		Assert.True(ai.CalculateGoldPerTurn() < 0);
		DomesticAI.CoverUnexpectedLoss(ai, game);
		if (human) {
			Assert.Equal(10, ai.scienceRate);
			return;
		}
		Assert.True(ai.CalculateGoldPerTurn() >= 0);
		Assert.InRange(ai.scienceRate, 1, 9);
		Assert.Equal(10, ai.taxRate + ai.scienceRate);
		ai.scienceRate++;
		ai.taxRate--;
		Assert.True(ai.CalculateGoldPerTurn() < 0);
	}

	[Fact]
	public void WartimePayrollOnlyReleasesRedundantPaidWorkers() {
		StartWar();
		ai.gold = ai.scienceRate = ai.luxuryRate = 0;
		ai.taxRate = 10;
		ai.government.allUnitsFree = false;
		ai.government.freeUnitsPerTown = 0;
		ai.government.freeUnits = 0;
		ai.government.unitCost = 8;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		game.gameDifficulty.AdditionalFreeUnitSupport = 0;
		var worker = game.unitPrototypes.Single(u => u.name == "Worker");
		foreach (var initial in ai.units.Where(u => u.unitType.isWorker).ToList())
			game.RemoveUnit(initial);
		var first = game.SpawnUnit(ai, worker, capital.location);
		var second = game.SpawnUnit(ai, worker, capital.location);
		Assert.Null(DomesticAI.SurplusWorker(ai));
		var third = game.SpawnUnit(ai, worker, capital.location);
		first.WorkerJob = second.WorkerJob = game.Terraforms.First();
		Assert.Same(third, DomesticAI.SurplusWorker(ai));
		third.WorkerJob = first.WorkerJob;
		Assert.Null(DomesticAI.SurplusWorker(ai));
		third.WorkerJob = null;
		ai.gold = -5 * ai.CalculateGoldPerTurn();
		Assert.Null(DomesticAI.SurplusWorker(ai));
		ai.gold = 0;
		ai.isHuman = true;
		Assert.Null(DomesticAI.SurplusWorker(ai));
	}

	private Tile PayrollCrisis() {
		StartWar();
		game.gameDifficulty = game.difficulties[2];
		ai.gold = ai.scienceRate = ai.luxuryRate = 0;
		ai.taxRate = 10;
		ai.government.allUnitsFree = false;
		ai.government.freeUnits = ai.government.freeUnitsPerTown = 0;
		ai.government.unitCost = 8;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = game.gameDifficulty.AdditionalFreeUnitSupport = 0;

		var island = game.map.tiles.First(t => t.IsLand() && t.RankDistanceTo(capital.location) > 4
			&& !t.HasCity() && !t.unitsOnTile.Any() && t.GetTilesWithinRankDistance(3)
				.All(n => !Tile.IsTileValid(n) || (!n.HasCity() && !n.unitsOnTile.Any())));
		island.continent = capital.location.continent + 1;
		return island;
	}

	[Theory]
	[InlineData(1, 1, true)]
	[InlineData(1, 2, false)]
	[InlineData(3, 3, false)]
	public void PreemptiveTaxesMustCloseTheRecurringGapWithoutLosingFood(int loss, int treasury, bool switched) {
		PayrollCrisis();
		ai.gold = treasury;
		ai.government.unitCost = 1;
		capital.AddUnit(game.unitPrototypes.First(p => p.name == "Warrior"), game);
		Assert.True(ai.AggregateFlows().unitSupport > 0);
		var entertainer = new CitizenType { Luxuries = 2 };
		var extra = new CityResident { city = capital, citizenType = entertainer, nationality = ai.civilization };
		capital.AddCitizen(extra);
		game.citizenTypes.Add(new CitizenType { Taxes = 2 });
		int food = capital.FoodGrowthPerTurn();
		capital.AddBuilding(new Building(new SaveBuilding {
			name = "Upkeep", maintenanceCost = ai.CalculateGoldPerTurn() + loss
		}, game));
		Assert.Equal(-loss, ai.CalculateGoldPerTurn());

		DomesticAI.SetResearchBudget(ai, game, 0);

		Assert.Equal(switched ? 2 : 0, extra.citizenType.Taxes);
		Assert.Equal(switched ? 2 - loss : -loss, ai.CalculateGoldPerTurn());
		Assert.Equal(food, capital.FoodGrowthPerTurn());
		Assert.Equal(treasury, ai.gold);
	}

	[Fact]
	public void EmergencyLaborReserveCountsOnlyLocalCaptivesAndKeepsAPaidWorker() {
		var island = PayrollCrisis();
		var worker = game.unitPrototypes.Single(u => u.name == "Worker");
		foreach (var initial in ai.units.Where(u => u.unitType.isWorker).ToList())
			game.RemoveUnit(initial);
		var home = capital.location;
		var paid = game.SpawnUnit(ai, worker, home);
		var busy = game.SpawnUnit(ai, worker, home);
		busy.WorkerJob = game.Terraforms.First();
		void Captive(Tile tile) => game.SpawnUnit(ai, worker, tile).nationality = game.players.Single(p => p.isHuman).civilization;
		Captive(island);
		Captive(home);
		Assert.Null(DomesticAI.SurplusWorker(ai));
		Captive(home);
		Assert.Same(paid, DomesticAI.SurplusWorker(ai));
		ai.gold = -ai.CalculateGoldPerTurn();
		Assert.Null(DomesticAI.SurplusWorker(ai));
		ai.gold = 0;
		game.RemoveUnit(paid);
		busy.WorkerJob = null;
		Captive(home);
		Captive(home);
		Assert.Null(DomesticAI.SurplusWorker(ai));
	}

	[Fact]
	public void OnlyAnIdlePaidScoutCanBeRetiredToCoverAnImmediateDeficit() {
		var field = PayrollCrisis();
		var scout = game.SpawnUnit(ai, game.unitPrototypes.Single(u => u.name == "Scout"), field);
		Assert.Same(scout, DomesticAI.IdleScout(ai, game, []));
		Assert.Null(DomesticAI.IdleScout(ai, game, [scout]));
		ai.gold = -ai.CalculateGoldPerTurn();
		Assert.Null(DomesticAI.IdleScout(ai, game, []));
		ai.gold = 0;
		scout.unitType.flags.Add(SaveUnitPrototype.Flag.NoSupport);
		Assert.Null(DomesticAI.IdleScout(ai, game, []));
	}

	[Fact]
	public void TrimOnlyUnescortedGunsAndKeepTwoInTheField() {
		var field = PayrollCrisis();
		var gun = game.unitPrototypes.Single(u => u.name == "Catapult");
		var first = game.SpawnUnit(ai, gun, field);
		var second = game.SpawnUnit(ai, gun, field);
		Assert.Null(DomesticAI.SurplusSiegeGun(ai, game));
		first.experienceLevel = new ExperienceLevel("Vet", "Veteran", 6, 0, 0);
		second.hasAttackedThisTurn = true;
		var spare = game.SpawnUnit(ai, gun, field);
		ai.luxuryRate = 1;
		Assert.Null(DomesticAI.SurplusSiegeGun(ai, game));
		ai.luxuryRate = 0;
		Assert.Same(spare, DomesticAI.SurplusSiegeGun(ai, game));
		gun.isLandBombardmentLethal = true;
		Assert.Null(DomesticAI.SurplusSiegeGun(ai, game));
		gun.isLandBombardmentLethal = false;
		game.SpawnUnit(ai, game.unitPrototypes.Single(u => u.name == "Spearman"), field);
		Assert.Null(DomesticAI.SurplusSiegeGun(ai, game));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void OnlyAnIdleCourthouseCanFinanceTheLastGarrison(bool wealth) {
		PayrollCrisis();
		var courthouse = game.Buildings.Single(b => b.name == "Courthouse");
		capital.AddBuilding(courthouse);
		var warrior = game.unitPrototypes.Single(u => u.name == "Warrior");
		capital.SetItemBeingProduced(wealth ? game.Inflows.First() : warrior);
		game.SpawnUnit(ai, warrior, capital.location);
		ai.government.unitCost = 40;
		Assert.True(capital.IsCapital());
		int price = BuildingSales.Price(ai, courthouse);
		int credit = price + capital.MaintenanceOf(courthouse);
		int debt = -ai.CalculateGoldPerTurn();
		Assert.True(debt > credit);
		ai.gold = debt - credit - 1;
		Assert.False(DomesticAI.FundLastGarrison(ai, game));
		ai.gold = debt;
		Assert.False(DomesticAI.FundLastGarrison(ai, game));
		ai.gold = debt - credit;
		ai.isHuman = true;
		Assert.False(DomesticAI.FundLastGarrison(ai, game));
		ai.isHuman = false;
		courthouse.contentFacesInCity = 1;
		Assert.False(DomesticAI.FundLastGarrison(ai, game));
		courthouse.contentFacesInCity = 0;
		capital.lastSaleTurn = game.turn;
		Assert.False(DomesticAI.FundLastGarrison(ai, game));
		capital.lastSaleTurn = null;
		if (!wealth) {
			var project = new Building(new SaveBuilding { name = "Archive" }, game) { requiredBuilding = courthouse };
			game.Buildings.Add(project);
			Assert.True(capital.QueueProduction(game, project));
			Assert.False(DomesticAI.FundLastGarrison(ai, game));
			Assert.Same(project, Assert.Single(capital.ProductionQueue));
			capital.ClearProductionQueue();
		}
		Assert.Equal(debt - credit, ai.gold);
		if (wealth)
			Assert.True(DomesticAI.FundLastGarrison(ai, game));
		else
			DomesticAI.CoverUnexpectedLoss(ai, game);
		Assert.DoesNotContain(capital.constructed_buildings, cb => cb.building == courthouse);
		Assert.Equal(game.turn, capital.lastSaleTurn);
		Assert.Equal(0, ai.gold + ai.CalculateGoldPerTurn());
	}

	[Fact]
	public void LastTownBudgetsForAnEscortWithoutProtectingEveryDuplicate() {
		PayrollCrisis();
		var warrior = game.unitPrototypes.Single(u => u.name == "Warrior");
		var guards = Enumerable.Range(0, 8).Select(_ => game.SpawnUnit(ai, warrior, capital.location)).ToList();
		game.SpawnUnit(ai, game.unitPrototypes.Single(u => u.name == "Settler"), capital.location);
		ai.gold = -2 * ai.CalculateGoldPerTurn();
		Assert.Contains(DomesticAI.SurplusReserve(ai, game, []), guards);
		Assert.Null(DomesticAI.SurplusReserve(ai, game, [guards[0]]));
		ai.gold = 0;
		Assert.Contains(DomesticAI.SurplusReserve(ai, game, guards.Take(3).ToHashSet()), guards.Skip(3));
		Assert.Null(DomesticAI.SurplusReserve(ai, game, guards.Take(4).ToHashSet()));
	}

	[Fact]
	public void PostAnarchyCutsProtectFrontLinesPoliceAndAssignedUnits() {
		PayrollCrisis();
		game.turn = 50;
		var warrior = game.unitPrototypes.Single(u => u.name == "Warrior");
		var guards = Enumerable.Range(0, 4).Select(_ => game.SpawnUnit(ai, warrior, capital.location)).ToList();
		ai.government.militaryPoliceLimit = 3;
		ai.gold = -ai.CalculateGoldPerTurn();
		Assert.Null(DomesticAI.SurplusReserve(ai, game, []));
		ai.inAnarchyUntilTurn = game.turn;
		Assert.Contains(DomesticAI.SurplusReserve(ai, game, []), guards);
		Assert.Null(DomesticAI.SurplusReserve(ai, game, [guards[0]]));
		ai.government.militaryPoliceLimit = 4;
		Assert.Null(DomesticAI.SurplusReserve(ai, game, []));
		ai.government.militaryPoliceLimit = 3;
		ai.gold = -10 * ai.CalculateGoldPerTurn();
		Assert.Null(DomesticAI.SurplusReserve(ai, game, []));
		ai.gold = 0;
		var enemy = game.players.Single(p => p.isHuman);
		var field = capital.GetWorkableTiles().First();
		game.SpawnUnit(enemy, warrior, field);
		ai.tileKnowledge.activeTiles.Add(field);
		Assert.Null(DomesticAI.SurplusReserve(ai, game, []));
		ai.tileKnowledge.activeTiles.Remove(field);
		game.turn += 10;
		ai.gold = -ai.CalculateGoldPerTurn();
		Assert.Null(DomesticAI.SurplusReserve(ai, game, []));
		ai.gold--;
		Assert.Contains(DomesticAI.SurplusReserve(ai, game, []), guards);
		ai.isHuman = true;
		Assert.Null(DomesticAI.SurplusReserve(ai, game, []));
	}

	[Fact]
	public void PayrollCanReleaseOnlyADuplicateIdleFerryInTheSamePort() {
		PayrollCrisis();
		var galley = game.unitPrototypes.Single(u => u.name == "Galley");
		var spare = game.SpawnUnit(ai, galley, capital.location);
		Assert.Null(DomesticAI.SurplusTransport(ai, game, []));
		var veteran = game.SpawnUnit(ai, galley, capital.location);
		veteran.experienceLevel = game.GetExperienceLevelAfter(game.defaultExperienceLevel);
		Assert.Same(spare, DomesticAI.SurplusTransport(ai, game, []));
		Assert.Null(DomesticAI.SurplusTransport(ai, game, [spare]));
		Assert.Null(DomesticAI.SurplusTransport(ai, game, [veteran]));
		ai.gold = -5 * ai.CalculateGoldPerTurn();
		Assert.Null(DomesticAI.SurplusTransport(ai, game, []));
		ai.gold = 0;
		var settler = game.SpawnUnit(ai, game.unitPrototypes.Single(u => u.name == "Settler"), capital.location);
		Assert.Null(DomesticAI.SurplusTransport(ai, game, []));
		settler.BoardTransport(veteran);
		Assert.Null(DomesticAI.SurplusTransport(ai, game, []));
	}

	[Fact]
	public void LastTownOnlyReleasesAnIsolatedVeteranGunForAnImmediateShortfall() {
		var field = PayrollCrisis();
		var gun = game.unitPrototypes.Single(u => u.name == "Catapult");
		var veteran = game.GetExperienceLevelAfter(game.defaultExperienceLevel);
		var elite = game.GetExperienceLevelAfter(veteran);
		Assert.NotNull(elite);
		for (int i = 0; i < 2; i++)
			game.SpawnUnit(ai, gun, field).experienceLevel = elite;
		var spare = game.SpawnUnit(ai, gun, field);
		spare.experienceLevel = veteran;
		ai.gold = -ai.CalculateGoldPerTurn();
		Assert.Null(DomesticAI.SurplusSiegeGun(ai, game));
		ai.gold = 0;
		Assert.Same(spare, DomesticAI.SurplusSiegeGun(ai, game));
		spare.experienceLevel = elite;
		Assert.Null(DomesticAI.SurplusSiegeGun(ai, game));
		spare.experienceLevel = veteran;
		var regular = game.SpawnUnit(ai, gun, field);
		Assert.Same(regular, DomesticAI.SurplusSiegeGun(ai, game));
	}

	private (Tile island, MapUnit regular) StrandedForce() {
		var island = PayrollCrisis();
		var guard = game.unitPrototypes.Single(u => u.name == "Spearman");
		game.SpawnUnit(ai, guard, island);
		game.SpawnUnit(ai, guard, island);
		var regular = game.SpawnUnit(ai, game.unitPrototypes.Single(u => u.name == "Warrior"), island);
		ai.tileKnowledge.AddTileToKnown(island, recomputeActiveTiles: true);
		return (island, regular);
	}

	[Fact]
	public async System.Threading.Tasks.Task StrandedRegularSavesUpkeepWithoutTouchingTheLastTwoGuards() {
		var (island, regular) = StrandedForce();
		int before = ai.CalculateGoldPerTurn();
		Assert.Same(regular, DomesticAI.SurplusDetachment(ai, game, []));
		game.observerMode = true;
		await game.DisbandUnit(regular);
		Assert.Equal(before + ai.government.unitCost, ai.CalculateGoldPerTurn());
		Assert.Equal(2, island.unitsOnTile.Count);
		Assert.Null(DomesticAI.SurplusDetachment(ai, game, []));
	}

	[Fact]
	public void KeepOverseasForceWhileSolventOrAbleToEvacuate() {
		var (island, regular) = StrandedForce();
		ai.gold = -5 * ai.CalculateGoldPerTurn();
		Assert.Null(DomesticAI.SurplusDetachment(ai, game, []));
		ai.gold = 0;
		ai.isHuman = true;
		Assert.Null(DomesticAI.SurplusDetachment(ai, game, []));
		ai.isHuman = false;
		ai.corruptionDifficultyIndex = 0;
		Assert.Null(DomesticAI.SurplusDetachment(ai, game, []));
		ai.corruptionDifficultyIndex = 2;
		Assert.Same(regular, DomesticAI.SurplusDetachment(ai, game, []));
		island.continent = capital.location.continent;
		Assert.Null(DomesticAI.SurplusDetachment(ai, game, []));
		island.continent++;
		capital.itemBeingProduced = game.unitPrototypes.First(NavalWarAI.Transport);
		Assert.Null(DomesticAI.SurplusDetachment(ai, game, []));
	}

	[Fact]
	public void KeepVeteransAssignedUnitsAndTroopsInContact() {
		var (island, regular) = StrandedForce();
		foreach (var guard in island.unitsOnTile.Where(u => u != regular))
			guard.experienceLevel = new ExperienceLevel("Vet", "Veteran", 6, 0, 0);
		Assert.Same(regular, DomesticAI.SurplusDetachment(ai, game, []));
		Assert.Null(DomesticAI.SurplusDetachment(ai, game, [regular]));
		regular.hasAttackedThisTurn = true;
		Assert.Null(DomesticAI.SurplusDetachment(ai, game, []));
		regular.hasAttackedThisTurn = false;
		var neighbor = island.neighbors.Values.First(t => Tile.IsTileValid(t) && ai.tileKnowledge.isActiveTile(t));
		game.SpawnUnit(game.players.Single(p => p.isHuman), regular.unitType, neighbor);
		Assert.Null(DomesticAI.SurplusDetachment(ai, game, []));
	}

	[Fact]
	public void PeaceDividendProtectsPoliceVeteransAndTheLastTwoDefenders() {
		ai.gold = 0;
		ai.scienceRate = ai.luxuryRate = 0;
		ai.taxRate = 10;
		ai.government.allUnitsFree = false;
		ai.government.freeUnitsPerTown = 0;
		ai.government.unitCost = 8;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		game.gameDifficulty.AdditionalFreeUnitSupport = 0;
		var warrior = game.unitPrototypes.Single(u => u.name == "Warrior");
		var guard = game.unitPrototypes.Single(u => u.name == "Spearman");
		capital.AddUnit(warrior, game);
		var old = ai.units.Last();
		capital.AddUnit(guard, game);
		Assert.Null(DomesticAI.SurplusGarrison(ai, game));
		capital.AddUnit(guard, game);
		ai.government.militaryPoliceLimit = 3;
		Assert.Null(DomesticAI.SurplusGarrison(ai, game));
		ai.government.militaryPoliceLimit = 2;
		Assert.Same(old, DomesticAI.SurplusGarrison(ai, game));
		old.experienceLevel = new ExperienceLevel("Vet", "Veteran", 6, 0, 0);
		Assert.Null(DomesticAI.SurplusGarrison(ai, game));
		old.experienceLevel = game.defaultExperienceLevel;
		StartWar();
		Assert.Null(DomesticAI.SurplusGarrison(ai, game));
	}

	[Fact]
	public void AiReservesOneTurnOfPaidSupportForItsStandingArmy() {
		ai.gold = 13;
		ai.government.allUnitsFree = false;
		ai.government.freeUnitsPerTown = 0;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		game.gameDifficulty.AdditionalFreeUnitSupport = ai.units.Count;
		ai.government.unitCost = 2;
		Assert.Equal(13, DomesticAI.SpendableGold(ai, game));
		capital.AddUnit(game.unitPrototypes.Single(u => u.name == "Warrior"), game);
		Assert.Equal(11, DomesticAI.SpendableGold(ai, game));
		Assert.Equal(13, ai.gold);
		ai.gold = 1;
		Assert.Equal(0, DomesticAI.SpendableGold(ai, game));
		ai.isHuman = true;
		Assert.Equal(1, DomesticAI.SpendableGold(ai, game));
	}

	[Fact]
	public void WartimeAnarchyProtectsTheFirstPaidArmyAfterAdoption() {
		PayrollCrisis();
		var next = ai.government;
		var transition = game.governments.Single(g => g.transitionType);
		game.governments.RemoveAll(g => g != next && g != transition);
		capital.AddUnit(game.unitPrototypes.Single(u => u.name == "Warrior"), game);
		int bill = ai.TotalUnitsAllowedUnitsAndSupportCostRaw().Item3;
		Assert.True(bill > 0);
		ai.government = transition;
		ai.gold = bill * 3;
		ai.inAnarchyUntilTurn = game.turn + 1;
		var enemy = game.players.Single(p => p.isHuman);
		PlayerRelationship.DeclareWar(ai, enemy, false, game.turn, 0);
		Assert.Equal(ai.gold, DomesticAI.SpendableGold(ai, game));
		var field = capital.GetWorkableTiles().First();
		game.SpawnUnit(enemy, game.unitPrototypes.Single(u => u.name == "Warrior"), field);
		ai.tileKnowledge.activeTiles.Add(field);
		Assert.Equal(bill * 2, DomesticAI.SpendableGold(ai, game));
		game.turn += Trade.DealDuration(game);
		ai.inAnarchyUntilTurn = game.turn;
		Assert.Equal(bill, DomesticAI.SpendableGold(ai, game));
		Assert.Same(transition, ai.government);
		next.allUnitsFree = true;
		Assert.Equal(ai.gold, DomesticAI.SpendableGold(ai, game));
	}

	[Fact]
	public void RevolutionFundCoversRemainingPaymentsAndReleasesSurplus() {
		ai.government = game.governments.Single(g => g.transitionType);
		ai.government.requiresMaintenance = true; // Custom transition with ongoing upkeep.
		ai.inAnarchyUntilTurn = game.turn + 7;
		capital.AddBuilding(new Building(new SaveBuilding { name = "Upkeep", maintenanceCost = 40 }, game));
		ai.gold = 335;
		Assert.Equal(55, DomesticAI.SpendableGold(ai, game));
		Assert.Equal(335, ai.gold);
		game.turn++;
		Assert.Equal(95, DomesticAI.SpendableGold(ai, game));
		ai.gold = 100;
		Assert.Equal(0, DomesticAI.SpendableGold(ai, game));
		ai.isHuman = true;
		Assert.Equal(100, DomesticAI.SpendableGold(ai, game));
		ai.isHuman = false;
		game.turn = ai.inAnarchyUntilTurn;
		Assert.Equal(100, DomesticAI.SpendableGold(ai, game));
	}

	[Theory]
	[InlineData(500, "Monarchy")]
	[InlineData(0, "Despotism")]
	public void AnExpensiveArmyCanOutweighTradeBonuses(int gold, string expected) {
		UnlockGovernments();
		game.gameDifficulty = game.difficulties[2];
		var warrior = game.unitPrototypes.Single(u => u.name == "Warrior");
		for (int i = 0; i < 10; ++i)
			capital.AddUnit(warrior, game);
		ai.government = game.governments.Single(g => g.transitionType);
		ai.gold = gold;
		DomesticAI.FinishRevolution(ai, game);
		Assert.Equal(expected, ai.government.name);
	}

	[Fact]
	public void ScientificCivilizationsPrioritizeResearchBuildings() {
		var unlock = Advance(501, 10);
		var cheap = Advance(502, 4);
		game.Buildings.First(b => b.researchBonus > 0).requiredTech = unlock;
		cheap.RequiredForEraAdvancement = true;
		Assert.Same(cheap, DomesticAI.ChooseResearch(ai, game, [cheap, unlock]));
		ai.civilization.traits.Add(Civilization.Trait.Scientific);
		Assert.Same(unlock, DomesticAI.ChooseResearch(ai, game, [cheap, unlock]));
	}

	[Fact]
	public void EmptyTreasuryCanFundScienceAtBreakEvenAndCoversMaintenanceFirst() {
		ai.gold = 0;
		ai.SetCurrentlyResearchedTech(game.techs.First().id);
		DomesticAI.SetResearchBudget(ai, game, 0);
		Assert.True(ai.AggregateFlows().beakers > 0);
		capital.AddBuilding(game.Buildings.Single(b => b.name == "Temple"));
		DomesticAI.SetResearchBudget(ai, game, 0);
		Assert.True(ai.CalculateGoldPerTurn() >= 0);
		Assert.True(ai.taxRate > 0);
		Assert.Equal(10, ai.scienceRate + ai.luxuryRate + ai.taxRate);
	}

	[Fact]
	public void ScienceSpendingDropsIfItCannotFinishTheAdvanceAnyEarlier() {
		var tech = game.techs.First();
		ai.SetCurrentlyResearchedTech(tech.id);
		ai.turnsResearched = ai.rules.MinimumResearchTime - 1;
		ai.beakers = game.TechCostFor(tech, ai) - 1;
		ai.scienceRate = 10;
		ai.taxRate = 0;
		int before = ai.CalculateGoldPerTurn();
		DomesticAI.SetResearchBudget(ai, game, 0);
		Assert.Equal(1, ai.EstimateTurnsToResearch(game, tech));
		Assert.True(ai.CalculateGoldPerTurn() > before);
	}

	[Fact]
	public void NoResearchLeavesTheRemainingCommerceForTaxes() {
		ai.luxuryRate = 2;
		DomesticAI.SetResearchBudget(ai, game, 0);
		Assert.Equal(0, ai.scienceRate);
		Assert.Equal(8, ai.taxRate);
		Assert.Equal(2, ai.luxuryRate);
	}
}
