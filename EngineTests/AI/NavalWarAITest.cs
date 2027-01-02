using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7Engine.AI.StrategicAI;
using C7Engine.AI.UnitAI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

public class NavalWarAITest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player ai;
	private readonly Player enemy;
	private readonly Tile port, channel, beach, target;

	public NavalWarAITest(SaveGameFixture fixture) {
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.animationsEnabled = false;
		ai = game.players.First(p => !p.isHuman && !p.isBarbarians);
		enemy = game.players.Single(p => p.isHuman);

		// Two islands separated by five coast squares, with a single landing beach.
		channel = game.map.tiles.First(t => t.GetTilesWithinTileSquare(5).All(n => Tile.IsTileValid(n)
			&& !n.HasCity() && !n.unitsOnTile.Any() && !n.HasBarbarianCamp() && !n.HasGoodyHut()));
		var coast = game.map.tiles.First(t => t.IsCoast()).baseTerrainType;
		var plain = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && t.IsFlatLand()).baseTerrainType;
		foreach (Tile t in channel.GetTilesWithinTileSquare(5)) {
			t.baseTerrainType = t.overlayTerrainType = coast;
			t.continent = 100;
			t.isFreshWater = false;
		}
		Tile Island(int offset, int continent) {
			Tile t = game.map.tileAt(channel.XCoordinate + offset, channel.YCoordinate);
			t.baseTerrainType = t.overlayTerrainType = plain;
			t.continent = continent;
			return t;
		}
		port = Island(-6, 101);
		beach = Island(6, 102);
		target = Island(8, 102);
		CityInteractions.BuildCity(port, ai, "Port");
		CityInteractions.BuildCity(target, enemy, "Island");
		ai.EnsureRelationshipExists(enemy);
		ai.playerRelationships[enemy.id].multiTurnDeals.Clear();
		enemy.playerRelationships[ai.id].multiTurnDeals.Clear();
		for (int offset = -6; offset <= 8; offset += 2) {
			ai.tileKnowledge.AddTileToKnown(game.map.tileAt(channel.XCoordinate + offset, channel.YCoordinate), false);
		}
	}

	private readonly System.Random originalRng = C7GameData.GameData.rng;
	private sealed class AlwaysHit : System.Random {
		public override double NextDouble() => 0;
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
		EngineStorage.messagesToUI.Clear();
	}

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		var unit = game.SpawnUnit(owner, game.unitPrototypes.First(p => p.name == name), tile);
		unit.OnBeginTurn();
		owner.tileKnowledge.AddTileToKnown(tile, true);
		return unit;
	}

	private async Task Orders() {
		foreach (MapUnit unit in ai.units) {
			unit.OnBeginTurn();
		}
		var assigned = await LandWarAI.Execute(ai);
		await NavalWarAI.Execute(ai, assigned);
	}

	private void OpenIsland() {
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		CityInteractions.DestroyCity(target);
		target.baseTerrainType = target.overlayTerrainType = channel.baseTerrainType;
		target.continent = channel.continent;
		ai.tileKnowledge.knownTiles.RemoveWhere(t => t.IsLand() && t != port && t != beach);
		Spawn(ai, "Spearman", port);
	}

	[Fact]
	public async Task AfterPeaceASpareGalleyBringsTheLandingForceBackInSeveralTurns() {
		OpenIsland();
		var ship = Spawn(ai, "Galley", port);
		var guard = Spawn(ai, "Spearman", beach);
		var gun = Spawn(ai, "Catapult", beach);
		var extra = Spawn(ai, "Warrior", beach);
		await Orders();
		Assert.NotSame(port, ship.location);
		Assert.Same(beach, guard.location);
		await Orders();
		Assert.True(guard.IsLoadedIn(ship));
		Assert.Equal(0, ship.FreeCapacity());
		for (int turn = 0; turn < 8 && ai.units.Any(u => u.location == beach || u.IsLoadedIn(ship)); turn++)
			await Orders();
		foreach (var u in new[] { guard, gun, extra }) {
			Assert.Same(port, u.location);
			Assert.False(u.IsLoaded());
		}
	}

	[Fact]
	public async Task AHomeFrontWarAllowsPickupOnlyOutOfContact() {
		OpenIsland();
		ai.DeclareWarOn(enemy, game.turn);
		var ship = Spawn(ai, "Galley", port);
		var guard = Spawn(ai, "Spearman", beach);
		var hostile = Spawn(enemy, "Galley", target);
		ai.tileKnowledge.activeTiles.Add(target);
		// An armed galley can intercept the enemy without reserving troops.
		var assigned = new System.Collections.Generic.HashSet<MapUnit>();
		await NavalWarAI.Execute(ai, assigned);
		Assert.DoesNotContain(guard, assigned);
		Assert.Same(beach, guard.location);
		game.RemoveUnit(hostile);
		for (int turn = 0; turn < 5 && guard.location != port; turn++) {
			ship.OnBeginTurn();
			guard.OnBeginTurn();
			await NavalWarAI.Execute(ai, []);
		}
		Assert.Same(port, guard.location);
		Assert.False(guard.IsLoaded());
	}

	[Theory]
	[InlineData("escort")]
	[InlineData("assigned")]
	[InlineData("blocked")]
	[InlineData("local")]
	public async Task EvacuationHonorsOtherOrdersAndRequiresAnOpenRoute(string reason) {
		OpenIsland();
		var ship = Spawn(ai, "Galley", port);
		var unit = Spawn(ai, "Warrior", beach);
		if (reason == "escort") Spawn(ai, "Settler", beach);
		if (reason == "local") CityInteractions.BuildCity(beach, ai, "Colony");
		if (reason == "blocked") ai.tileKnowledge.knownTiles.RemoveWhere(t => t.IsWater() && t.XCoordinate == channel.XCoordinate);
		await NavalWarAI.Execute(ai, reason == "assigned" ? [unit] : []);
		Assert.Same(port, ship.location);
		Assert.Same(beach, unit.location);
		Assert.False(unit.IsLoaded());
	}

	[Fact]
	public void APassengerDoesNotScoreUntilItDisembarks() {
		port.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		var ship = Spawn(ai, "Galley", port);
		var passenger = Spawn(ai, "Warrior", port);
		passenger.BoardTransport(ship);
		Assert.True(passenger.IsLoaded());
		Assert.Null(VictoryPoints.Holder(port));
		Assert.False(VictoryLocationAI.ShouldHold(passenger, ai));
		passenger.UnboardTransport(ship);
		Assert.Same(ai, VictoryPoints.Holder(port));
	}

	[Theory]
	[InlineData(true, 4, true)]
	[InlineData(true, 3, false)]
	[InlineData(false, 4, false)]
	public async Task AFreeShipStagesForTheNextShipmentOnlyWithAnEscort(bool guarded, int elapsed, bool stages) {
		OpenIsland();
		var colony = CityInteractions.BuildCity(beach, ai, "Colony");
		game.victoryConditions.CaptureTheFlag = game.rules.CaptureAnyFlag = true;
		var producer = game.Buildings.First(b => b.name == "Granary");
		producer.unitProduced = game.unitPrototypes.First(u => u.name == "Worker");
		producer.unitProduced.flags.Add(SaveUnitPrototype.Flag.FlagUnit);
		producer.unitFrequency = 10;
		colony.AddBuilding(producer);
		for (int i = 0; i < elapsed; i++) WonderEffects.ProduceUnits(game, colony);
		if (guarded) Spawn(ai, "Warrior", beach);
		var ship = Spawn(ai, "Galley", port);
		await Orders();
		Assert.Equal(stages, ship.location != port);
		Assert.True(ship.IsEmpty());
	}

	[Fact]
	public async Task TreasureConvoyUsesSpareSeatsAndPaysForEachEscortOnce() {
		OpenIsland();
		CityInteractions.BuildCity(beach, ai, "Colony");
		game.victoryConditions.CaptureTheFlag = true;
		game.rules.FlagGold = 200;
		var ship = Spawn(ai, "Galley", beach);
		var escorts = Enumerable.Range(0, 2).Select(_ => Spawn(ai, "Warrior", beach)).ToList();
		foreach (var unit in escorts)
			unit.flagOrigin = new FlagOrigin("Treasure", ai.id, new TileLocation(beach));
		await Orders();
		Assert.All(escorts, u => Assert.True(u.IsLoadedIn(ship)));
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(game.luaBehaviorEngine);
		EngineStorage.InitializeGameDataForTests(loaded);
		var owner = loaded.GetPlayer(ai.id);
		int gold = owner.gold;
		for (int turn = 0; turn < 5; turn++) {
			TurnHandling.InitTurnData(owner);
			await NavalWarAI.Execute(owner, new());
		}
		Assert.All(escorts, u => Assert.Null(loaded.GetUnit(u.id).flagOrigin));
		Assert.Equal(gold + 400, owner.gold);
		Assert.Equal(2000, owner.victoryPoints);
	}

	[Fact]
	public void IsolatedIslandValuesFoodEvenWithoutATradePartner() {
		var city = port.cityAtTile;
		var harbor = game.Buildings.First(b => b.allowsWaterTrade && b.tileModifier != null);
		ai.knownTechs.Add(harbor.requiredTech.id);
		foreach (var tile in city.GetWorkableTiles())
			tile.Resource = Resource.NONE;
		Assert.Equal(0, NavalWarAI.HarborBonus(city, harbor, game));
		city.AddDefaultCitizen(game);
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Equal(0, NavalWarAI.HarborFoodBonus(city, harbor));
		city.AddDefaultCitizen(game);
		var fields = city.residents.Select(r => r.tileWorked).ToList();
		int before = city.FoodGrowthPerTurn();
		Assert.Equal(-1, before);
		city.SetStoredShields(ai.ShieldCost(harbor) - 1);
		Assert.Equal(1, city.TurnsToProduce(harbor));
		city.foodStored = 0;
		Assert.Equal(0, NavalWarAI.HarborFoodBonus(city, harbor));
		city.foodStored = 1;
		var modifier = harbor.tileModifier;
		harbor.tileModifier = null;
		float tradeOnly = ChooseProducible.Score(city, ai, harbor);
		harbor.tileModifier = modifier;
		Assert.True(ChooseProducible.Score(city, ai, harbor) > tradeOnly);
		Assert.Equal(fields, city.residents.Select(r => r.tileWorked));
		Assert.Equal(before, city.FoodGrowthPerTurn());
		city.AddBuilding(harbor);
		Assert.Equal(before + 3, city.FoodGrowthPerTurn());
	}

	[Theory]
	[InlineData(1, true)]
	[InlineData(0, false)]
	[InlineData(1, false, true)]
	[InlineData(1, false, false, true)]
	[InlineData(1, false, false, false, true)]
	[InlineData(1, false, false, false, false, true)]
	[InlineData(1, false, false, false, false, false, true)]
	[InlineData(1, true, false, false, false, false, false, 4)]
	[InlineData(1, false, false, false, false, false, false, 3, 11)]
	[InlineData(100, false)]
	public void HarborCanPreventTheSecondFailedHarvest(int stores, bool buy, bool forced = false,
			bool protectSavings = false, bool human = false, bool tradeOnly = false,
			bool military = false, int size = 3, int age = 1) {
		var city = port.cityAtTile;
		var harbor = game.Buildings.First(b => b.allowsWaterTrade && b.tileModifier != null);
		ai.knownTechs.Add(harbor.requiredTech.id);
		ai.government = game.governments.First(g => g.hurryingType == (forced
			? Government.HurryProductionType.ForcedLabor : Government.HurryProductionType.PaidLabor));
		ai.gold = 2000;
		ai.isHuman = human;
		foreach (var tile in city.GetWorkableTiles()) tile.Resource = Resource.NONE;
		city.lastConquestTurn = game.turn - age;
		while (city.residents.Count < size) city.AddDefaultCitizen(game);
		city.foodStored = stores;
		IProducible original = military ? game.unitPrototypes.First(u => u.name == "Galley") : harbor;
		city.SetItemBeingProduced(original);
		city.SetStoredShields(1);
		if (tradeOnly) harbor.tileModifier = null;
		Assert.Equal(2 - size, city.FoodGrowthPerTurn());
		int cost = (ai.ShieldCost(harbor) - 1) * game.rules.ShieldValueInGold;
		Assert.Equal(buy, NavalWarAI.ExpediteHarbor(city, game, protectSavings ? ai.gold : 0));
		Assert.Equal(buy ? 2000 - cost : 2000, ai.gold);
		Assert.Equal(buy ? ai.ShieldCost(harbor) : 1, city.shieldsStored);
		Assert.Equal(size, city.residents.Count);
		if (!buy) {
			Assert.Same(original, city.itemBeingProduced);
			return;
		}
		Assert.Same(harbor, city.itemBeingProduced);
		city.HandleCityGrowth(game);
		Assert.Equal(3, city.residents.Count);
		Assert.Equal(0, city.foodStored);
		city.HandleCityProduction(game);
		Assert.Equal(2, city.FoodGrowthPerTurn());
		city.HandleCityGrowth(game);
		Assert.Equal(3, city.residents.Count);
	}

	[Fact]
	public void EmergencyHarborProtectsOrdersAndHalfTheFreeTreasury() {
		var city = port.cityAtTile;
		var harbor = game.Buildings.First(b => b.allowsWaterTrade && b.tileModifier != null);
		ai.knownTechs.Add(harbor.requiredTech.id);
		ai.government = game.governments.First(g => g.hurryingType == Government.HurryProductionType.PaidLabor);
		city.lastConquestTurn = game.turn - 1;
		foreach (var tile in city.GetWorkableTiles()) tile.Resource = Resource.NONE;
		city.AddDefaultCitizen(game);
		city.AddDefaultCitizen(game);
		city.foodStored = 1;
		city.SetItemBeingProduced(harbor);
		city.SetStoredShields(1);
		ai.gold = 2000;
		var next = city.ListProductionOptions(game).OfType<UnitPrototype>().First();
		Assert.True(city.QueueProduction(game, next));
		Assert.False(NavalWarAI.ExpediteHarbor(city, game, 0));
		Assert.Same(next, Assert.Single(city.ProductionQueue));
		city.ClearProductionQueue();
		int cost = city.GetHurryProductionDetails().goldCost;
		var budget = ai.AggregateFlows();
		int reserved = budget.unitSupport + 10 * System.Math.Max(0, harbor.maintenanceCost - budget.Netflows());
		ai.gold = reserved + 2 * cost - 1;
		Assert.False(NavalWarAI.ExpediteHarbor(city, game, 0));
		Assert.Equal(1, city.shieldsStored);
		Assert.Equal(reserved + 2 * cost - 1, ai.gold);
		ai.gold++;
		Assert.True(NavalWarAI.ExpediteHarbor(city, game, 0));
		Assert.Equal(reserved + cost, ai.gold);
	}

	[Fact]
	public void OneConnectedPortCanSupplyTheEntireCoast() {
		OpenIsland();
		var colony = CityInteractions.BuildCity(beach, ai, "Colony");
		var harbor = game.Buildings.First(b => b.allowsWaterTrade);
		port.cityAtTile.AddBuilding(harbor);
		var nearby = beach.neighbors[TileDirection.NORTH];
		nearby.baseTerrainType = nearby.overlayTerrainType = beach.baseTerrainType;
		nearby.continent = beach.continent;
		var neighbor = CityInteractions.BuildCity(nearby, ai, "Neighbor");
		var road = game.Terraforms.First(t => t.ProvidesRoad());
		foreach (var tile in new[] { beach, nearby })
			if (!tile.IsRoaded()) road.OnComplete(ai, tile);
		ai.tileKnowledge.knownTiles.UnionWith(nearby.neighbors.Values);
		game.InvalidateCachedTradeNetwork();
		Assert.True(game.GetTradeNetwork().ConnectedToCity(colony, nearby));
		int Bonus() => NavalWarAI.HarborBonus(colony, harbor, game);
		Assert.True(Bonus() > 0);
		neighbor.SetItemBeingProduced(harbor);
		Assert.Equal(0, Bonus());
		neighbor.SetItemBeingProduced(game.unitPrototypes.First(p => p.name == "Warrior"));
		Assert.True(Bonus() > 0);
	}

	[Fact]
	public void ColonialHarborsRequireAChartedAndOpenSupplyLine() {
		OpenIsland();
		var colony = CityInteractions.BuildCity(beach, ai, "Colony");
		var harbor = game.Buildings.First(b => b.allowsWaterTrade);
		ai.knownTechs.Add(harbor.requiredTech.id);
		ai.tileKnowledge.knownTiles.RemoveWhere(t => t.YCoordinate != channel.YCoordinate);
		int Bonus() => NavalWarAI.HarborBonus(colony, harbor, game);
		port.cityAtTile.SetItemBeingProduced(harbor);
		int planned = Bonus();
		Assert.True(planned > 0);
		port.cityAtTile.AddBuilding(harbor);
		Assert.True(Bonus() > planned);
		ai.tileKnowledge.knownTiles.Remove(channel);
		Assert.Equal(0, Bonus());
		ai.tileKnowledge.knownTiles.Add(channel);
		Spawn(game.players.First(p => p.isBarbarians), "Galley", channel);
		ai.tileKnowledge.activeTiles.Add(channel);
		Assert.Equal(0, Bonus());
		ai.tileKnowledge.activeTiles.Remove(channel);
		Assert.True(Bonus() > 0);
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	public async Task LargeExpeditionOnlyTakesASpareWorker(int workers) {
		OpenIsland();
		Spawn(ai, "Warrior", port);
		var ship = Spawn(ai, "Galley", port);
		ship.unitType.capacity = 3;
		var settler = Spawn(ai, "Settler", port);
		var crew = Enumerable.Range(0, workers).Select(_ => Spawn(ai, "Worker", port)).ToList();
		await Orders();
		Assert.True(settler.IsLoadedIn(ship));
		Assert.Equal(workers - 1, crew.Count(w => w.IsLoadedIn(ship)));
		await Orders();
		Assert.Same(beach, settler.location);
		Assert.Equal(workers - 1, crew.Count(w => w.location == beach && !w.IsLoaded()));
		Assert.Single(crew, w => w.location == port);
	}

	[Fact]
	public async Task ExpeditionPassesAPoorBeachForNearbyLuxury() {
		OpenIsland();
		Spawn(ai, "Warrior", port);
		Spawn(ai, "Galley", port);
		var settler = Spawn(ai, "Settler", port);
		var near = channel.neighbors[TileDirection.NORTH];
		near.baseTerrainType = near.overlayTerrainType = beach.baseTerrainType;
		near.continent = 103;
		near.Resource = Resource.NONE;
		ai.tileKnowledge.knownTiles.Add(near);
		beach.Resource = game.Resources.First(r => r.Category == ResourceCategory.LUXURY && r.Prerequisite == null);
		ai.civilization.Adjustments.LuxuryResourceBonus = 150;
		var scores = SettlerLocationAI.OverseasSites(port, ai);
		Assert.True(scores[beach] > scores[near] * 1.25f);
		await Orders();
		Assert.Same(beach, settler.settlementTarget);
	}

	[Fact]
	public void InlandSettlerOnAnotherContinentDoesNotBlockAColonialFleet() {
		OpenIsland();
		var city = port.cityAtTile;
		var galley = game.unitPrototypes.First(p => p.name == "Galley");
		ai.knownTechs.Add(galley.requiredTech.id);
		city.AddDefaultCitizen(game);
		city.AddDefaultCitizen(game);
		var inland = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.HasCity()
			&& !t.unitsOnTile.Any() && t.DistanceTo(port) > 15);
		inland.continent = 103;
		var other = CityInteractions.BuildCity(inland, ai, "Inland");
		other.SetItemBeingProduced(game.unitPrototypes.First(p => p.isSettler));
		UnitPrototype Order() => NavalWarAI.ExpeditionOrder(city, city.ListProductionOptions(game).OfType<UnitPrototype>());
		Assert.Same(galley, Order());
		inland.continent = port.continent;
		Assert.Null(Order());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OverseasTreasureReachesGoalOnceAfterReload(bool reverse) {
		OpenIsland();
		CityInteractions.BuildCity(beach, ai, "Colony");
		game.victoryConditions.CaptureTheFlag = !reverse;
		game.victoryConditions.ReverseCaptureTheFlag = reverse;
		game.rules.CaptureAnyFlag = true;
		game.rules.FlagGold = 200;
		if (reverse)
			port.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		var carrier = Spawn(ai, "Warrior", beach);
		var treasure = Spawn(ai, "Worker", beach);
		treasure.unitType.flags.Add(SaveUnitPrototype.Flag.FlagUnit);
		ScenarioFlags.DoTurn(game);
		Assert.NotNull(carrier.flagOrigin);
		Assert.False(LandWarAI.CanMobilize(carrier));
		var ship = Spawn(ai, "Galley", beach);
		await Orders();
		Assert.True(carrier.IsLoadedIn(ship));
		Assert.True(ship.location.IsWater());
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(game.luaBehaviorEngine);
		EngineStorage.InitializeGameDataForTests(loaded);
		var owner = loaded.GetPlayer(ai.id);
		int gold = owner.gold;
		var escort = loaded.GetUnit(carrier.id);
		for (int turn = 0; turn < 4; turn++) {
			TurnHandling.InitTurnData(owner);
			await NavalWarAI.Execute(owner, new());
		}
		Assert.Equal(port.XCoordinate, escort.location.XCoordinate);
		Assert.False(escort.IsLoaded());
		Assert.Null(escort.flagOrigin);
		Assert.Equal(gold + 200, owner.gold);
		Assert.Equal(1000, owner.victoryPoints);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task RelicFollowsTheArmyToASecuredInlandSiteAcrossTheBay(bool secured) {
		PrepareCampaign();
		target.continent = beach.continent = port.continent;
		game.victoryConditions.ReverseCaptureTheFlag = true;
		game.victoryConditions.VictoryLocations = true;
		game.rules.FlagPoints = 10000;
		target.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		if (secured) CityInteractions.CaptureCity(ai, target.cityAtTile);
		var escort = Spawn(ai, "Warrior", port);
		escort.flagOrigin = new FlagOrigin("Relic", ai.id, new TileLocation(port));
		var ship = Spawn(ai, "Galley", port);
		int initial = ai.victoryPoints;
		for (int turn = 0; turn < 5 && escort.location != beach; turn++) {
			ai.tileKnowledge.knownTiles.RemoveWhere(t => t.YCoordinate != channel.YCoordinate);
			await Orders();
		}
		Assert.False(escort.IsLoaded());
		Assert.NotNull(escort.flagOrigin);
		Assert.Equal(initial, ai.victoryPoints);
		if (!secured) {
			Assert.Same(port, escort.location);
			Assert.Same(port, ship.location);
			return;
		}
		Assert.Same(beach, escort.location);
		escort.OnBeginTurn();
		C7GameData.UnitAI delivery = VictoryLocationAI.Deliver(escort, game);
		Assert.NotNull(delivery);
		await delivery.PlayTurn(ai, escort);
		Assert.Same(target, escort.location);
		Assert.Null(escort.flagOrigin);
		Assert.Equal(initial + 10000, ai.victoryPoints);
	}

	[Fact]
	public async Task RelicReturnsToSafetyIfTheDestinationFallsDuringTheCrossing() {
		OpenIsland();
		CityInteractions.BuildCity(beach, ai, "Colony");
		game.victoryConditions.ReverseCaptureTheFlag = true;
		port.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		var escort = Spawn(ai, "Warrior", beach);
		escort.flagOrigin = new FlagOrigin("Relic", ai.id, new TileLocation(beach));
		var ship = Spawn(ai, "Galley", beach);
		await Orders();
		Assert.True(escort.IsLoadedIn(ship));
		Assert.True(ship.location.IsWater());

		CityInteractions.CaptureCity(enemy, port.cityAtTile);
		int initial = ai.victoryPoints;
		for (int turn = 0; turn < 4 && escort.IsLoaded(); turn++) await Orders();
		Assert.Same(beach, escort.location);
		Assert.False(escort.IsLoaded());
		Assert.NotNull(escort.flagOrigin);
		Assert.Equal(initial, ai.victoryPoints);
	}

	[Fact]
	public async Task TreasureBypassesAnIsolatedDockAndFinishesOverland() {
		OpenIsland();
		CityInteractions.BuildCity(beach, ai, "Colony");
		var isolated = game.map.tileAt(channel.XCoordinate + 10, channel.YCoordinate);
		var goal = game.map.tileAt(port.XCoordinate - 2, port.YCoordinate);
		foreach (var tile in new[] { target, isolated, goal }) {
			tile.baseTerrainType = tile.overlayTerrainType = beach.baseTerrainType;
			tile.continent = tile == goal ? port.continent : beach.continent;
			ai.tileKnowledge.AddTileToKnown(tile, false);
		}
		CityInteractions.BuildCity(isolated, ai, "Other coast");
		game.victoryConditions.ReverseCaptureTheFlag = true;
		game.rules.FlagGold = 75;
		goal.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		var carrier = Spawn(ai, "Warrior", isolated);
		carrier.flagOrigin = new FlagOrigin("Treasure", ai.id, new TileLocation(isolated));
		var ship = Spawn(ai, "Galley", beach);
		ai.tileKnowledge.knownTiles.RemoveWhere(t => t.YCoordinate != channel.YCoordinate);
		int gold = ai.gold;
		for (int turn = 0; turn < 8 && carrier.location != port; turn++)
			await Orders();
		Assert.Same(port, ship.location);
		Assert.Same(port, carrier.location);
		Assert.False(carrier.IsLoaded());
		Assert.NotNull(carrier.flagOrigin);
		Assert.Equal(gold, ai.gold);
		carrier.OnBeginTurn();
		C7GameData.UnitAI plan = VictoryLocationAI.Deliver(carrier, game);
		Assert.NotNull(plan);
		await plan.PlayTurn(ai, carrier);
		Assert.Same(goal, carrier.location);
		Assert.Null(carrier.flagOrigin);
		Assert.Equal(gold + 75, ai.gold);
	}

	[Fact]
	public async Task TreasureWaitsForAChartedSeaLaneAndAnEmptyShip() {
		OpenIsland();
		CityInteractions.BuildCity(beach, ai, "Colony");
		game.victoryConditions.CaptureTheFlag = true;
		var carrier = Spawn(ai, "Warrior", beach);
		carrier.flagOrigin = new FlagOrigin("Treasure", ai.id, new TileLocation(beach));
		var ship = Spawn(ai, "Galley", port);
		ai.tileKnowledge.knownTiles.RemoveWhere(t => t.XCoordinate == channel.XCoordinate);
		await Orders();
		Assert.False(carrier.IsLoaded());
		Assert.Same(port, ship.location);
		ai.tileKnowledge.AddTileToKnown(channel, false);
		await Orders();
		Assert.NotSame(port, ship.location);
		await Orders();
		Assert.True(carrier.IsLoadedIn(ship));
	}

	[Fact]
	public async Task SettlesAnIslandWithAnEscortAfterReloadingAtSea() {
		OpenIsland();
		Spawn(ai, "Warrior", port);
		var ship = Spawn(ai, "Galley", port);
		var settler = Spawn(ai, "Settler", port);
		await Orders();
		Assert.True(ship.IsFull());
		Assert.Contains(port.unitsOnTile, u => u.owner == ai && !u.IsLoaded() && u.CanDefendOnLand());
		Assert.True(settler.IsLoadedIn(ship));
		Assert.Same(beach, settler.settlementTarget);
		Assert.Empty(SettlerLocationAI.OverseasSites(port, ai));
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(game.luaBehaviorEngine);
		EngineStorage.InitializeGameDataForTests(loaded);
		var owner = loaded.GetPlayer(ai.id);
		var colony = loaded.map.tileAt(beach.XCoordinate, beach.YCoordinate);
		var passenger = owner.units.Single(u => u.id == settler.id);
		Assert.Same(colony, passenger.settlementTarget);
		TurnHandling.InitTurnData(owner);
		await PlayerAI.DoUnitActions(owner);
		Assert.Same(colony, passenger.location);
		Assert.False(passenger.IsLoaded());
		Assert.Null(colony.cityAtTile);
		TurnHandling.InitTurnData(owner);
		await PlayerAI.DoUnitActions(owner);
		Assert.Same(owner, colony.cityAtTile?.owner);
		Assert.Contains(colony.unitsOnTile, u => u.owner == owner && u.CanDefendOnLand());
		Assert.DoesNotContain(passenger, owner.units);
	}

	[Fact]
	public async Task DistantShipReturnsForPickupWithoutGivingSettlerAnotherOrder() {
		OpenIsland();
		Spawn(ai, "Warrior", port);
		var ship = Spawn(ai, "Galley", channel);
		var settler = Spawn(ai, "Settler", port);
		ship.movementPoints.reset(1);
		await PlayerAI.DoUnitActions(ai);
		Assert.Same(port, settler.location);
		Assert.False(settler.IsLoaded());
		Assert.Null(settler.currentAI);
		Assert.True(ship.location.DistanceTo(port) < channel.DistanceTo(port));
		TurnHandling.InitTurnData(ai);
		await PlayerAI.DoUnitActions(ai);
		Assert.True(settler.IsLoadedIn(ship));
		Assert.Same(beach, settler.settlementTarget);
	}

	[Fact]
	public async Task CancelsSettlementWhenAnotherPlayerClaimsTheBeach() {
		OpenIsland();
		Spawn(ai, "Warrior", port);
		var ship = Spawn(ai, "Galley", port);
		var settler = Spawn(ai, "Settler", port);
		await Orders();
		Assert.True(settler.IsLoadedIn(ship));
		CityInteractions.BuildCity(beach, enemy, "Rival");
		await Orders();
		Assert.Same(port, settler.location);
		Assert.True(ship.IsEmpty());
		Assert.Null(settler.settlementTarget);
		Assert.True(ai.IsAtPeaceWith(enemy));
	}

	[Fact]
	public async Task ExpeditionRequiresSpareGuardAndChartedSafePassage() {
		OpenIsland();
		var ship = Spawn(ai, "Galley", port);
		var settler = Spawn(ai, "Settler", port);
		await Orders();
		Assert.True(ship.IsEmpty());
		Spawn(ai, "Warrior", port);
		ai.tileKnowledge.knownTiles.Remove(beach);
		await Orders();
		Assert.True(ship.IsEmpty());
		ai.tileKnowledge.knownTiles.Add(beach);
		channel.baseTerrainType = channel.overlayTerrainType = game.map.tiles.First(t => t.IsOcean()).baseTerrainType;
		await Orders();
		Assert.True(ship.IsEmpty());
		Assert.Same(port, settler.location);
	}

	[Fact]
	public void PortBuildsTransportAndEscortBeforeOverseasSettler() {
		OpenIsland();
		var city = port.cityAtTile;
		var galley = game.unitPrototypes.First(p => p.name == "Galley");
		ai.knownTechs.Add(galley.requiredTech.id);
		city.AddDefaultCitizen(game);
		city.AddDefaultCitizen(game);
		UnitPrototype Order() => NavalWarAI.ExpeditionOrder(city, city.ListProductionOptions(game).OfType<UnitPrototype>());
		Assert.Same(galley, Order());
		Spawn(ai, "Galley", channel);
		Assert.True(Order().defense > 0);
		Spawn(ai, "Warrior", port);
		var settler = Order();
		Assert.True(settler.isSettler);
		Assert.True(ChooseProducible.Score(city, ai, settler) > 0);
	}

	private void PrepareCampaign() {
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		game.turn = 150;
		ai.gold = 500;
		ai.civilization.aggression = 2;
		var rear = port.neighbors[TileDirection.WEST].neighbors[TileDirection.WEST];
		rear.baseTerrainType = rear.overlayTerrainType = port.baseTerrainType;
		rear.continent = port.continent;
		CityInteractions.BuildCity(rear, ai, "Rear");
		Spawn(ai, "Spearman", rear);
		Spawn(ai, "Spearman", port);
	}

	[Fact]
	public void PeaceTimeReconnaissanceCountsOnlyVisibleDefendersOfThePlannedTarget() {
		PrepareCampaign();
		Spawn(enemy, "Spearman", target);
		Spawn(enemy, "Spearman", target);
		ai.tileKnowledge.activeTiles.Remove(target);
		Assert.Equal((1, 6d), LandWarAI.AssessDefense(ai, target, null, enemy));
		ai.tileKnowledge.activeTiles.Add(target);
		var defense = LandWarAI.AssessDefense(ai, target, null, enemy);
		Assert.Equal(2, defense.count);
		Assert.True(defense.strength > 6);
		Assert.True(ai.IsAtPeaceWith(enemy));
	}

	[Fact]
	public async Task SeveralTransportsMustCarryEnoughDistinctTroopsForTheVisibleGarrison() {
		PrepareCampaign();
		for (int i = 0; i < 3; i++)
			Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var soldiers = Enumerable.Range(0, 4).Select(_ => Spawn(ai, "Swordsman", port)).ToList();
		var first = Spawn(ai, "Galley", port);
		var second = Spawn(ai, "Galley", channel);
		ai.campaign = new(enemy.id, target.cityAtTile.id, port.cityAtTile.id, game.turn - 5, true);
		ai.tileKnowledge.activeTiles.Add(target);
		CampaignAI.Review(ai, game);
		Assert.True(ai.IsAtPeaceWith(enemy));
		Assert.NotNull(ai.campaign);
		await CampaignAI.Muster(ai, new());
		Assert.Same(port, second.location);
		second.OnBeginTurn();
		ai.tileKnowledge.activeTiles.Add(target);
		soldiers[2].movementPoints.reset(0);
		soldiers[3].movementPoints.reset(0);
		CampaignAI.Review(ai, game);
		Assert.True(ai.IsAtPeaceWith(enemy));
		foreach (var soldier in soldiers) soldier.OnBeginTurn();
		CampaignAI.Review(ai, game);
		Assert.True(PlayerRelationship.AtWar(ai, enemy));
		await Orders();
		Assert.True(first.IsFull());
		Assert.True(second.IsFull());
		await Orders();
		Assert.All(soldiers, u => Assert.Same(beach, u.location));
		Assert.Contains(port.unitsOnTile, u => u.owner == ai && u.CanDefendOnLand());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task CrossesTheBayForAScoringCityOnlyWhenSeaLanesAreKnown(bool charted) {
		PrepareCampaign();
		// Both shores are on the same continent, with no charted land connection.
		target.continent = beach.continent = port.continent;
		game.victoryConditions.VictoryLocations = true;
		target.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		var soldier = Spawn(ai, "Swordsman", port);
		Spawn(ai, "Swordsman", port);
		var ship = Spawn(ai, "Galley", port);
		if (!charted) ai.tileKnowledge.knownTiles.RemoveWhere(t => t.IsWater());
		CampaignAI.Review(ai, game);
		if (!charted) {
			Assert.Null(ai.campaign);
			Assert.True(ai.IsAtPeaceWith(enemy));
			return;
		}
		Assert.True(ai.campaign.Overseas);
		game.turn += 5;
		CampaignAI.Review(ai, game);
		Assert.True(ai.campaign.Launched);
		await Orders();
		Assert.True(soldier.IsLoadedIn(ship));
		await Orders();
		Assert.Same(beach, soldier.location);
	}

	[Fact]
	public void ShipOnAnUnconnectedSeaCannotStageARelicExpedition() {
		PrepareCampaign();
		port.cityAtTile.SetItemBeingProduced(game.Buildings.First(b => b.IsGreatWonder()));
		var isolated = game.map.tiles.First(t => t.IsCoast() && t.DistanceTo(port) > 12 && !t.unitsOnTile.Any());
		var ship = Spawn(ai, "Galley", isolated);
		Assert.True(NavalWarAI.CanInvade(port.cityAtTile, target, ship.unitType));
		Assert.False(NavalWarAI.CanStageExpedition(port.cityAtTile, target, game, 30));
		Spawn(ai, "Galley", port);
		Assert.True(NavalWarAI.CanStageExpedition(port.cityAtTile, target, game, 30));
	}

	private MapUnit BeginCrusade() {
		PrepareCampaign();
		game.victoryConditions.ReverseCaptureTheFlag = true;
		game.victoryConditions.VictoryLocations = true;
		game.rules.FlagPoints = 10000;
		target.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		var carrier = Spawn(ai, "Warrior", port);
		carrier.flagOrigin = new FlagOrigin("Relic", ai.id, new TileLocation(port));
		ai.DeclareWarOn(enemy, game.turn);
		ai.campaign = new(enemy.id, target.cityAtTile.id, port.cityAtTile.id, game.turn, true, true);
		return carrier;
	}

	[Theory]
	[InlineData(1, false, false)]
	[InlineData(2, true, false)]
	[InlineData(2, false, true)]
	public void LandExpeditionNeedsALiveSiegeToRefusePeace(int troops, bool lostCity, bool refuse) {
		BeginCrusade();
		ai.campaign = ai.campaign with { Overseas = false, ObjectiveTurn = game.turn };
		game.turn += 18;
		for (int i = 0; i < troops; ++i) Spawn(ai, "Swordsman", beach);
		if (lostCity) ai.playerRelationships[enemy.id].citiesLostThisWar++;
		Assert.Equal(refuse, PeaceTalks.Price(ai, enemy, game) == null);
		game.turn += 10;
		Assert.NotNull(PeaceTalks.Price(ai, enemy, game));
	}

	[Fact]
	public void SiegeRequiresLiveTroopsAndDoesNotRenewTheDeadline() {
		BeginCrusade();
		game.turn += 18;
		ai.campaign = ai.campaign with { FirstLandingTurn = game.turn };
		var troops = Spawn(ai, "Swordsman", beach);
		Spawn(ai, "Swordsman", beach);
		game.turn += 3;
		CampaignAI.Review(ai, game);
		Assert.NotNull(ai.campaign);
		Assert.Null(PeaceTalks.Price(ai, enemy, game));
		game.RemoveUnit(troops);
		Assert.NotNull(PeaceTalks.Price(ai, enemy, game));
		game.turn += 17;
		CampaignAI.Review(ai, game);
		Assert.Null(ai.campaign);
	}

	[Theory]
	[InlineData(1, 2, 1, true)]
	[InlineData(2, 2, 1, false)]
	[InlineData(1, 1, 1, false)]
	[InlineData(1, 0, 3, true)]
	[InlineData(2, 0, 3, false)]
	public void SecondWaveExtensionRequiresSupportOrAnIndependentForce(int idle, int troops, int aboard, bool extend) {
		BeginCrusade();
		for (int i = 0; i < troops; i++) Spawn(ai, "Swordsman", beach);
		var ship = Spawn(ai, "Galleon", channel);
		for (int i = 0; i < aboard; i++) Spawn(ai, "Swordsman", channel).BoardTransport(ship);
		var plan = ai.campaign with { FirstLandingTurn = game.turn };
		game.turn += 20;
		ai.campaign = plan with { LastRelicConvoyMove = game.turn - idle };
		CampaignAI.Review(ai, game);
		Assert.Equal(extend, ai.campaign != null);
		if (!extend || troops == 0) return;
		Spawn(ai, "Catapult", beach);
		game.turn += 3;
		CampaignAI.Review(ai, game);
		Assert.NotNull(ai.campaign);
		Assert.Null(PeaceTalks.Price(ai, enemy, game));
		game.turn += 17;
		CampaignAI.Review(ai, game);
		Assert.Null(ai.campaign);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ReplaceLostLiftOnlyForAnUnprotectedBuild(bool wonder) {
		BeginCrusade();
		Spawn(ai, "Swordsman", port);
		Spawn(ai, "Swordsman", port);
		var ship = Spawn(ai, "Galley", port);
		ai.knownTechs.Add(ship.unitType.requiredTech.id);
		var city = port.cityAtTile;
		city.SetItemBeingProduced(wonder ? game.Buildings.First(b => b.IsGreatWonder()) : game.unitPrototypes.First(u => u.name == "Warrior"));
		var previous = city.itemBeingProduced;
		CampaignAI.Review(ai, game);
		Assert.Same(previous, city.itemBeingProduced);
		game.RemoveUnit(ship);
		CampaignAI.Review(ai, game);
		if (wonder) Assert.Same(previous, city.itemBeingProduced);
		else Assert.True(NavalWarAI.Transport(Assert.IsType<UnitPrototype>(city.itemBeingProduced)));
	}

	[Theory]
	[InlineData(5000, true)]
	[InlineData(0, false)]
	public void FirstRelicLiftOnlyUsesSpareGold(int treasury, bool hurry) {
		BeginCrusade();
		ai.gold = treasury;
		ai.government = game.governments.First(g => g.hurryingType == Government.HurryProductionType.PaidLabor);
		var hull = game.unitPrototypes.First(u => u.name == "Galley");
		ai.knownTechs.Add(hull.requiredTech.id);
		var city = port.cityAtTile;
		city.SetItemBeingProduced(hull);
		city.SetStoredShields(1);
		int population = city.residents.Count;
		Spawn(ai, "Swordsman", port);
		Spawn(ai, "Swordsman", port);
		CampaignAI.Review(ai, game);
		Assert.Equal(hurry, ai.gold < treasury);
		Assert.Equal(hurry, city.shieldsStored > 1);
		Assert.Equal(population, city.residents.Count);
	}

	[Theory]
	[InlineData(4, 3, true)]
	[InlineData(4, 2, false)]
	[InlineData(20, 3, false)]
	public async Task LastCrossingKeepsTheRelicAboardUntilTheArmySecuresTheGoal(int turnsLeft, int force, bool sails) {
		var carrier = BeginCrusade();
		game.turn = game.timeOptions.turnLimit - turnsLeft;
		target.cityAtTile.AddDefaultCitizen(game);
		var ship = Spawn(ai, "Galleon", port);
		// A five-tile crossing takes two turns even with a seafaring bonus.
		ship.unitType.movement += 3 - ship.MaxMovementPoints();
		Assert.Equal(4, ship.Capacity());
		for (int i = 0; i < force; i++) Spawn(ai, "Swordsman", port);
		await Orders();
		Assert.Equal(sails, carrier.IsLoadedIn(ship));
		if (!sails) {
			Assert.Same(port, carrier.location);
			return;
		}
		game.turn++;
		await Orders();
		Assert.True(carrier.IsLoadedIn(ship));
		Assert.NotNull(ai.campaign.FirstLandingTurn);
		Assert.Same(enemy, target.cityAtTile.owner);
		int deliveries = 0;
		game.scenarioTrace = (_, entry) => { if (entry.StartsWith("delivered/")) deliveries++; };
		int before = ai.victoryPoints;
		game.turn++;
		await Orders();
		Assert.Same(ai, target.cityAtTile.owner);
		Assert.Same(target, carrier.location);
		Assert.False(carrier.IsLoaded());
		ScenarioFlags.Visit(game, carrier);
		Assert.Equal(1, deliveries);
		Assert.True(ai.victoryPoints >= before + game.rules.FlagPoints);
		Assert.Null(carrier.flagOrigin);
		Assert.True(game.turn < game.timeOptions.turnLimit);
	}

	[Fact]
	public void PortOrdersOneBatteryForACoveredRelicCrossing() {
		BeginCrusade();
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		ai.campaign = new(enemy.id, target.cityAtTile.id, port.cityAtTile.id, game.turn, Overseas: true);
		var gun = game.unitPrototypes.Single(t => t.name == "Catapult");
		for (int i = 0; i < 4; i++) Spawn(ai, "Swordsman", port);
		Spawn(ai, "Galley", port);
		Assert.Equal(int.MinValue, ChooseProducible.Score(port.cityAtTile, ai, gun));
		Spawn(ai, "Galleon", port);
		Assert.True(ChooseProducible.Score(port.cityAtTile, ai, gun) > int.MinValue);
		Spawn(ai, "Catapult", port);
		Assert.Equal(int.MinValue, ChooseProducible.Score(port.cityAtTile, ai, gun));
	}

	[Theory]
	[InlineData(2, false)]
	[InlineData(3, true)]
	[InlineData(4, true)]
	public async Task SiegeBatteryRequiresAnEscortAndFiresAfterLanding(int troops, bool sails) {
		var carrier = BeginCrusade();
		var ship = Spawn(ai, "Galleon", port);
		ship.unitType.movement += 3 - ship.MaxMovementPoints();
		var gun = Spawn(ai, "Catapult", port);
		for (int i = 0; i < troops; i++) Spawn(ai, "Swordsman", port);
		for (int i = 0; i < 5; i++) Spawn(enemy, "Spearman", target);
		int landed = 0, batteries = 0;
		game.scenarioTrace = (_, e) => {
			if (e.StartsWith("landed/")) landed++;
			if (e.StartsWith("battery-landed/")) batteries++;
		};
		await Orders();
		Assert.Equal(sails, gun.IsLoadedIn(ship));
		Assert.False(carrier.IsLoaded());
		for (int i = 0; i < 5 && landed == 0; i++, game.turn++) await Orders();
		Assert.Equal(sails ? 3 : 2, landed);
		Assert.Equal(sails ? 1 : 0, batteries);
		Assert.Same(sails ? beach : port, gun.location);
		if (sails) {
			Assert.Contains(beach.unitsOnTile, u => u.owner == ai && u.CanDefendOnLand());
			await Orders();
			Assert.True(gun.hasAttackedThisTurn);
		}
	}

	[Fact]
	public async Task SecondLiftBreaksTheSiegeAndTheShipReturnsForTheRelic() {
		var carrier = BeginCrusade();
		target.cityAtTile.AddDefaultCitizen(game);
		Spawn(ai, "Galley", port);
		for (int i = 0; i < 4; i++) Spawn(ai, "Swordsman", port);
		for (int i = 0; i < 3; i++) Spawn(enemy, "Warrior", target);
		C7GameData.GameData.rng = new AlwaysHit();
		int? landing = null;
		int waves = 0;
		int? captured = null;
		game.scenarioTrace = (_, e) => { if (e.StartsWith("landed/")) waves++; };
		for (int turn = 0; turn < 18 && carrier.flagOrigin != null; turn++, game.turn++) {
			CampaignAI.Review(ai, game);
			await Orders();
			if (ai.campaign?.FirstLandingTurn != null) {
				landing ??= ai.campaign.FirstLandingTurn;
				Assert.Equal(landing, ai.campaign.FirstLandingTurn);
			}
			if (target.cityAtTile?.owner == ai) {
				captured ??= game.turn;
				if (!carrier.IsLoaded() && carrier.location == beach && carrier.movementPoints.canMove) {
					C7GameData.UnitAI delivery = VictoryLocationAI.Deliver(carrier, game);
					await delivery.PlayTurn(ai, carrier);
				}
			} else Assert.False(carrier.IsLoaded());
		}
		Assert.NotNull(landing);
		Assert.Equal(4, waves);
		Assert.True(captured > landing);
		Assert.Null(ai.campaign);
		Assert.Same(target, carrier.location);
		Assert.Null(carrier.flagOrigin);
		Assert.True(ai.victoryPoints >= game.rules.FlagPoints);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ReliefUsesADistantBeachOnlyWithAChartedLandApproach(bool charted) {
		BeginCrusade();
		ai.campaign = ai.campaign with { FirstLandingTurn = game.turn - 1 };
		var outer = channel.neighbors[TileDirection.EAST];
		var link = outer.neighbors[TileDirection.EAST];
		foreach (var tile in new[] { outer, link }) {
			tile.baseTerrainType = tile.overlayTerrainType = beach.baseTerrainType;
			tile.continent = beach.continent;
		}
		var ship = Spawn(ai, "Galleon", channel);
		var gun = Spawn(ai, "Catapult", channel);
		for (int i = 0; i < 3; i++) Spawn(ai, "Swordsman", channel).BoardTransport(ship);
		gun.BoardTransport(ship);
		foreach (var unit in ai.units) unit.OnBeginTurn();
		ai.tileKnowledge.knownTiles.Clear();
		ai.tileKnowledge.knownTiles.UnionWith([channel, outer, beach, target]);
		if (charted) ai.tileKnowledge.knownTiles.Add(link);
		ai.tileKnowledge.activeTiles.Clear();
		ai.tileKnowledge.activeTiles.UnionWith(ai.tileKnowledge.knownTiles);
		await NavalWarAI.Execute(ai, new());
		Assert.Equal(!charted, gun.IsLoadedIn(ship));
		Assert.Same(charted ? outer : channel, gun.location);
		Assert.Equal(charted ? 3 : 0, outer.unitsOnTile.Count(u => u.CanDefendOnLand()));
		Assert.Equal(game.turn - 1, ai.campaign.FirstLandingTurn);
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(false, false)]
	[InlineData(false, true)]
	public async Task LoadedReliefWaitsOnceForNeutralTrafficThenRechecksTheApproach(bool clears, bool longMarch) {
		BeginCrusade();
		var neutral = game.players.First(p => p != ai && !p.isHuman && !p.isBarbarians && !p.defeated);
		ai.EnsureRelationshipExists(neutral);
		var ship = Spawn(ai, "Galleon", channel);
		var gun = Spawn(ai, "Catapult", channel);
		gun.BoardTransport(ship);
		for (int i = 0; i < 3; i++) Spawn(ai, "Swordsman", channel).BoardTransport(ship);
		var first = Spawn(neutral, "Galley", channel.neighbors[TileDirection.EAST]);
		var second = Spawn(neutral, "Galley", beach.neighbors[TileDirection.WEST]);
		var outer = channel.neighbors[TileDirection.SOUTH];
		ai.tileKnowledge.knownTiles.Clear();
		for (int x = -6; x <= 8; x += 2)
			ai.tileKnowledge.knownTiles.Add(game.map.tileAt(channel.XCoordinate + x, channel.YCoordinate));
		if (longMarch) {
			// The only free beach is five land steps from the city.
			for (int x = 0; x <= 6; x += 2) {
				var tile = game.map.tileAt(outer.XCoordinate + x, outer.YCoordinate);
				tile.continent = beach.continent;
				tile.baseTerrainType = tile.overlayTerrainType = beach.baseTerrainType;
				ai.tileKnowledge.knownTiles.Add(tile);
			}
		}
		ai.tileKnowledge.activeTiles.Clear();
		ai.tileKnowledge.activeTiles.UnionWith(ai.tileKnowledge.knownTiles);
		game.turn += 24;
		ai.campaign = ai.campaign with { FirstLandingTurn = game.turn - 21, LastRelicConvoyMove = game.turn - 1 };
		int waits = 0;
		game.scenarioTrace = (_, e) => { if (e.StartsWith("wait-channel/")) waits++; };
		async Task Sail() {
			foreach (var u in ai.units) u.OnBeginTurn();
			await NavalWarAI.Execute(ai, new());
		}
		await Sail();
		Assert.Equal(1, waits);
		Assert.Same(channel, ship.location);
		Assert.Equal(ship.id, ai.campaign.WaitingTransport);
		Assert.Equal(game.turn - 1, ai.campaign.LastRelicConvoyMove);
		Assert.True(gun.IsLoadedIn(ship));
		if (clears) {
			game.RemoveUnit(first);
			game.RemoveUnit(second);
		}
		game.turn++;
		CampaignAI.Review(ai, game);
		Assert.NotNull(ai.campaign);
		await Sail();
		Assert.Equal(1, waits);
		Assert.True(ai.IsAtPeaceWith(neutral));
		Assert.False(gun.IsLoaded());
		Assert.Same(clears ? beach : longMarch ? outer : port, gun.location);
		if (longMarch) {
			var column = Assert.IsType<ReliefColumn>(ai.campaign.Relief);
			Assert.Equal(5, column.Distance);
			Assert.Equal(3, column.Troops.Count);
			Assert.Null(ai.campaign.WaitingTransport);
			var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(SaveGame.FromGameData(game), IosSaveJson.Options);
			var saved = System.Text.Json.JsonSerializer.Deserialize<SaveGame>(bytes, IosSaveJson.Options);
			var restored = saved.Players.Single(p => p.id == ai.id).campaign.Relief;
			Assert.Equal(column.Troops, restored.Troops);
			Assert.Equal(gun.id, restored.Battery);
			Assert.Equal(game.turn, restored.LandingTurn);
			game.turn++;
			CampaignAI.Review(ai, game);
			Assert.NotNull(ai.campaign);
			// Other soldiers near the city cannot stand in for a stalled column.
			Spawn(ai, "Swordsman", beach);
			Spawn(ai, "Swordsman", beach);
			foreach (var id in column.Troops.Take(2)) {
				var unit = game.GetUnit(id);
				unit.OnBeginTurn();
				Assert.True(await unit.Move(TileDirection.EAST));
			}
			game.turn++;
			CampaignAI.Review(ai, game);
			Assert.NotNull(ai.campaign);
			game.turn++;
			CampaignAI.Review(ai, game);
			Assert.Null(ai.campaign);
		}
		if (!clears && !longMarch) {
			game.turn++;
			CampaignAI.Review(ai, game);
			Assert.Null(ai.campaign);
		}
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(true, true)]
	[InlineData(false, false)]
	public async Task BatteryFollowsItsLandingPartyAroundAnInletOnlyWithCover(bool covered, bool road) {
		BeginCrusade();
		// The only approach to the city starts with a step away from it.
		Tile Land(int x, int y) {
			var t = game.map.tileAt(channel.XCoordinate + x, channel.YCoordinate + y);
			t.continent = beach.continent;
			t.baseTerrainType = t.overlayTerrainType = beach.baseTerrainType;
			ai.tileKnowledge.knownTiles.Add(t);
			ai.tileKnowledge.activeTiles.Add(t);
			return t;
		}
		var start = Land(2, 0);
		var bend = Land(2, 2);
		var beyond = Land(3, 3);
		Land(5, 3);
		Land(6, 2);
		if (road) {
			var improvement = game.Terraforms.First(t => t.ProvidesRoad()).Improvement;
			start.overlays.Add(improvement);
			bend.overlays.Add(improvement);
		}
		var guard = Spawn(ai, "Swordsman", start);
		var other = Spawn(ai, "Swordsman", covered ? start : port);
		var gun = Spawn(ai, "Catapult", start);
		game.turn += 23;
		ai.campaign = ai.campaign with { FirstLandingTurn = game.turn - 21,
			Relief = new(game.turn - 1, start.DistanceTo(target), [guard.id, other.id], gun.id) };
		foreach (var u in ai.units) u.OnBeginTurn();
		await LandWarAI.Execute(ai);
		Assert.Same(!covered ? start : road ? beyond : bend, gun.location);
		if (!covered) {
			Assert.Null(ai.campaign.Relief.LastAdvance);
			return;
		}
		Assert.Same(gun.location, guard.location);
		Assert.Same(gun.location, other.location);
		Assert.True(bend.DistanceTo(target) > start.DistanceTo(target));
		Assert.True(CampaignAI.SupportingSiege(ai, ai.campaign, target, game.turn + 1));
		Assert.False(CampaignAI.SupportingSiege(ai, ai.campaign, target, game.turn + 2));
		var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(SaveGame.FromGameData(game), IosSaveJson.Options);
		var restored = System.Text.Json.JsonSerializer.Deserialize<SaveGame>(bytes, IosSaveJson.Options);
		Assert.Equal(game.turn, restored.Players.Single(p => p.id == ai.id).campaign.Relief.LastAdvance);
		var detached = ai.campaign with { Relief = ai.campaign.Relief with { Troops = [other.id] } };
		Assert.False(CampaignAI.SupportingSiege(ai, detached, target, game.turn + 1));
		Spawn(enemy, "Spearman", target);
		for (int i = 0; i < 6 && gun.location.DistanceTo(target) > gun.unitType.bombardRange; i++) {
			game.turn++;
			foreach (var u in ai.units) u.OnBeginTurn();
			await LandWarAI.Execute(ai);
			Assert.Same(gun.location, guard.location);
			Assert.Same(gun.location, other.location);
		}
		Assert.Equal(1, gun.location.DistanceTo(target));
		game.turn++;
		foreach (var u in ai.units) u.OnBeginTurn();
		await LandWarAI.Execute(ai);
		Assert.True(gun.hasAttackedThisTurn);
	}

	[Theory]
	[InlineData(3, true, true)]
	[InlineData(2, true, false)]
	[InlineData(3, false, false)]
	public async Task BlockadedExpeditionCanOnlyCrossDeepWaterToAVisibleSafeStop(int moves, bool visible, bool lands) {
		BeginCrusade();
		var ship = Spawn(ai, "Galley", channel);
		var troop = Spawn(ai, "Swordsman", channel);
		troop.BoardTransport(ship);
		troop.OnBeginTurn();
		ship.movementPoints.reset(moves);
		var blocker = Spawn(enemy, "Galley", channel.neighbors[TileDirection.EAST]);
		var first = channel.neighbors[TileDirection.NORTHEAST];
		var second = first.neighbors[TileDirection.EAST];
		var exit = beach.neighbors[TileDirection.WEST];
		var deep = game.map.tiles.First(t => t.IsOcean()).baseTerrainType;
		foreach (var tile in new[] { first, second }) {
			tile.baseTerrainType = tile.overlayTerrainType = deep;
			Assert.True(ship.RisksSinkingAt(tile));
		}
		ai.tileKnowledge.knownTiles.Clear();
		ai.tileKnowledge.knownTiles.UnionWith([channel, blocker.location, first, second, exit, beach, target]);
		ai.tileKnowledge.activeTiles.UnionWith(ai.tileKnowledge.knownTiles);
		if (!visible) ai.tileKnowledge.activeTiles.Remove(second);
		await NavalWarAI.Execute(ai, new());
		Assert.Same(lands ? exit : channel, ship.location);
		Assert.False(ship.RisksSinkingAt(ship.location));
		Assert.Equal(lands, troop.location == beach);
		Assert.Equal(lands, ai.campaign.FirstLandingTurn == game.turn);
		Assert.Equal(blocker.maxHitPoints, blocker.hitPointsRemaining);
		Assert.Contains(ai.campaign.Blockades, b => b.Tile == blocker.location.Id);
	}

	[Fact]
	public void MultipleBlockadeReportsSurviveAnIpadCheckpoint() {
		BeginCrusade();
		var ship = Spawn(ai, "Galleon", channel);
		ai.campaign = ai.campaign with { WaitingTransport = ship.id, Blockades = [
			new(channel.Id, game.turn - 1), new(channel.neighbors[TileDirection.EAST].Id, game.turn)] };
		var data = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(SaveGame.FromGameData(game), IosSaveJson.Options);
		var restored = System.Text.Json.JsonSerializer.Deserialize<SaveGame>(data, IosSaveJson.Options);
		var leader = restored.ToGameData(game.luaBehaviorEngine).GetPlayer(ai.id);
		Assert.Equal(ai.campaign.Blockades, leader.campaign.Blockades);
		Assert.Equal(ship.id, leader.campaign.WaitingTransport);
	}

	[Theory]
	[InlineData(1, false, true)]
	[InlineData(11, false, false)]
	[InlineData(1, true, false)]
	public async Task ConvoyRemembersTheBlockadeUntilTheLaneIsClearOrTheReportExpires(
			int age, bool observed, bool detour) {
		BeginCrusade();
		ai.campaign = ai.campaign with { Blockades = [new(channel.Id, game.turn - age)] };
		var ship = Spawn(ai, "Galley", channel.neighbors[TileDirection.WEST]);
		Spawn(ai, "Swordsman", ship.location).BoardTransport(ship);
		ship.movementPoints.reset(1);
		var bypass = channel.neighbors[TileDirection.NORTHWEST];
		ai.tileKnowledge.knownTiles.Clear();
		ai.tileKnowledge.knownTiles.UnionWith([ship.location, channel, bypass, channel.neighbors[TileDirection.NORTHEAST],
			channel.neighbors[TileDirection.EAST], beach.neighbors[TileDirection.WEST], beach, target]);
		if (observed) ai.tileKnowledge.activeTiles.Add(channel);
		else ai.tileKnowledge.activeTiles.Remove(channel);
		await NavalWarAI.Execute(ai, new());
		Assert.Same(detour ? bypass : channel, ship.location);
	}

	[Theory]
	[InlineData("Tank", 2, 5, 1)]
	[InlineData("Tank", 1, 5, 0)]
	[InlineData("Tank", 2, 0, 0)]
	[InlineData("Warrior", 2, 5, 0)]
	public async Task OutnumberedLandingKeepsAReserveAndOnlyTakesAFavorableOpening(
			string type, int size, int turnsAshore, int losses) {
		BeginCrusade();
		ai.campaign = ai.campaign with { FirstLandingTurn = game.turn };
		game.turn += turnsAshore;
		var troops = Enumerable.Range(0, size).Select(_ => Spawn(ai, type, beach)).ToList();
		foreach (var unit in troops) unit.movementPoints.reset(1);
		var defenders = Enumerable.Range(0, 3).Select(_ => Spawn(enemy, "Spearman", target)).ToList();
		ai.tileKnowledge.activeTiles.Add(target);
		C7GameData.GameData.rng = new AlwaysHit();
		await LandWarAI.Assault(ai, target, troops);
		Assert.Equal(3 - losses, defenders.Count(game.mapUnits.Contains));
		Assert.Same(enemy, target.cityAtTile.owner);
	}

	[Fact]
	public async Task MovingRelicConvoyDefersPeaceButAStalledOneDoesNot() {
		BeginCrusade();
		Spawn(ai, "Swordsman", port);
		Spawn(ai, "Swordsman", port);
		Spawn(ai, "Galley", port);
		game.turn += PeaceTalks.MinimumWarTurns(ai);
		Assert.NotNull(PeaceTalks.Price(ai, enemy, game));
		await Orders();
		Assert.Equal(game.turn, ai.campaign.LastRelicConvoyMove);
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(game.luaBehaviorEngine);
		EngineStorage.InitializeGameDataForTests(loaded);
		var leader = loaded.GetPlayer(ai.id);
		var defender = loaded.GetPlayer(enemy.id);
		loaded.turn++;
		Assert.Null(PeaceTalks.Price(leader, defender, loaded));
		loaded.turn++;
		Assert.NotNull(PeaceTalks.Price(leader, defender, loaded));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ExistingWarCanLaunchAnExpeditionOnlyWithEnoughTroops(bool ready) {
		PrepareCampaign();
		game.victoryConditions.VictoryLocations = true;
		target.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		Spawn(ai, "Swordsman", port);
		if (ready) Spawn(ai, "Swordsman", port);
		Spawn(ai, "Galley", port);
		enemy.DeclareWarOn(ai, game.turn);
		int start = ai.playerRelationships[enemy.id].warStartTurn;
		game.turn += 30;
		CampaignAI.Review(ai, game);
		Assert.Equal(start, ai.playerRelationships[enemy.id].warStartTurn);
		if (!ready) {
			Assert.Null(ai.campaign);
			return;
		}
		Assert.True(ai.campaign is { Overseas: true, Launched: true });
		Assert.Equal(target.cityAtTile.id, ai.campaign.Objective);
		Assert.Equal(game.turn, ai.campaign.ObjectiveTurn);
	}

	[Fact]
	public async Task OverseasCampaignWaitsForTransportAndCapturesTheSelectedCity() {
		PrepareCampaign();
		var infantry = Spawn(ai, "Swordsman", port);
		Spawn(ai, "Swordsman", port);
		var galley = game.unitPrototypes.First(p => p.name == "Galley");
		ai.knownTechs.Add(galley.requiredTech.id);
		CampaignAI.Review(ai, game);
		Assert.NotNull(ai.campaign);
		Assert.True(ai.campaign.Overseas);
		Assert.Equal(port.cityAtTile.id, ai.campaign.Muster);
		Assert.Equal(target.cityAtTile.id, ai.campaign.Objective);
		await CampaignAI.Muster(ai, new());
		Assert.Same(galley, port.cityAtTile.itemBeingProduced);
		game.turn += 4;
		CampaignAI.Review(ai, game);
		Assert.True(ai.IsAtPeaceWith(enemy));
		var vessel = Spawn(ai, "Galley", channel);
		await CampaignAI.Muster(ai, new());
		Assert.Same(port, vessel.location);
		vessel.OnBeginTurn();
		game.turn++;
		CampaignAI.Review(ai, game);
		Assert.True(PlayerRelationship.AtWar(ai, enemy));
		await Orders();
		Assert.True(infantry.IsLoadedIn(vessel));
		await Orders();
		Assert.Same(beach, infantry.location);
		await Orders();
		Assert.NotSame(enemy, target.cityAtTile?.owner);
		CampaignAI.Review(ai, game);
		Assert.Null(ai.campaign);
	}

	private City AddSecondObjective() {
		var next = target.neighbors[TileDirection.EAST];
		next.baseTerrainType = next.overlayTerrainType = target.baseTerrainType;
		next.continent = target.continent;
		ai.tileKnowledge.AddTilesToKnown(target.GetTilesWithinTileSquare(2).Where(Tile.IsTileValid), true);
		return CityInteractions.BuildCity(next, enemy, "Second");
	}

	[Fact]
	public async Task MultiCityInvasionRalliesASecondShipThenStagesTheNextWave() {
		PrepareCampaign();
		AddSecondObjective();
		for (int i = 0; i < 4; i++) Spawn(ai, "Swordsman", port);
		var first = Spawn(ai, "Galley", port);
		var second = Spawn(ai, "Galley", channel);
		ai.campaign = new(enemy.id, target.cityAtTile.id, port.cityAtTile.id, game.turn - 4, true);
		CampaignAI.Review(ai, game);
		Assert.True(ai.IsAtPeaceWith(enemy));
		await CampaignAI.Muster(ai, new());
		Assert.Same(port, second.location);
		second.OnBeginTurn();
		game.turn++;
		CampaignAI.Review(ai, game);
		Assert.True(ai.campaign.Launched);
		var rear = port.neighbors[TileDirection.WEST].neighbors[TileDirection.WEST];
		var road = port.neighbors[TileDirection.WEST];
		road.baseTerrainType = road.overlayTerrainType = port.baseTerrainType;
		road.continent = port.continent;
		var reserve = Spawn(ai, "Swordsman", rear);
		await Orders();
		Assert.True(first.IsFull());
		Assert.True(second.IsFull());
		Assert.Same(first.location, second.location);
		Assert.True(first.location.IsWater());
		Assert.True(reserve.location.DistanceTo(port) < rear.DistanceTo(port));
		Assert.Contains(rear.unitsOnTile, u => u.owner == ai && u.CanDefendOnLand());
	}

	[Fact]
	public void MissingReserveShipDoesNotBlockALargeCampaignIndefinitely() {
		PrepareCampaign();
		AddSecondObjective();
		for (int i = 0; i < 4; i++) Spawn(ai, "Swordsman", port);
		Spawn(ai, "Galley", port);
		ai.campaign = new(enemy.id, target.cityAtTile.id, port.cityAtTile.id, game.turn - 4, true);
		CampaignAI.Review(ai, game);
		Assert.True(ai.IsAtPeaceWith(enemy));
		game.turn += 4;
		CampaignAI.Review(ai, game);
		Assert.True(PlayerRelationship.AtWar(ai, enemy));
	}

	[Fact]
	public void EarlyPortOrdersOnlyOneSpareArmedGalley() {
		Spawn(ai, "Spearman", port);
		var galley = Spawn(ai, "Galley", port).unitType;
		ai.knownTechs.Add(galley.requiredTech.id);
		float first = ChooseProducible.Score(port.cityAtTile, ai, galley);
		Assert.True(first > int.MinValue);
		Spawn(ai, "Galley", channel);
		Assert.Equal(int.MinValue, ChooseProducible.Score(port.cityAtTile, ai, galley));
	}

	[Theory]
	[InlineData(true, false, false)]
	[InlineData(false, false, false)]
	[InlineData(true, true, false)]
	[InlineData(true, false, true)]
	public async Task OnlyShipSpareArtilleryToASecuredPort(bool secured, bool full, bool recaptured) {
		var next = AddSecondObjective();
		ai.campaign = new(enemy.id, target.cityAtTile.id, port.cityAtTile.id, game.turn, true, true);
		if (secured) {
			CityInteractions.CaptureCity(ai, target.cityAtTile);
			Spawn(ai, "Spearman", target);
			Spawn(enemy, "Pikeman", next.location);
			CampaignAI.Review(ai, game);
		}
		Spawn(ai, "Spearman", port);
		var soldier = Spawn(ai, "Swordsman", port);
		var ship = Spawn(ai, "Galley", port);
		var gun = Spawn(ai, "Catapult", port);
		if (full) Spawn(ai, "Swordsman", port);
		await Orders();
		Assert.True(soldier.IsLoadedIn(ship));
		if (!secured || full) {
			Assert.False(gun.IsLoaded());
			Assert.Same(port, gun.location);
			return;
		}
		Assert.True(gun.IsLoadedIn(ship));
		if (recaptured)
			CityInteractions.CaptureCity(enemy, target.cityAtTile);
		for (int i = 0; i < 4 && gun.IsLoaded(); i++) await Orders();
		Assert.False(gun.IsLoaded());
		Assert.Same(recaptured ? port : target, gun.location);
		Assert.Same(gun.location, soldier.location);
	}

	[Fact]
	public async Task CapturedPortReceivesReinforcementsAfterReloadAndReturnsTheEmptyShip() {
		var next = AddSecondObjective();
		ai.campaign = new(enemy.id, target.cityAtTile.id, port.cityAtTile.id, game.turn, true, true);
		CityInteractions.CaptureCity(ai, target.cityAtTile);
		Spawn(ai, "Spearman", target);
		Spawn(ai, "Spearman", port);
		var soldier = Spawn(ai, "Swordsman", port);
		var ship = Spawn(ai, "Galley", port);
		CampaignAI.Review(ai, game);
		Assert.Equal(next.id, ai.campaign.Objective);
		Assert.Equal(target.cityAtTile.id, ai.campaign.Beachhead);
		Assert.Equal(game.turn, ai.campaign.ObjectiveTurn);
		await Orders();
		Assert.True(ship.location.IsWater());
		Assert.True(soldier.IsLoadedIn(ship));

		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(game.luaBehaviorEngine);
		EngineStorage.InitializeGameDataForTests(loaded);
		var owner = loaded.GetPlayer(ai.id);
		Assert.Equal(ai.campaign, owner.campaign);
		var passenger = owner.units.Single(u => u.id == soldier.id);
		var ferry = owner.units.Single(u => u.id == ship.id);
		var docks = owner.cities.Single(c => c.id == ai.campaign.Beachhead).location;
		var home = owner.cities.Single(c => c.id == ai.campaign.Muster).location;
		for (int i = 0; i < 4 && passenger.IsLoaded(); i++) {
			TurnHandling.InitTurnData(owner);
			await PlayerAI.DoUnitActions(owner);
		}
		Assert.False(passenger.IsLoaded());
		Assert.Same(docks, passenger.location);
		Assert.Same(docks, ferry.location);
		Assert.True(ferry.IsEmpty());
		TurnHandling.InitTurnData(owner);
		await PlayerAI.DoUnitActions(owner);
		Assert.True(ferry.location.DistanceTo(home) < docks.DistanceTo(home));
		Assert.Contains(docks.unitsOnTile, u => u.owner == owner && u.CanDefendOnLand());
		Assert.DoesNotContain(loaded.GetPlayer(enemy.id).cities, c => c.id == next.id);
	}

	[Fact]
	public void OverseasAdvanceRequiresAKnownObjectiveAndAnActiveWar() {
		var next = AddSecondObjective();
		var plan = new CampaignPlan(enemy.id, target.cityAtTile.id, port.cityAtTile.id, game.turn, true, true);
		CityInteractions.CaptureCity(ai, target.cityAtTile);
		ai.tileKnowledge.knownTiles.Remove(next.location);
		ai.campaign = plan;
		CampaignAI.Review(ai, game);
		Assert.Null(ai.campaign);
		ai.tileKnowledge.AddTileToKnown(next.location, true);
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		ai.campaign = plan;
		CampaignAI.Review(ai, game);
		Assert.Null(ai.campaign);
	}

	[Fact]
	public async Task MobilizationRecallsAnEscortBeforeWarAndKeepsItAtThePort() {
		PrepareCampaign();
		Spawn(ai, "Galley", port);
		Spawn(ai, "Swordsman", port);
		Spawn(ai, "Swordsman", port);
		ai.campaign = new(enemy.id, target.cityAtTile.id, port.cityAtTile.id, game.turn, true);
		var frigate = game.unitPrototypes.First(p => p.name == "Frigate");
		float before = ChooseProducible.Score(port.cityAtTile, ai, frigate);
		var escort = Spawn(ai, "Frigate", channel);
		Assert.True(before > ChooseProducible.Score(port.cityAtTile, ai, frigate));
		var assigned = new System.Collections.Generic.HashSet<MapUnit>();
		await CampaignAI.Muster(ai, assigned);
		Assert.Same(port, escort.location);
		Assert.Contains(escort, assigned);
		Assert.True(ai.IsAtPeaceWith(enemy));
	}

	[Fact]
	public async Task AnIdleArmedGalleyEscortsTheConvoyForSeveralTurns() {
		Spawn(ai, "Spearman", port);
		Spawn(ai, "Swordsman", port);
		var loaded = Spawn(ai, "Galley", port);
		var escort = Spawn(ai, "Galley", port);
		for (int i = 0; i < 2; i++) {
			loaded.OnBeginTurn();
			escort.OnBeginTurn();
			loaded.movementPoints.reset(2);
			escort.movementPoints.reset(2);
			await NavalWarAI.Execute(ai, await LandWarAI.Execute(ai));
			Assert.False(loaded.IsEmpty());
			Assert.True(escort.IsEmpty());
			Assert.True(loaded.location.IsWater());
			Assert.Same(loaded.location, escort.location);
		}
		await Orders();
		Assert.True(loaded.IsEmpty());
	}

	[Fact]
	public void CarrierOrderNeedsAReadyWingAndAChartedSeaLane() {
		var city = port.cityAtTile;
		var hull = game.unitPrototypes.Single(u => u.name == "Carrier");
		ai.government.allUnitsFree = true;
		Spawn(ai, "Infantry", port);
		city.SetStoredShields(ai.ShieldCost(hull) - 1);
		Assert.False(ChooseProducible.WantsCarrier(ai, city, true));
		var bomber = Spawn(ai, "Bomber", port);
		bomber.unitType.operationalRange = 3;
		Assert.True(ChooseProducible.WantsCarrier(ai, city, true));
		Assert.True(ChooseProducible.Score(city, ai, hull) > ChooseProducible.Score(city, ai, bomber.unitType));
		ai.tileKnowledge.knownTiles.Remove(channel);
		Assert.True(ChooseProducible.Score(city, ai, hull) < -1000);
		ai.tileKnowledge.AddTileToKnown(channel, false);
		game.turn = game.timeOptions.turnLimit - 1;
		Assert.True(ChooseProducible.Score(city, ai, hull) < -1000);
	}

	[Fact]
	public void CarrierCanBeOrderedAlongsideAnotherCitysBomberButNotInsteadOfIt() {
		var bomber = game.unitPrototypes.Single(u => u.name == "Bomber");
		bomber.operationalRange = 3;
		port.cityAtTile.SetItemBeingProduced(bomber);
		port.cityAtTile.SetStoredShields(ai.ShieldCost(bomber) - 1);
		Assert.False(ChooseProducible.WantsCarrier(ai, port.cityAtTile, true));
		var factoryTile = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.HasCity()
			&& !t.unitsOnTile.Any() && t.DistanceTo(port) is >= 4 and <= 12 && t.DistanceTo(target) > 4);
		var factory = CityInteractions.BuildCity(factoryTile, ai, "Factory");
		factory.SetItemBeingProduced(bomber);
		factory.SetStoredShields(ai.ShieldCost(bomber) - 1);
		Assert.True(ChooseProducible.WantsCarrier(ai, port.cityAtTile, true));
		factory.SetItemBeingProduced(game.unitPrototypes.Single(u => u.name == "Carrier"));
		Spawn(ai, "Bomber", port);
		Assert.False(ChooseProducible.WantsCarrier(ai, port.cityAtTile, true));
	}

	[Fact]
	public async Task CarrierWingAndEscortMeetInPortOnTheLastConstructionTurn() {
		var city = port.cityAtTile;
		var hull = game.unitPrototypes.Single(u => u.name == "Carrier");
		ai.knownTechs.Add(hull.requiredTech.id);
		hull.requiredResources.Clear();
		city.SetItemBeingProduced(hull);
		city.SetStoredShields(ai.ShieldCost(hull) - 1);
		var baseTile = port.neighbors[TileDirection.WEST];
		baseTile.baseTerrainType = baseTile.overlayTerrainType = port.baseTerrainType;
		baseTile.continent = port.continent;
		CityInteractions.BuildCity(baseTile, ai, "Air Base");
		var bomber = Spawn(ai, "Bomber", baseTile);
		bomber.unitType.operationalRange = 3;
		var escort = Spawn(ai, "Destroyer", channel);
		var fighters = new[] { Spawn(ai, "Fighter", baseTile), Spawn(ai, "Fighter", baseTile) };
		Spawn(ai, "Fighter", port);
		await Orders();
		Assert.Same(port, bomber.location);
		Assert.Same(port, escort.location);
		Assert.Single(fighters, u => u.location == baseTile);
		city.HandleCityProduction(game);
		await Orders();
		var carrier = Assert.Single(ai.units, u => u.unitType == hull);
		Assert.True(carrier.location.IsWater());
		Assert.Same(escort.location, carrier.location);
		Assert.True(bomber.IsLoadedIn(carrier));
		Assert.Single(fighters, u => u.IsLoadedIn(carrier));
	}

	[Fact]
	public async Task CarrierRushUsesOnlySurplusGoldAndProducesAWorkingStrikeGroup() {
		var city = port.cityAtTile;
		var hull = game.unitPrototypes.Single(u => u.name == "Carrier");
		ai.knownTechs.Add(hull.requiredTech.id);
		hull.requiredResources.Clear();
		ai.government.hurryingType = Government.HurryProductionType.PaidLabor;
		var bomber = Spawn(ai, "Bomber", port);
		bomber.unitType.operationalRange = 3;
		var escort = Spawn(ai, "Destroyer", port);
		city.SetItemBeingProduced(hull);
		city.SetStoredShields(ai.ShieldCost(hull) - 20);
		ai.gold = 10000;
		int cost = city.GetHurryProductionDetails().goldCost;
		Assert.True(cost > 0);
		ai.gold = cost;
		NavalWarAI.ExpediteCarrier(ai, game);
		Assert.Equal(cost, ai.gold);
		ai.gold = 10000;
		NavalWarAI.ExpediteCarrier(ai, game);
		Assert.Equal(10000 - cost, ai.gold);
		city.HandleCityProduction(game);
		var carrier = Assert.Single(ai.units, u => u.unitType == hull && u.location == port);
		await Orders();
		Assert.True(carrier.location.IsWater());
		Assert.Same(escort.location, carrier.location);
		Assert.True(bomber.IsLoadedIn(carrier));
	}

	[Fact]
	public async Task CarrierReplacesLostWingAtSeaWithoutStrippingPortPatrol() {
		var carrier = Spawn(ai, "Carrier", channel);
		var bomber = Spawn(ai, "Bomber", port);
		var guard = Spawn(ai, "Fighter", port);
		await Orders();
		Assert.True(carrier.location.IsWater());
		Assert.True(bomber.IsLoadedIn(carrier));
		Assert.False(bomber.CanFlyMission());
		Assert.False(guard.IsLoaded());
		var replacement = Spawn(ai, "Fighter", port);
		await Orders();
		Assert.True(carrier.location.IsWater());
		Assert.Single(new[] { guard, replacement }, u => u.IsLoadedIn(carrier));
		Assert.Single(new[] { guard, replacement }, u => u.location == port && !u.IsLoaded());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task VisibleEnemyBombersChangeThePreferredCarrierEscort(bool spotted) {
		var carrier = Spawn(ai, "Carrier", port);
		Spawn(ai, "Bomber", port);
		var detector = Spawn(ai, "Destroyer", port);
		var flak = Spawn(ai, "Battleship", port);
		detector.unitType.detectInvisible = true;
		detector.unitType.airDefense = 0;
		flak.unitType.detectInvisible = false;
		flak.unitType.airDefense = 8;
		var raid = Spawn(enemy, "Bomber", target);
		raid.unitType.operationalRange = 12;
		if (spotted) ai.tileKnowledge.activeTiles.Add(target);
		else ai.tileKnowledge.activeTiles.Remove(target);
		detector.movementPoints.reset(2);
		flak.movementPoints.reset(2);
		await NavalWarAI.Execute(ai, new());
		Assert.True(carrier.location.IsWater());
		Assert.Same(carrier.location, (spotted ? flak : detector).location);
	}

	[Fact]
	public async Task CarrierEmbarksASpareFighterAndKeepsItsEscortThroughTheStrike() {
		var carrier = Spawn(ai, "Carrier", port);
		var bomber = Spawn(ai, "Bomber", port);
		var fighters = new[] { Spawn(ai, "Fighter", port), Spawn(ai, "Fighter", port) };
		var escort = Spawn(ai, "Destroyer", port);
		Spawn(enemy, "Spearman", target);
		escort.movementPoints.reset(2);
		await PlayerAI.DoUnitActions(ai);
		Assert.Equal(2, carrier.location.DistanceTo(port));
		Assert.Same(carrier.location, escort.location);
		Assert.True(bomber.IsLoadedIn(carrier));
		Assert.False(bomber.CanFlyMission());
		var patrol = fighters.Single(f => f.IsLoadedIn(carrier));
		Assert.True(fighters.Single(f => !f.IsLoaded()).onAirSuperiority);

		foreach (var unit in ai.units) unit.OnBeginTurn();
		await PlayerAI.DoUnitActions(ai);
		Assert.Same(carrier.location, escort.location);
		Assert.Same(carrier.location, bomber.location);
		Assert.True(ai.tileKnowledge.isActiveTile(target));
		Assert.True(bomber.hasAttackedThisTurn);
		Assert.True(patrol.onAirSuperiority);
		Assert.True(patrol.IsLoadedIn(carrier));
	}

	[Fact]
	public async Task CarrierUsesBomberRangeWithASpotterAndRecoversAircraftAtPeace() {
		var carrier = Spawn(ai, "Carrier", port);
		var bomber = Spawn(ai, "Bomber", port);
		var fighter = Spawn(ai, "Fighter", port);
		fighter.unitType.operationalRange = 2;
		fighter.Rebase(port);
		Spawn(ai, "Spearman", beach);
		await Orders();
		Assert.True(bomber.IsLoadedIn(carrier));
		Assert.True(fighter.IsLoadedIn(carrier));
		Assert.True(bomber.InOperationalRange(target));
		Assert.False(fighter.InOperationalRange(target));
		Assert.True(carrier.location.IsWater());

		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		await Orders();
		Assert.Same(port, carrier.location);
		Assert.True(carrier.IsEmpty());
		Assert.Same(port, bomber.location);
		Assert.Same(port, fighter.location);
	}

	[Fact]
	public async Task CarrierWaitsForChartedTargetAndStagesARemoteBomberBeforeBoarding() {
		var carrier = Spawn(ai, "Carrier", port);
		var baseTile = port.neighbors[TileDirection.WEST];
		baseTile.baseTerrainType = baseTile.overlayTerrainType = port.baseTerrainType;
		baseTile.continent = port.continent;
		CityInteractions.BuildCity(baseTile, ai, "Air Base");
		var bomber = Spawn(ai, "Bomber", baseTile);
		ai.tileKnowledge.knownTiles.Remove(target);
		await Orders();
		Assert.Same(port, carrier.location);
		Assert.Same(baseTile, bomber.location);
		ai.tileKnowledge.AddTileToKnown(target, true);
		await Orders();
		Assert.Same(port, carrier.location);
		Assert.Same(port, bomber.location);
		Assert.False(bomber.IsLoaded());
		await Orders();
		Assert.True(bomber.IsLoadedIn(carrier));
		Assert.True(carrier.location.IsWater());
	}

	[Theory]
	[InlineData(0, 3, true)]
	[InlineData(0, 4, false)]
	[InlineData(3, 3, false)]
	public async Task PreserveAnArmedGalleyOnlyWhenTheFirstLiftIsStrongEnough(int defenders, int recruits, bool spare) {
		Spawn(ai, "Spearman", port);
		for (int i = 0; i < recruits; i++) Spawn(ai, "Swordsman", port);
		var first = Spawn(ai, "Galley", port);
		var second = Spawn(ai, "Galley", port);
		for (int i = 0; i < defenders; i++) Spawn(enemy, "Warrior", target);
		ai.tileKnowledge.activeTiles.Add(target);
		await Orders();
		Assert.True(first.IsFull());
		Assert.Same(first.location, second.location);
		Assert.True(first.location.IsWater());
		Assert.Equal(spare, second.IsEmpty());
		Assert.Equal(spare ? 2 : 1, port.unitsOnTile.Count(u => u.owner == ai && u.IsLandUnit()));
	}

	[Fact]
	public async Task TwoLoadedHullsStayWithTheSlowerArmedReserve() {
		Spawn(ai, "Spearman", port);
		for (int i = 0; i < 4; i++) Spawn(ai, "Swordsman", port);
		var first = Spawn(ai, "Galley", port);
		var second = Spawn(ai, "Galleon", port);
		var reserve = Spawn(ai, "Galley", port);
		first.movementPoints.reset(3);
		second.movementPoints.reset(5);
		reserve.movementPoints.reset(2);
		await NavalWarAI.Execute(ai, await LandWarAI.Execute(ai));
		Assert.True(first.IsFull());
		Assert.False(second.IsEmpty());
		Assert.True(reserve.IsEmpty());
		Assert.Equal(2, port.DistanceTo(first.location));
		Assert.Same(first.location, second.location);
		Assert.Same(first.location, reserve.location);
		await Orders();
		Assert.Equal(4, beach.unitsOnTile.Count(u => u.owner == ai));
	}

	[Fact]
	public async Task ConvoyMeetsAnEscortComingFromBehindWithoutWaitingAtSea() {
		Spawn(ai, "Spearman", port);
		Spawn(ai, "Swordsman", port);
		var ship = Spawn(ai, "Galleon", port);
		var escort = Spawn(ai, "Frigate", port.neighbors[TileDirection.WEST]);
		escort.movementPoints.reset(2);
		await NavalWarAI.Execute(ai, await LandWarAI.Execute(ai));
		Assert.Equal(1, ship.location.DistanceTo(port));
		Assert.Same(ship.location, escort.location);
		await Orders();
		Assert.Same(ship.location, escort.location);
		Assert.True(ship.location.DistanceTo(port) > 1);
	}

	[Fact]
	public async Task ATransportDoesNotOutrunItsEscort() {
		Spawn(ai, "Spearman", port);
		Spawn(ai, "Swordsman", port);
		var transport = Spawn(ai, "Galleon", port);
		var escort = Spawn(ai, "Frigate", port);
		escort.movementPoints.reset(2);
		await NavalWarAI.Execute(ai, await LandWarAI.Execute(ai));
		Assert.True(transport.location.IsWater());
		Assert.Same(transport.location, escort.location);
		Assert.Equal(2, transport.location.DistanceTo(port));
	}

	[Fact]
	public async Task CrossesWithAnEscortThenHandsTheBeachheadToLandCommand() {
		var guard = Spawn(ai, "Spearman", port);
		var infantry = Spawn(ai, "Swordsman", port);
		var ship = Spawn(ai, "Galley", port);
		var escort = Spawn(ai, "Frigate", port);
		await Orders();
		Assert.True(infantry.IsLoadedIn(ship));
		Assert.True(ship.location.IsWater());
		Assert.Same(ship.location, infantry.location);
		Assert.Same(ship.location, escort.location);
		Assert.Same(port, guard.location);
		Assert.False(guard.IsLoaded());
		await Orders();
		Assert.Same(beach, infantry.location);
		Assert.False(infantry.IsLoaded());
		Assert.True(ship.location.IsWater());
		await Orders();
		Assert.Same(target, infantry.location);
		Assert.NotSame(enemy, target.cityAtTile?.owner);
	}

	[Fact]
	public async Task LoneMarineWaitsForSecondTransportToClearTheGarrison() {
		PrepareIslandAssault();
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var first = MarineAboard();
		await Orders();
		Assert.False(first.hasAttackedThisTurn);
		Assert.True(first.IsLoaded());
		var second = MarineAboard();
		await Orders();
		Assert.True(first.hasAttackedThisTurn);
		Assert.True(second.hasAttackedThisTurn);
		Assert.Same(ai, target.cityAtTile.owner);
	}

	private void PrepareIslandAssault() {
		beach.baseTerrainType = beach.overlayTerrainType = channel.baseTerrainType;
		beach.continent = channel.continent;
		target.cityAtTile.perPlayerCulture[enemy] = 10;
		Spawn(ai, "Infantry", port);
		C7GameData.GameData.rng = new AlwaysHit();
	}

	private MapUnit MarineAboard() {
		var ship = Spawn(ai, "Galleon", beach);
		var marine = Spawn(ai, "Marine", beach);
		marine.BoardTransport(ship);
		return marine;
	}

	[Fact]
	public async Task TwoTransportsPoolStrengthAndReinforceTheCapturedIsland() {
		PrepareIslandAssault();
		var defender = Spawn(enemy, "Spearman", target);
		defender.unitType.defense = 13;
		var first = MarineAboard();
		var second = MarineAboard();
		double defense = LandWarAI.Resistance(ai, target, first);
		Assert.True(defense > LandWarAI.Attack(first));
		Assert.True(defense <= LandWarAI.Attack(first) + LandWarAI.Attack(second));
		await Orders();
		Assert.Same(ai, target.cityAtTile.owner);
		Assert.Same(target, first.location);
		Assert.Same(target, second.location);
		Assert.False(second.IsLoaded());
	}

	[Fact]
	public async Task EscortAndBomberSoftenTheLandingBeforeMarinesGoIn() {
		PrepareIslandAssault();
		C7GameData.GameData.rng = new GarrisonHitRandom();
		var defender = Spawn(enemy, "Spearman", target);
		defender.unitType.defense = 11;
		defender.hitPointsRemaining = 3;
		var marine = MarineAboard();
		marine.unitType.attack = 6;
		var frigate = Spawn(ai, "Frigate", beach);
		var bomber = Spawn(ai, "Bomber", port);
		frigate.unitType.rateOfFire = bomber.unitType.rateOfFire = 1;
		var decoy = Spawn(enemy, "Galley", beach.neighbors[TileDirection.NORTH]);
		await Orders();
		Assert.True(frigate.hasAttackedThisTurn);
		Assert.True(bomber.hasAttackedThisTurn);
		Assert.Equal(decoy.maxHitPoints, decoy.hitPointsRemaining);
		Assert.True(marine.hasAttackedThisTurn);
		Assert.Same(ai, target.cityAtTile.owner);
	}

	[Fact]
	public async Task BomberSupportsTankLandingAgainstVisibleCityBehindTheBeach() {
		C7GameData.GameData.rng = new GarrisonHitRandom();
		Spawn(ai, "Infantry", port);
		var bomber = Spawn(ai, "Bomber", port);
		bomber.unitType.rateOfFire = 1;
		var defender = Spawn(enemy, "Spearman", target);
		var station = beach.neighbors[TileDirection.WEST];
		var ship = Spawn(ai, "Galleon", station);
		var tank = Spawn(ai, "Tank", station);
		tank.BoardTransport(ship);
		ai.tileKnowledge.activeTiles.Add(target);

		await Orders();
		Assert.True(bomber.hasAttackedThisTurn);
		Assert.Equal(defender.maxHitPoints - 1, defender.hitPointsRemaining);
		Assert.False(tank.IsLoaded());
		Assert.Same(beach, tank.location);
		Assert.Same(enemy, target.cityAtTile.owner);
	}

	[Fact]
	public async Task OnlyMarinesAssaultAnIslandWithNoOpenBeach() {
		beach.baseTerrainType = beach.overlayTerrainType = channel.baseTerrainType;
		beach.continent = channel.continent;
		Spawn(ai, "Infantry", port);
		var soldier = Spawn(ai, "Swordsman", port);
		var marine = Spawn(ai, "Marine", port);
		var ship = Spawn(ai, "Galleon", port);
		await Orders();
		Assert.False(soldier.IsLoaded());
		Assert.Same(port, soldier.location);
		Assert.True(marine.IsLoadedIn(ship));
		await Orders();
		Assert.False(marine.IsLoaded());
		Assert.Same(target, marine.location);
		Assert.NotSame(enemy, target.cityAtTile?.owner);
	}

	[Fact]
	public async Task FullTurnRespectsCapacityAndDoesNotMovePassengersTwice() {
		Spawn(ai, "Spearman", port);
		var ship = Spawn(ai, "Galley", port);
		var soldiers = Enumerable.Range(0, 3).Select(_ => Spawn(ai, "Swordsman", port)).ToList();
		await PlayerAI.DoUnitActions(ai);
		Assert.Equal(2, soldiers.Count(u => u.IsLoadedIn(ship)));
		Assert.True(ship.IsFull());
		Assert.True(ship.location.IsWater());
		Assert.All(soldiers.Where(u => u.IsLoaded()), u => Assert.Same(ship.location, u.location));
		foreach (var unit in ai.units) {
			unit.OnBeginTurn();
		}
		await PlayerAI.DoUnitActions(ai);
		Assert.Equal(2, soldiers.Count(u => u.location == beach && !u.IsLoaded()));
		Assert.Same(enemy, target.cityAtTile.owner);
	}

	[Fact]
	public async Task TwoShipsSealDifferentHarborExitsAndLiftTheBlockadeAtPeace() {
		var harbor = game.Buildings.First(b => b.allowsWaterTrade);
		target.cityAtTile.AddBuilding(harbor);
		var island = game.map.tileAt(channel.XCoordinate, channel.YCoordinate + 6);
		island.baseTerrainType = island.overlayTerrainType = port.baseTerrainType;
		island.continent = 103;
		var colony = CityInteractions.BuildCity(island, enemy, "Colony");
		colony.AddBuilding(harbor);
		Tile north = target.neighbors[TileDirection.NORTHWEST];
		Tile south = target.neighbors[TileDirection.SOUTHWEST];
		foreach (Tile t in target.neighbors.Values.Where(t => t != north && t != south)) {
			t.baseTerrainType = t.overlayTerrainType = port.baseTerrainType;
			t.continent = target.continent;
		}
		bool Connected() {
			game.InvalidateCachedTradeNetwork();
			return game.GetTradeNetwork().ConnectedToCapital(enemy, colony);
		}
		enemy.tileKnowledge.AddTilesToKnown(channel.GetTilesWithinTileSquare(5), false);
		ai.tileKnowledge.AddTilesToKnown(target.GetTilesWithinTileSquare(2), true);
		var first = Spawn(ai, "Frigate", channel);
		first.unitType.actions.Remove(UnitAction.Bombard);
		Assert.True(Connected());
		await Orders();
		Assert.Contains(first.location, new[] { north, south });
		Assert.True(Connected());
		var second = Spawn(ai, "Frigate", channel);
		await Orders();
		Assert.NotSame(first.location, second.location);
		Assert.False(Connected());
		first.OnBeginTurn();
		second.OnBeginTurn();
		await PlayerAI.DoUnitActions(ai);
		Assert.False(Connected());
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		Assert.True(Connected());
	}

	[Fact]
	public async Task EscortStaysWithTheLandingForceInsteadOfChasingADecoy() {
		Spawn(ai, "Spearman", port);
		Spawn(ai, "Swordsman", port);
		var transport = Spawn(ai, "Galley", port);
		var escort = Spawn(ai, "Frigate", port);
		escort.unitType.actions.Remove(UnitAction.Bombard);
		var decoy = Spawn(enemy, "Galley", port.neighbors[TileDirection.NORTH]);
		ai.tileKnowledge.AddTileToKnown(decoy.location, true);
		await Orders();
		Assert.False(transport.IsEmpty());
		Assert.Same(transport.location, escort.location);
		Assert.False(escort.hasAttackedThisTurn);
	}

	[Fact]
	public async Task AvoidsRammingASuperiorWarship() {
		var frigate = Spawn(ai, "Frigate", channel);
		frigate.unitType.actions.Remove(UnitAction.Bombard);
		var battleship = Spawn(enemy, "Battleship", channel.neighbors[TileDirection.EAST]);
		await Orders();
		Assert.False(frigate.hasAttackedThisTurn);
		Assert.Equal(battleship.maxHitPoints, battleship.hitPointsRemaining);
		Assert.Contains(frigate, ai.units);
	}

	[Fact]
	public void ChartedEnemyPortCreatesABoundedDemandForWarships() {
		var frigate = game.unitPrototypes.First(p => p.name == "Frigate");
		Assert.False(ChooseProducible.WantsShip(ai, port.cityAtTile, frigate));
		ai.tileKnowledge.AddTilesToKnown(target.GetTilesWithinTileSquare(2), true);
		Assert.True(ChooseProducible.WantsShip(ai, port.cityAtTile, frigate));
		for (int i = 0; i < 5; i++) Spawn(ai, "Frigate", port);
		Assert.False(ChooseProducible.WantsShip(ai, port.cityAtTile, frigate));
	}

	[Fact]
	public async Task WarshipApproachesAndBombardsACoastalGarrison() {
		var ship = Spawn(ai, "Frigate", channel);
		Spawn(enemy, "Spearman", target);
		// The direct line from the channel ends on land. Chart the water around it.
		ai.tileKnowledge.AddTilesToKnown(target.GetTilesWithinTileSquare(2), true);
		for (int i = 0; i < 3 && !ship.hasAttackedThisTurn; ++i) {
			await Orders();
		}
		Assert.True(ship.hasAttackedThisTurn);
		Assert.True(ship.location.IsWater());
		Assert.InRange(ship.location.DistanceTo(target), 1, ship.unitType.bombardRange);
	}

	[Fact]
	public async Task PartlyLoadedGalleyWaitsForTroopsMarchingToItsPort() {
		Tile inland = port.neighbors[TileDirection.WEST];
		inland.baseTerrainType = inland.overlayTerrainType = port.baseTerrainType;
		inland.continent = port.continent;
		Spawn(ai, "Spearman", port);
		var first = Spawn(ai, "Swordsman", port);
		var second = Spawn(ai, "Swordsman", inland);
		var ship = Spawn(ai, "Galley", port);
		await Orders();
		Assert.True(first.IsLoadedIn(ship));
		Assert.Same(port, second.location);
		Assert.Same(port, ship.location);
		await Orders();
		Assert.True(second.IsLoadedIn(ship));
		Assert.True(ship.location.IsWater());
	}

	[Fact]
	public async Task RecruitsAnInlandUnitAndWaitsForItToBoard() {
		Tile inland = port.neighbors[TileDirection.WEST];
		inland.baseTerrainType = inland.overlayTerrainType = port.baseTerrainType;
		inland.continent = port.continent;
		Spawn(ai, "Spearman", port);
		var soldier = Spawn(ai, "Swordsman", inland);
		var ship = Spawn(ai, "Galley", port);
		await Orders();
		Assert.Same(port, soldier.location);
		Assert.False(soldier.IsLoaded());
		Assert.Same(port, ship.location);
		await Orders();
		Assert.True(soldier.IsLoadedIn(ship));
		Assert.True(ship.location.IsWater());
	}

	[Fact]
	public async Task DoesNotAttackNeutralShippingWhileAtWarElsewhere() {
		var neutral = game.players.First(p => p != ai && !p.isHuman && !p.isBarbarians && !p.defeated);
		ai.EnsureRelationshipExists(neutral);
		var ship = Spawn(ai, "Frigate", channel);
		var other = Spawn(neutral, "Galley", channel.neighbors[TileDirection.EAST]);
		await Orders();
		Assert.False(ship.hasAttackedThisTurn);
		Assert.Equal(other.maxHitPoints, other.hitPointsRemaining);
		Assert.True(ai.IsAtPeaceWith(neutral));
	}

	[Fact]
	public async Task CivilianPassengersReturnToPortEvenDuringWar() {
		var ship = Spawn(ai, "Galleon", channel);
		var settler = Spawn(ai, "Settler", channel);
		settler.BoardTransport(ship);
		await Orders();
		Assert.Same(port, settler.location);
		Assert.False(settler.IsLoaded());
	}

	[Fact]
	public async Task PeaceDuringTheVoyageReturnsPassengersToPort() {
		Spawn(ai, "Spearman", port);
		var soldier = Spawn(ai, "Swordsman", port);
		var ship = Spawn(ai, "Galley", port);
		await Orders();
		Assert.True(soldier.IsLoadedIn(ship));
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		await Orders();
		Assert.Same(port, ship.location);
		Assert.Same(port, soldier.location);
		Assert.False(soldier.IsLoaded());
	}

	[Fact]
	public async Task GalleyRefusesAnUnsafeCrossingButGalleonCanMakeIt() {
		channel.baseTerrainType = channel.overlayTerrainType = game.map.tiles.First(t => t.IsOcean()).baseTerrainType;
		Spawn(ai, "Spearman", port);
		var infantry = Spawn(ai, "Swordsman", port);
		var galley = Spawn(ai, "Galley", port);
		await Orders();
		Assert.False(infantry.IsLoaded());
		Assert.Same(port, galley.location);
		var galleon = Spawn(ai, "Galleon", port);
		await Orders();
		Assert.True(infantry.IsLoadedIn(galleon) || infantry.location == beach);
	}

	[Fact]
	public async Task DoesNotSailWithoutIntelligenceOrStripTheLastGuard() {
		var guard = Spawn(ai, "Spearman", port);
		var ship = Spawn(ai, "Galley", port);
		await Orders();
		Assert.True(ship.IsEmpty());
		ai.tileKnowledge.knownTiles.Remove(target);
		Spawn(ai, "Swordsman", port);
		await Orders();
		Assert.Same(port, ship.location);
		Assert.True(ship.IsEmpty());
		Assert.Same(port, guard.location);
	}

	[Fact]
	public async Task RechecksTheBeachOnArrivalAndDoesNotAttackFromTheShip() {
		Spawn(ai, "Spearman", port);
		var infantry = Spawn(ai, "Swordsman", port);
		var ship = Spawn(ai, "Galley", port);
		ship.movementPoints.reset(2);
		await NavalWarAI.Execute(ai, await LandWarAI.Execute(ai));
		Assert.True(infantry.IsLoadedIn(ship));
		Assert.False(ai.tileKnowledge.isActiveTile(beach));
		Spawn(enemy, "Spearman", beach);
		await Orders();
		Assert.True(infantry.IsLoadedIn(ship));
		Assert.False(infantry.hasAttackedThisTurn);
		Assert.True(ship.location.IsWater());
	}

	[Fact]
	public async Task LocalDefenderTargetsTheInvasionTransportBeforeAnOrdinaryWarship() {
		C7GameData.GameData.rng = new AlwaysHit();
		var destroyer = Spawn(ai, "Destroyer", port);
		var decoy = Spawn(enemy, "Frigate", port.neighbors[TileDirection.NORTH]);
		var transport = Spawn(enemy, "Galleon", port.neighbors[TileDirection.EAST]);
		await Orders();
		Assert.True(destroyer.hasAttackedThisTurn);
		Assert.True(transport.hitPointsRemaining < transport.maxHitPoints);
		Assert.Equal(decoy.maxHitPoints, decoy.hitPointsRemaining);
		Assert.Same(port, destroyer.location);
	}

	[Fact]
	public async Task DetectorScreensTheHomePortAndFiresOnlyAfterFindingTheSubmarine() {
		C7GameData.GameData.rng = new AlwaysHit();
		var patrol = Spawn(ai, "Destroyer", port);
		var station = port.neighbors[TileDirection.EAST];
		var sub = Spawn(enemy, "Submarine", station.neighbors[TileDirection.EAST]);
		Assert.False(sub.IsVisibleTo(ai));
		await Orders();
		Assert.Same(station, patrol.location);
		Assert.True(sub.IsVisibleTo(ai));
		Assert.True(patrol.hasAttackedThisTurn);
		Assert.True(sub.hitPointsRemaining < sub.maxHitPoints);
	}

	[Fact]
	public async Task SubmarinePatrolCanEngageAContactWithoutBombardment() {
		C7GameData.GameData.rng = new AlwaysHit();
		var patrol = Spawn(ai, "Submarine", port);
		var station = port.neighbors[TileDirection.EAST];
		var contact = Spawn(enemy, "Submarine", station.neighbors[TileDirection.EAST]);
		Assert.False(contact.IsVisibleTo(ai));
		await Orders();
		Assert.True(patrol.hasAttackedThisTurn);
		Assert.DoesNotContain(contact, enemy.units);
	}

	[Fact]
	public async Task OrdinaryShipDoesNotHuntOrPlotADetourAroundAnUndetectedSubmarine() {
		var ship = Spawn(ai, "Frigate", port);
		var hidden = Spawn(enemy, "Submarine", port.neighbors[TileDirection.EAST]);
		ai.tileKnowledge.AddTilesToKnown(target.GetTilesWithinTileSquare(2), true);
		Assert.True(ai.tileKnowledge.isActiveTile(hidden.location));
		Assert.False(hidden.IsVisibleTo(ai));
		await Orders();
		Assert.False(ship.hasAttackedThisTurn);
		Assert.Equal(hidden.maxHitPoints, hidden.hitPointsRemaining);
		// The shortest charted route is blocked only on actual movement.
		Assert.Same(port, ship.location);
	}

	[Fact]
	public async Task ConvoyGetsTheDetectorAndTheSpareWarshipDefendsHomeWaters() {
		Spawn(ai, "Spearman", port);
		Spawn(ai, "Swordsman", port);
		var transport = Spawn(ai, "Galleon", port);
		var defender = Spawn(ai, "Frigate", port);
		var escort = Spawn(ai, "Destroyer", port);
		Spawn(enemy, "Galley", port.neighbors[TileDirection.NORTH]);
		transport.movementPoints.reset(2);
		await NavalWarAI.Execute(ai, await LandWarAI.Execute(ai));
		Assert.False(transport.IsEmpty());
		Assert.Same(transport.location, escort.location);
		Assert.True(escort.location.IsWater());
		Assert.True(defender.hasAttackedThisTurn);
		Assert.Same(port, defender.location);
	}

	[Fact]
	public async Task WarshipInterceptsOnlyVisibleHostileShips() {
		var ship = Spawn(ai, "Frigate", channel);
		ship.unitType.bombard = 0;
		var victim = Spawn(enemy, "Galley", channel.neighbors[TileDirection.EAST]);
		ai.tileKnowledge.activeTiles.Remove(victim.location);
		await Orders();
		Assert.False(ship.hasAttackedThisTurn);
		Assert.Same(channel, ship.location);
		ai.tileKnowledge.RecomputeActiveTiles();
		await Orders();
		Assert.True(ship.hasAttackedThisTurn);
	}

	[Fact]
	public async Task BombardsAnEnemyShipWithoutEnteringItsTile() {
		var ship = Spawn(ai, "Frigate", channel);
		Spawn(enemy, "Galley", channel.neighbors[TileDirection.EAST]);
		await Orders();
		Assert.True(ship.hasAttackedThisTurn);
		Assert.Same(channel, ship.location);
	}

	[Fact]
	public void FirstScoutIsEncouragedWithoutReservingExplorationTargets() {
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		var galley = game.unitPrototypes.First(p => p.name == "Galley");
		Spawn(ai, "Spearman", port);
		ai.tileKnowledge.borderTiles.Add(channel.neighbors[TileDirection.NORTH]);
		var initialTargets = ai.tileKnowledge.aiExplorationTargets.ToList();
		float first = ChooseProducible.Score(port.cityAtTile, ai, galley);
		Assert.True(first > int.MinValue);
		Assert.Equal(initialTargets, ai.tileKnowledge.aiExplorationTargets.ToList());
		Spawn(ai, "Galley", port);
		Assert.True(first > ChooseProducible.Score(port.cityAtTile, ai, galley));
	}

	[Fact]
	public void OrdersTransportsAndEscortsWithinTheFleetBudget() {
		var galley = game.unitPrototypes.First(p => p.name == "Galley");
		var frigate = game.unitPrototypes.First(p => p.name == "Frigate");
		Spawn(ai, "Spearman", port);
		Spawn(ai, "Swordsman", port);
		Assert.True(ChooseProducible.WantsShip(ai, port.cityAtTile, galley));
		Assert.False(ChooseProducible.WantsShip(ai, port.cityAtTile, frigate));
		Spawn(ai, "Galley", port);
		Assert.False(ChooseProducible.WantsShip(ai, port.cityAtTile, galley));
		Assert.True(ChooseProducible.WantsShip(ai, port.cityAtTile, frigate));
		Spawn(ai, "Frigate", port);
		Assert.False(ChooseProducible.WantsShip(ai, port.cityAtTile, frigate));
	}
}
