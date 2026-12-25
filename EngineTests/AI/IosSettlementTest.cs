using C7Engine;
using C7Engine.AI;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

public class IosSettlementTest : MapBase {
	private readonly Player player = new();

	private City Town(int continent = 1) {
		var tile = MakePlainsTile();
		tile.continent = continent;
		var city = new City(tile, player, "Home", ID.None(""));
		player.cities.Add(city);
		tile.cityAtTile = city;
		return city;
	}

	private MapUnit Settler(Tile tile) {
		var unit = MakeLandUnit();
		unit.unitType.actions.Add(UnitAction.BuildCity);
		unit.owner = player;
		unit.location = tile;
		player.units.Add(unit);
		tile.unitsOnTile.Add(unit);
		return unit;
	}

	[Fact]
	public void UnassignedSettlersNeedSitesButReservationsAreCountedOnlyOnce() {
		var first = Town();
		var second = Town();
		var settler = Settler(first.location);
		Assert.False(IosSettlement.HasCapacity(second, 1));
		Assert.True(IosSettlement.HasCapacity(second, 2));
		settler.currentAI = new SettlerAI(new() { destination = MakePlainsTile() });
		Assert.True(IosSettlement.HasCapacity(second, 1));
		Assert.False(IosSettlement.HasCapacity(second, 0));
		first.SetItemBeingProduced(settler.unitType);
		Assert.False(IosSettlement.HasCapacity(second, 200));
		Assert.True(IosSettlement.HasCapacity(first, 1));
	}

	[Fact]
	public void LandBacklogStaysLocalAndExcludesAnOverseasExpedition() {
		var home = Town();
		var island = Town(2);
		var unit = Settler(home.location);
		Assert.False(IosSettlement.HasCapacity(home, 200));
		Assert.True(IosSettlement.HasCapacity(island, 1));
		unit.loadedOnUnitId = ID.None("Boat");
		Assert.True(IosSettlement.HasCapacity(home, 1));
		unit.loadedOnUnitId = null;
		unit.settlementTarget = MakePlainsTile();
		Assert.True(IosSettlement.HasCapacity(home, 1));
	}

	[Fact]
	public void ReviewDoesNotChangeHumanProduction() {
		player.isHuman = true;
		var city = Town();
		var settler = Settler(city.location);
		city.SetItemBeingProduced(settler.unitType);
		IosSettlement.ReviewOrders(player);
		Assert.Same(settler.unitType, city.itemBeingProduced);
	}
}
