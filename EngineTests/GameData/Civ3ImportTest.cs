using System;
using System.Runtime.InteropServices;
using System.Linq;
using EngineTests.Utils;
using QueryCiv3.Biq;
using C7GameData;
using C7GameData.Save;
using Xunit;
using static C7GameData.Tile.TileOverlays;

namespace EngineTests.GameData;

public class Civ3ImportTest {
	[Theory]
	[InlineData(1, "fortified", MapUnit.AutomationMode.None)]
	[InlineData(3, "", MapUnit.AutomationMode.None)]
	[InlineData(5, "", MapUnit.AutomationMode.None)]
	[InlineData(9, "", MapUnit.AutomationMode.None)]
	[InlineData(15, "airSuperiority", MapUnit.AutomationMode.None)]
	[InlineData(16, "", MapUnit.AutomationMode.GoTo)]
	[InlineData(17, "", MapUnit.AutomationMode.RoadTo)]
	[InlineData(18, "", MapUnit.AutomationMode.RailroadTo)]
	[InlineData(24, "", MapUnit.AutomationMode.PollutionCleanup)]
	[InlineData(26, "", MapUnit.AutomationMode.Explore)]
	[InlineData(27, "", MapUnit.AutomationMode.None)]
	public void OrdersAreValuesAndAutomationIsASeparateByte(byte order, string action, MapUnit.AutomationMode mode) {
		var unit = new QueryCiv3.Sav.UNIT { WorkerJob = -1, LoadedOnUnitId = -1, GoToX = 6, GoToY = 4 };
		var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref unit, 1));
		bytes[76] = order;
		Assert.False(unit.IsAutomated);
		var save = new SaveUnit();
		ImportCiv3.ImportUnitOrder(save, unit);
		Assert.Equal(action, save.action);
		Assert.Equal(mode, save.automation);
		Assert.Equal(order is 16 or 17 or 18, save.automationTarget != null);
	}

	[Fact]
	public void AnImportedPatrolOnlyInterceptsWithMovementLeft() {
		var unit = new QueryCiv3.Sav.UNIT { Order = QueryCiv3.Sav.UnitOrder.Intercept };
		var fighter = new PRTO { Movement = 1 };
		var save = new SaveUnit();
		foreach (int spent in new[] { 0, 3, 2 }) {
			ImportCiv3.ImportMovement(save, fighter, spent, 3);
			ImportCiv3.ImportUnitOrder(save, unit);
			Assert.Equal("airSuperiority", save.action);
			Assert.Equal(spent == 3, save.hasInterceptedThisTurn);
		}
	}

	[Fact]
	public void AutomationAndSentryUseSeparateFields() {
		var unit = new QueryCiv3.Sav.UNIT { WorkerJob = -1, LoadedOnUnitId = -1 };
		var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref unit, 1));
		bytes[80] = 1;
		Assert.True(unit.IsAutomated);
		var automated = new SaveUnit();
		ImportCiv3.ImportUnitOrder(automated, unit);
		Assert.Equal(MapUnit.AutomationMode.Worker, automated.automation);
		bytes[80] = 0;
		bytes[48] = 0x80;
		var sentry = new SaveUnit();
		ImportCiv3.ImportUnitOrder(sentry, unit);
		Assert.Equal("sentry", sentry.action);
		bytes[49] = 1;
		ImportCiv3.ImportUnitOrder(sentry, unit);
		Assert.Equal("sentryEnemyOnly", sentry.action);
		Assert.False(sentry.isAutomated);
	}

	[Theory]
	[InlineData(0, 20, 0, 0, 0)]
	[InlineData(20, 20, 0, 20, 13)]
	[InlineData(5, 20, 0, 5, 0)]
	[InlineData(45, 10, 35, 10, 38)]
	public void SavTreatiesKeepAbsoluteExpiry(int end, int standard, int start, int duration, int remainingOnTurnSeven) {
		var term = ImportCiv3.SavDealTerm(end, standard);
		Assert.Equal((start, duration), term);
		var deal = new MultiTurnDeal(DealType.DiplomaticAgreement, DealSubType.Peace, DealDetails.Exchange,
			dealDuration: term.duration, turnStartDeal: term.start);
		Assert.Equal(end, deal.turnEndDeal);
		Assert.Equal(remainingOnTurnSeven, deal.TurnsRemaining(7));
	}

	internal static QueryCiv3.BiqData Scenario() {
		byte[] header = new byte[736];
		"BICQ"u8.CopyTo(header);
		return new QueryCiv3.BiqData(header) {
			Lead = [new LEAD { Civ = 28 }, new LEAD { Civ = 27 }, new LEAD { Civ = 5 }, new LEAD { Civ = 29 }]
		};
	}

	[Fact]
	public void PlayerSlotsResolveBeforePlacingCitiesUnitsAndKings() {
		var scenario = Scenario();
		scenario.City = [new CITY { OwnerType = 3, Owner = 0 }, new CITY { OwnerType = 2, Owner = 1 }];
		scenario.Unit = [new UNIT { OwnerType = 3, Owner = 2 }, new UNIT { OwnerType = 1, Owner = 53 }];
		scenario.Sloc = [new SLOC { OwnerType = 3, Owner = 3 }];
		ImportCiv3.ResolveScenarioOwners(scenario, 32);
		Assert.Equal((2, 28), (scenario.City[0].OwnerType, scenario.City[0].Owner));
		Assert.Equal(1, scenario.City[1].Owner);
		Assert.Equal((2, 5), (scenario.Unit[0].OwnerType, scenario.Unit[0].Owner));
		Assert.Equal((1, 53), (scenario.Unit[1].OwnerType, scenario.Unit[1].Owner));
		Assert.Equal((2, 29), (scenario.Sloc[0].OwnerType, scenario.Sloc[0].Owner));
	}

	[Theory]
	[InlineData(-1)]
	[InlineData(4)]
	[InlineData(0)]
	public void InvalidPlayerSlotCannotSilentlyGiveUnitsToAnotherCiv(int slot) {
		var scenario = Scenario();
		scenario.Lead[0].Civ = -2;
		scenario.Unit = [new UNIT { OwnerType = 3, Owner = slot }];
		Assert.Throws<System.IO.InvalidDataException>(() => ImportCiv3.ResolveScenarioOwners(scenario, 32));
	}

	[Theory]
	[InlineData(COLONY)]
	[InlineData(AIRFIELD)]
	[InlineData(RADAR_TOWER)]
	[InlineData(OUTPOST)]
	public void OwnedInstallationSurvivesConversionToMapTile(string key) {
		var player = new SavePlayer { id = new ID("player", 2) };
		var tile = new SaveTile { X = 2, Y = 4 };
		ImportCiv3.AddHolding(tile, new() { [(2, 4)] = (key, 1) }, false, false, [new SavePlayer(), player]);
		var mapTile = tile.ToTile([], [], [new TerrainImprovement(key, TerrainImprovement.Layer.Holdings)]);
		Assert.Equal(key, Assert.Single(mapTile.overlays.GetImprovements()).key);
		Assert.Equal(player.id, mapTile.HoldingsOwner());
	}

	[Fact]
	public void BarricadeSupersedesFortressOnTheSameTile() {
		var tile = new SaveTile();
		ImportCiv3.AddHolding(tile, new(), true, true, []);
		Assert.Equal(BARRICADE, Assert.Single(tile.overlays));
	}

	[Fact]
	public void CityQueuePreservesMixedOrdersAndUsesScenarioWealthIndex() {
		// The CITY record stores nine (index, type) pairs starting at byte 420.
		var city = new QueryCiv3.Sav.CITY { Constructing = 0, ConstructingType = 2, QueueSlotsUsed = 5 };
		var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref city, 1));
		int[] queue = [0, 1, 0, 2, 0, 2, 999, 1, 1, 1, 0, 1];
		MemoryMarshal.AsBytes(queue.AsSpan()).CopyTo(bytes[420..]);
		PRTO[] units = new PRTO[1];
		"Worker"u8.CopyTo(MemoryMarshal.AsBytes(units.AsSpan())[8..]);
		BLDG[] buildings = new BLDG[2];
		"Granary"u8.CopyTo(MemoryMarshal.AsBytes(buildings.AsSpan())[68..]);
		var wealth = MemoryMarshal.AsBytes(buildings.AsSpan(1));
		"Wealth"u8.CopyTo(wealth[68..]);
		"BLDG_Wealth"u8.CopyTo(wealth[100..]);

		SaveCity result = new() { shieldsStored = 7 };
		ImportCiv3.ImportProduction(result, city, units, buildings);
		Assert.Equal("Worker", result.producible);
		Assert.Equal(ProducibleType.UNIT, result.producibleType);
		Assert.Equal(7, result.shieldsStored);
		Assert.Equal(new ProductionOrder[] {
			new(ProducibleType.BUILDING, "Granary"),
			new(ProducibleType.UNIT, "Worker"),
			new(ProducibleType.UNIT, "Worker"),
			new(ProducibleType.INFLOW, "Wealth")
		}, result.productionQueue);
	}

	[Theory]
	[InlineData(-4000, 0)]
	[InlineData(-2710, 26)]
	[InlineData(-2745, null)]
	[InlineData(-2630, null)]
	public void FoundingDateMustMatchAnElapsedTurn(int year, int? expected) {
		var date = new QueryCiv3.Sav.DATE { Year = year };
		Assert.Equal(expected, ImportCiv3.FoundingTurn(date, new TimeOptions(), 27));
		Assert.Null(ImportCiv3.FoundingTurn(date, new TimeOptions { baseUnit = TimeUnit.Months }, 27));
	}
}

