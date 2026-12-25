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

	[Theory]
	[InlineData(0, false, false)]
	[InlineData(4, true, false)]
	[InlineData(32, false, true)]
	[InlineData(36, true, true)]
	public void UnitHistorySurvivesResumeAndOnlyAttackResetsNextTurn(byte flags, bool attacked, bool produced) {
		var source = new QueryCiv3.Sav.UNIT();
		MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref source, 1))[48] = flags;
		var save = fixture.saveGame.Clone();
		var target = save.Units.First(u => u.owner == save.Players.First(p => p.human).id);
		ImportCiv3.ImportCombatHistory(target, source);
		var data = save.Clone().ToGameData(fixture.behaviors);
		var unit = data.players.Single(p => p.isHuman).units.Single(u => u.id == target.id);
		Assert.Equal(attacked, unit.hasAttackedThisTurn);
		Assert.Equal(!attacked || unit.unitType.blitz, unit.CanAttackThisTurn());
		Assert.Equal(produced, unit.hasProducedLeader);
		unit.OnBeginTurn();
		Assert.True(unit.CanAttackThisTurn());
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
