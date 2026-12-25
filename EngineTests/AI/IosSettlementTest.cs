using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using System.Threading.Tasks;
using Xunit;

namespace EngineTests.AI;

public class IosSettlementTest : MapBase {
	private readonly Player player = new() { civilization = new Civilization(), id = ID.FromString("Player-1") };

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

	[Fact]
	public void KnownSiteAcrossClosedBorderDoesNotJustifyRecruitment() {
		InitializeTestGameData();
		var city = Town();
		var type = MakeLandUnit().unitType;
		type.actions.Add(UnitAction.BuildCity);
		var border = AddNeighborsAndUpdateMap(city.location, MakePlainsTile(), TileDirection.EAST);
		var plain = AddNeighborsAndUpdateMap(border, MakePlainsTile(), TileDirection.EAST);
		var site = AddNeighborsAndUpdateMap(plain, MakePlainsTile(), TileDirection.EAST);
		ComputeAllNeighbors([city.location, border, plain, site]);
		player.tileKnowledge.knownTiles.UnionWith([city.location, border, plain, site]);
		Assert.True(IosSettlement.CanExpand(city, type, 1));
		border.owningCity = new City(MakePlainsTile(), MakePlayer(), "Border", ID.None(""));
		Assert.False(IosSettlement.CanExpand(city, type, 1));
		border.owningCity = null;
		player.tileKnowledge.knownTiles.Remove(site);
		Assert.False(IosSettlement.CanExpand(city, type, 1));
	}

	[Fact]
	public void RecoveryChecksExplorationBordersTerrainAndReservations() {
		InitializeTestGameData();
		InitilizeStartTile(MakePlainsTile(), new TileLocation(50, 50));
		startTile.overlayTerrainType.allowCities = false;
		var site = AddNeighborsAndUpdateMap(startTile, MakePlainsTile(), TileDirection.EAST);
		var unit = Settler(startTile);
		Assert.Null(IosSettlement.RecoveryStep(unit, true));
		player.tileKnowledge.knownTiles.Add(site);
		Assert.Same(site, IosSettlement.RecoveryStep(unit, true));
		site.owningCity = new City(MakePlainsTile(), MakePlayer(), "Rival", ID.None(""));
		Assert.Null(IosSettlement.RecoveryStep(unit, true));
		Assert.DoesNotContain(site, IosSettlement.Reachable(unit));
		site.owningCity = null;
		site.overlayTerrainType.impassable = true;
		Assert.Null(IosSettlement.RecoveryStep(unit, true));
		site.overlayTerrainType.impassable = false;
		Assert.Contains(site, IosSettlement.Reachable(unit));
		Settler(startTile).currentAI = new SettlerAI(new() { destination = site });
		Assert.Null(IosSettlement.RecoveryStep(unit, true));
	}

	[Fact]
	public void UnescortedSettlerAvoidsVisibleRaider() {
		InitilizeStartTile(MakePlainsTile(), new TileLocation(50, 50));
		var danger = AddNeighborsAndUpdateMap(startTile, MakePlainsTile(), TileDirection.NORTH);
		var unit = Settler(startTile);
		Assert.Same(startTile, IosSettlement.RecoveryStep(unit, true));
		var raider = MakeLandUnit();
		raider.owner.civilization = new Civilization { isBarbarian = true };
		raider.unitType.attack = 1;
		raider.location = danger;
		danger.unitsOnTile.Add(raider);
		player.tileKnowledge.activeTiles.Add(danger);
		Assert.Null(IosSettlement.RecoveryStep(unit, true));
	}

	[Fact]
	public async Task RecoveryLeavesEscortedAndReservedSettlersAlone() {
		var city = Town();
		var unit = Settler(city.location);
		unit.movementPoints.reset(1);
		var escort = MakeLandUnit();
		unit.currentAI = new SettlerAI(new() { destination = MakePlainsTile(), escort = escort });
		Assert.False(await IosSettlement.TryRecover(unit));
		Assert.Same(escort, ((SettlerAI)unit.currentAI).data.escort);
		unit.currentAI = null;
		unit.settlementTarget = MakePlainsTile();
		Assert.False(await IosSettlement.TryRecover(unit));
		Assert.NotNull(unit.settlementTarget);
		Assert.True(unit.movementPoints.canMove);
	}
}