public class IpadSavImportTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;

	public IpadSavImportTest(SaveGameFixture fixture) => this.fixture = fixture;

	[Fact]
	public void LockedCoalitionsFollowRaceIdsAndSurviveIosCheckpoint() {
		var save = fixture.saveGame.Clone();
		var rules = Civ3ImportTest.Scenario();
		rules.GameCiv = [[5, 27, 28, 29, 11, 12]];
		rules.GameAlliance = [[1, 2, 2, 1, 3, 4]];
		rules.Game = [new GAME()];
		var wars = MemoryMarshal.Cast<byte, int>(MemoryMarshal.AsBytes(
			MemoryMarshal.CreateSpan(ref rules.Game[0].WarWithAlliance, 1)));
		// All six wars among four teams, recorded in one direction only.
		for (int i = 1; i <= 4; i++)
			for (int j = 1; j < i; j++) wars[i * 5 + j] = 1;

		var first = save.Players[1];
		var ally = save.Players[2];
		var trade = new MultiTurnDeal(DealType.Gold, DealSubType.GoldPerTurn, DealDetails.Outbound, 7);
		first.playerRelationships[ally.id.ToString()] = new PlayerRelationship {
			hasEmbassy = true, multiTurnDeals = [MultiTurnDeal.DEFAULT_PEACE, MultiTurnDeal.DEFAULT_MUTUAL_PROTECTION_PACT, trade]
		};
		ScenarioDiplomacy.Restore(save, rules, [0, 28, 27, 5, 29, 11, 12, 14, 15]);
		Assert.Equal(3, first.playerRelationships[ally.id.ToString()].multiTurnDeals.Count);
		Assert.Null(save.Players[7].alliance);
		Assert.Null(save.Players[0].alliance);
		var data = save.ToGameData(fixture.behaviors);
		var checkpoint = SaveGame.FromGameData(data);
		var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(checkpoint, IosSaveJson.Options);
		var restored = System.Text.Json.JsonSerializer.Deserialize<SaveGame>(bytes, IosSaveJson.Options).ToGameData(fixture.behaviors);
		var p = restored.players;
		Assert.True(restored.AreInLockedPeace(p[1], p[2]));
		Assert.True(restored.AreInLockedPeace(p[3], p[4]));
		Assert.False(restored.AreInLockedWar(p[1], p[7]));
		Assert.True(p[1].playerRelationships[p[2].id].hasEmbassy);
		Assert.Contains(p[1].playerRelationships[p[2].id].multiTurnDeals, d => d.goldPerTurn == 7);
		Assert.False(p[2].playerRelationships[p[1].id].hasEmbassy);
		Assert.False(p[2].playerRelationships[p[1].id].AtWar());
		int[] representatives = [1, 3, 5, 6];
		foreach (int i in representatives)
			foreach (int j in representatives.Where(j => j != i)) {
				Assert.True(restored.AreInLockedWar(p[i], p[j]));
				Assert.True(p[i].playerRelationships[p[j].id].AtWar());
			}
	}

	[Theory]
	[InlineData(0x00, false, false, 1)]
		[InlineData(0x02, false, false, 1)]
		[InlineData(0x66, true, true, 0)]
	[InlineData(0x04, true, false, 1)]
	[InlineData(0x20, false, true, 1)]
	[InlineData(0x24, true, true, 1)]
	[InlineData(0x40, false, false, 0)]
	[InlineData(0x64, true, true, 0)]
	[InlineData(0x80, false, false, 1)]
	public void UnitCombatHistorySurvivesResumeAndOnlyTurnFlagsReset(byte flags, bool attacked, bool produced, int shots) {
		var source = new QueryCiv3.Sav.UNIT();
		MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref source, 1))[48] = flags;
		var save = fixture.saveGame.Clone();
		var target = save.Units.First(u => u.owner == save.Players.First(p => p.human).id);
		ImportCiv3.ImportCombatHistory(target, source);
		var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(save, IosSaveJson.Options);
		var data = System.Text.Json.JsonSerializer.Deserialize<SaveGame>(bytes, IosSaveJson.Options).ToGameData(fixture.behaviors);
		var unit = data.players.Single(p => p.isHuman).units.Single(u => u.id == target.id);
		Assert.Equal(attacked, unit.hasAttackedThisTurn);
		Assert.Equal((flags & 2) != 0, unit.wonWithoutPromotion);
		Assert.Equal(!attacked || unit.unitType.blitz, unit.CanAttackThisTurn());
		Assert.Equal(shots, unit.defensiveBombardsRemaining);
		Assert.Equal(produced, unit.hasProducedLeader);
		unit.OnBeginTurn();
		Assert.False(unit.wonWithoutPromotion);
		Assert.True(unit.CanAttackThisTurn());
		Assert.Equal(1, unit.defensiveBombardsRemaining);
		Assert.Equal(produced, unit.hasProducedLeader);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ScientificLeaderOptionOverridesScenarioInBothDirections(bool enabled) {
		var game = new QueryCiv3.Sav.GAME();
		MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref game, 1))[18] = (byte)(enabled ? 7 : 3);
		var save = fixture.saveGame.Clone();
		save.Rules.AllowScientificLeaders = !enabled;
		ImportCiv3.ImportScienceOption(save.Rules, game);
		Assert.Equal(enabled, save.Clone().ToGameData(fixture.behaviors).rules.AllowScientificLeaders);
	}
}
