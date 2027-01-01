using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7Engine.AI.UnitAI;
using C7GameData.AIData;
using C7GameData.Save;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

public class LandWarAITest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player ai;
	private readonly Player enemy;
	private readonly Tile target;
	private readonly Tile front;

	public LandWarAITest(SaveGameFixture fixture) {
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.animationsEnabled = false;
		ai = game.players.First(p => !p.isHuman && !p.isBarbarians);
		enemy = game.players.Single(p => p.isHuman);
		target = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities()
			&& t.GetTilesWithinRankDistance(3).All(n => Tile.IsTileValid(n) && n.IsLand()
				&& !n.HasCity() && !n.unitsOnTile.Any() && n.OwningPlayer() == null));
		front = target.neighbors.Values.First(t => t.IsAllowCities());
		ai.EnsureRelationshipExists(enemy);
	}

	private readonly System.Random originalRng = C7GameData.GameData.rng;

	private class FixedRandom(double value) : System.Random {
		public override double NextDouble() => value;
	}

	public void Dispose() {
		C7GameData.GameData.rng = originalRng;
		EngineStorage.messagesToUI.Clear();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AStalledSiegeReceivesOnlySpareCover(bool spare) {
		War();
		CityInteractions.BuildCity(target, enemy, "Stronghold");
		var rear = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		CityInteractions.BuildCity(rear, ai, "Rear");
		var last = Spawn(ai, "Spearman", rear);
		var extra = spare ? Spawn(ai, "Spearman", rear) : null;
		var attacker = Spawn(ai, "Swordsman", front);
		for (int i = 0; i < 3; i++) Spawn(enemy, "Pikeman", target).unitType.attack = 0;
		ai.tileKnowledge.AddTilesToKnown(new[] { target, front, rear }, true);
		var orders = await LandWarAI.Execute(ai);
		Assert.Same(front, attacker.location);
		Assert.Same(rear, last.location);
		if (spare) {
			Assert.Contains(extra, orders);
			Assert.Same(front, extra.location);
		}
	}

	private void War() {
		ai.playerRelationships[enemy.id].multiTurnDeals.Clear();
		enemy.playerRelationships[ai.id].multiTurnDeals.Clear();
	}

	[Fact]
	public void MountedArmyKeepsItsPaceAndLeavesEscortsOnDuty() {
		CityInteractions.BuildCity(target, ai, "Base");
		var army = Spawn(ai, "Army", target);
		Spawn(ai, "Horseman", target).BoardTransport(army);
		var foot = Spawn(ai, "Swordsman", target);
		var escort = Spawn(ai, "Cavalry", target);
		escort.currentAI = new EscortAI(new EscortAIData { unitToEscort = Spawn(ai, "Settler", target) });
		var horse = Spawn(ai, "Horseman", target);
		Spawn(ai, "Spearman", target);

		LeaderAI.FillArmy(army, ai);
		Assert.True(horse.IsLoadedIn(army));
		Assert.False(foot.IsLoaded());
		Assert.IsType<EscortAI>(escort.currentAI);
		Assert.False(escort.IsLoaded());
		Assert.Equal(3, army.MaxMovementPoints());
	}

	[Fact]
	public async Task SafeBaseReleasesTheArmyAndKeepsItsSpearman() {
		War();
		CityInteractions.BuildCity(front, ai, "Base");
		var army = Spawn(ai, "Army", front);
		var guard = Spawn(ai, "Spearman", front);
		for (int i = 0; i < 3; ++i) Spawn(ai, "Swordsman", front);
		LeaderAI.FillArmy(army, ai);
		army.OnBeginTurn();
		var lead = army.Combatant(null, CombatRole.Attack);
		Assert.Equal(lead.BaseCombatStrength(CombatRole.Attack) * army.CombatHitPoints(), LandWarAI.Attack(army));
		var city = CityInteractions.BuildCity(target, enemy, "Open");
		city.perPlayerCulture[enemy] = 10;
		await LandWarAI.Execute(ai);
		Assert.Same(ai, city.owner);
		Assert.Same(target, army.location);
		Assert.Same(front, guard.location);
		Assert.False(guard.IsLoaded());
	}

	[Fact]
	public async Task AnInaccessibleReserveCannotTieDownTheOnlyAvailableAttacker() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		for (int i = 0; i < 2; ++i) Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var open = target.GetTilesWithinRankDistance(3).First(t => t.DistanceTo(front) >= 3 && t.IsAllowCities());
		CityInteractions.BuildCity(open, enemy, "Open");
		var isolated = target.neighbors.Values.First(t => t.DistanceTo(front) == 2 && t.DistanceTo(open) > 1);
		// Scenario terrain forbids wheeled units at both objectives.
		var reserve = Spawn(ai, "Chariot", isolated);
		var attacker = Spawn(ai, "Swordsman", front);
		ai.tileKnowledge.AddTilesToKnown(target.GetTilesWithinRankDistance(3), false);
		ai.tileKnowledge.activeTiles.Add(open);
		target.overlayTerrainType.impassableTo[SaveUnitPrototype.Flag.Wheeled] = [];
		open.overlayTerrainType.impassableTo[SaveUnitPrototype.Flag.Wheeled] = [];
		Assert.False(reserve.CanEnter(target));
		Assert.True(attacker.CanEnter(target));
		await LandWarAI.Execute(ai);
		Assert.NotSame(front, attacker.location);
		Assert.True(attacker.location.DistanceTo(open) < front.DistanceTo(open));
		Assert.Same(isolated, reserve.location);
	}

	[Fact]
	public async Task EarlierAssaultBeatsANearerFortWaitingForItsSecondAttacker() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		for (int i = 0; i < 2; ++i) Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var open = target.GetTilesWithinRankDistance(3).First(t => t.DistanceTo(front) == 2
			&& t.DistanceTo(target) >= 3 && t.IsAllowCities());
		CityInteractions.BuildCity(open, enemy, "Open").perPlayerCulture[enemy] = 10;
		var rear = target.GetTilesWithinRankDistance(3).First(t => t.DistanceTo(target) >= 3
			&& t.DistanceTo(open) > 3);
		var attacker = Spawn(ai, "Swordsman", front);
		Spawn(ai, "Swordsman", rear);
		ai.tileKnowledge.AddTilesToKnown(target.GetTilesWithinRankDistance(3), false);
		ai.tileKnowledge.activeTiles.Add(open);
		await LandWarAI.Execute(ai);
		Assert.Equal(1, attacker.location.DistanceTo(open));
		Assert.False(attacker.hasAttackedThisTurn);
	}

	[Theory]
	[InlineData(false, true, true)]
	[InlineData(true, true, false)]
	[InlineData(false, false, false)]
	public async Task SiegeForecastUsesOnlySurveyedGroundAndVisibleBlockers(bool visible, bool surveyed, bool advance) {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		var rear = target.GetTilesWithinRankDistance(3).First(t => t.DistanceTo(target) == 3
			&& t.DistanceTo(front) == 2);
		var step = rear.neighbors.Values.First(t => t.DistanceTo(front) == 1);
		var soldier = Spawn(ai, "Swordsman", rear);
		Spawn(enemy, "Spearman", front);
		ai.tileKnowledge.knownTiles.Clear();
		ai.tileKnowledge.knownTiles.UnionWith([rear, step, target]);
		if (surveyed) ai.tileKnowledge.knownTiles.Add(front);
		ai.tileKnowledge.activeTiles.Remove(front);
		if (visible) ai.tileKnowledge.activeTiles.Add(front);
		await LandWarAI.Execute(ai);
		Assert.Same(advance ? step : rear, soldier.location);
		Assert.False(soldier.hasAttackedThisTurn);
	}

	[Fact]
	public async Task DefenseDoesNotSendReservesToAMissingTown() {
		War();
		CityInteractions.BuildCity(target, ai, "Capital");
		Spawn(enemy, "Warrior", front);
		ai.tileKnowledge.activeTiles.Add(front);
		target.cityAtTile = null;
		var orders = await LandWarAI.Execute(ai);
		Assert.DoesNotContain(orders, unit => unit.location == target);
	}

	[Fact]
	public void BesiegedCapitalCanUseStoredShieldsButKeepsItsWonder() {
		War();
		var city = CityInteractions.BuildCity(target, ai, "Capital");
		Spawn(enemy, "Warrior", front);
		ai.tileKnowledge.activeTiles.Add(front);
		var warrior = game.unitPrototypes.First(p => p.name == "Warrior");
		int shields = ai.ShieldCost(warrior);
		city.SetStoredShields(shields);
		var wonder = game.Buildings.First(b => b.IsGreatWonder());
		city.SetItemBeingProduced(wonder);
		GarrisonAI.ExpediteDefense(ai, game);
		Assert.Same(wonder, city.itemBeingProduced);
		city.SetItemBeingProduced(game.Buildings.First(b => b.name == "Granary"));
		GarrisonAI.ExpediteDefense(ai, game);
		Assert.True(city.itemBeingProduced is UnitPrototype u && u.defense > 0);
		Assert.Equal(1, city.TurnsUntilProductionFinished());
		Assert.Equal(shields, city.shieldsStored);
	}

	[Theory]
	[InlineData(false, false, true)]
	[InlineData(true, false, false)]
	[InlineData(false, true, false)]
	public void BesiegedTownCanRedirectAStalledWorkerUnlessGrowthOrAnOrderIsPending(bool growing, bool queued, bool switchOrder) {
		War();
		var city = CityInteractions.BuildCity(target, ai, "Capital");
		Spawn(enemy, "Warrior", front);
		ai.tileKnowledge.activeTiles.Add(front);
		var worker = game.unitPrototypes.First(p => p.name == "Worker");
		var warrior = game.unitPrototypes.First(p => p.name == "Warrior");
		city.SetItemBeingProduced(worker);
		int shields = ai.ShieldCost(warrior);
		city.SetStoredShields(shields);
		if (queued) Assert.True(city.QueueProduction(game, warrior));
		if (growing) city.foodStored = city.FoodNeededToGrow();
		Assert.Equal(growing, city.TurnsUntilGrowth() == 1);

		GarrisonAI.ExpediteDefense(ai, game);

		Assert.Equal(switchOrder, city.itemBeingProduced is UnitPrototype { defense: > 0, populationCost: 0 });
		if (!switchOrder) Assert.Same(worker, city.itemBeingProduced);
		if (queued) Assert.Same(warrior, Assert.Single(city.ProductionQueue));
		Assert.Equal(shields, city.shieldsStored);
		Assert.Single(city.residents);
	}

	[Fact]
	public void SiegeRushUsesSurplusGoldAndNeverSacrificesCitizens() {
		War();
		var city = CityInteractions.BuildCity(target, ai, "Capital");
		var guard = game.unitPrototypes.First(p => p.name == "Spearman");
		ai.knownTechs.Add(guard.requiredTech.id);
		ai.government.allUnitsFree = false;
		ai.government.freeUnitsPerTown = 0;
		ai.government.unitCost = 2;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		game.gameDifficulty.AdditionalFreeUnitSupport = 0;
		city.SetItemBeingProduced(guard);
		city.SetStoredShields(1);
		Spawn(enemy, "Warrior", front);
		ai.tileKnowledge.activeTiles.Add(front);
		ai.gold = 10000;
		ai.government.hurryingType = Government.HurryProductionType.ForcedLabor;
		GarrisonAI.ExpediteDefense(ai, game);
		Assert.Equal(1, city.shieldsStored);
		ai.government.hurryingType = Government.HurryProductionType.PaidLabor;
		int cost = city.GetHurryProductionDetails().goldCost;
		Assert.True(cost > 0);
		ai.gold = cost;
		GarrisonAI.ExpediteDefense(ai, game);
		Assert.Equal(cost, ai.gold);
		ai.gold = 10000;
		ai.tileKnowledge.activeTiles.Remove(front);
		GarrisonAI.ExpediteDefense(ai, game);
		Assert.Equal(10000, ai.gold);
		ai.tileKnowledge.activeTiles.Add(front);
		GarrisonAI.ExpediteDefense(ai, game);
		Assert.Equal(10000 - cost, ai.gold);
		Assert.Equal(ai.ShieldCost(guard), city.shieldsStored);
		Assert.Single(city.residents);
	}

	[Fact]
	public async Task CapitalGetsTheOnlyReserveBeforeALargerBorderRaid() {
		War();
		CityInteractions.BuildCity(target, ai, "Capital");
		var border = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		CityInteractions.BuildCity(border, ai, "Border");
		Spawn(ai, "Spearman", target);
		Spawn(ai, "Spearman", border);
		var reserve = Spawn(ai, "Spearman", front);
		var small = target.neighbors.Values.First(t => t.DistanceTo(border) > 2);
		var large = border.neighbors.Values.First(t => t.DistanceTo(target) > 2);
		Spawn(enemy, "Warrior", small);
		Spawn(enemy, "Warrior", large);
		Spawn(enemy, "Warrior", large);
		ai.tileKnowledge.activeTiles.UnionWith([small, large]);
		await LandWarAI.Execute(ai);
		Assert.Same(target, reserve.location);
	}

	[Fact]
	public async Task ReliefChoosesTroopsThatCanArriveThisTurn() {
		War();
		var plains = game.terrainTypes.First(t => t.Key == "plains");
		foreach (var tile in target.GetTilesWithinRankDistance(3)) {
			tile.baseTerrainType = tile.overlayTerrainType = plains;
			tile.overlays.Clear();
			ai.tileKnowledge.knownTiles.Add(tile);
		}
		CityInteractions.BuildCity(target, ai, "Capital");
		Spawn(ai, "Spearman", target);
		var rear = front.neighbors.Values.First(t => t.DistanceTo(target) == 2);
		var far = rear.neighbors.Values.First(t => t.DistanceTo(target) == 3 && t.RankDistanceTo(target) == 3);
		var slow = Spawn(ai, "Spearman", rear);
		var fast = Spawn(ai, "Horseman", far);
		fast.unitType.movement = 4;
		fast.movementPoints.reset(4);
		var raid = target.neighbors.Values.First(t => t.DistanceTo(rear) > 2);
		Spawn(enemy, "Warrior", raid);
		ai.tileKnowledge.activeTiles.Add(raid);
		await LandWarAI.Execute(ai);
		Assert.Same(target, fast.location);
		Assert.Same(rear, slow.location);
	}

	[Fact]
	public async Task IsolatedHealthyScoutEscapesTwoStrongerAttackers() {
		War();
		game.healRateInNeutralField = 1;
		var scout = Spawn(ai, "Warrior", target);
		Spawn(enemy, "Swordsman", front);
		Spawn(enemy, "Swordsman", front);
		ai.tileKnowledge.knownTiles.UnionWith(target.neighbors.Values);
		ai.tileKnowledge.activeTiles.Add(front);
		await LandWarAI.Execute(ai);
		Assert.True(scout.location.DistanceTo(front) > 1);
		Assert.False(scout.hasAttackedThisTurn);
	}

	[Fact]
	public void VisibleCapitalSiegeReopensNegotiationsWithThatOpponent() {
		War();
		CityInteractions.BuildCity(target, ai, "Capital");
		ai.playerRelationships[enemy.id].startedCurrentWar = true;
		Spawn(enemy, "Swordsman", front);
		var rear = target.neighbors.Values.First(t => t.DistanceTo(front) == 2);
		for (int i = 0; i < 4; i++) Spawn(ai, "Spearman", rear);
		ai.tileKnowledge.activeTiles.Remove(front);
		Assert.Null(PeaceTalks.Price(ai, enemy, game));
		ai.tileKnowledge.activeTiles.Add(front);
		Assert.True(PeaceTalks.Price(ai, enemy, game) < 0);
		Spawn(ai, "Spearman", target);
		Spawn(ai, "Spearman", target);
		Assert.Null(PeaceTalks.Price(ai, enemy, game));
	}

	[Fact]
	public void ExposedEmptyCapitalPrioritizesALocalDefender() {
		War();
		var capital = CityInteractions.BuildCity(target, ai, "Capital");
		var warrior = game.unitPrototypes.First(p => p.name == "Warrior");
		Spawn(enemy, "Warrior", front);
		ai.tileKnowledge.activeTiles.Remove(front);
		var hidden = ChooseProducible.Score(capital, ai, warrior);
		ai.tileKnowledge.activeTiles.Add(front);
		Assert.True(ChooseProducible.Score(capital, ai, warrior) > hidden);
		Assert.True(ChooseProducible.Choose(capital, ai) is UnitPrototype u && u.IsLandUnit() && u.defense > 0);
	}

	[Fact]
	public async Task ABlockedWheeledReserveDoesNotStrandTheInfantry() {
		CityInteractions.BuildCity(front, ai, "Home");
		CityInteractions.BuildCity(target, ai, "Empty");
		ai.government.militaryPoliceLimit = 2;
		var strongest = Spawn(ai, "Spearman", front);
		var cheap = Spawn(ai, "Warrior", front);
		var infantry = Spawn(ai, "Swordsman", front);
		Assert.True(GarrisonAI.Regular(infantry.unitType));
		foreach (var guard in new[] { strongest, cheap, infantry }) guard.Fortify();
		cheap.unitType.flags.Add(SaveUnitPrototype.Flag.Wheeled);
		target.overlayTerrainType = new TerrainType { Key = "pass" };
		target.overlayTerrainType.impassableTo[SaveUnitPrototype.Flag.Wheeled] = [];
		Assert.False(cheap.CanEnterPeacefully(target));
		Assert.True(infantry.CanEnterPeacefully(target));
		GarrisonAI.Reinforce(ai, []);
		Assert.Same(infantry, Assert.Single(front.unitsOnTile, u => u.currentAI is DefenderAI));
		Assert.True(cheap.isFortified);
		Assert.True(strongest.isFortified);
		await infantry.currentAI.PlayTurn(ai, infantry);
		Assert.Same(target, infantry.location);
	}

	[Fact]
	public async Task PeacefulReserveMovesOnceAndLeavesBestDefenderAtHome() {
		CityInteractions.BuildCity(front, ai, "Home");
		CityInteractions.BuildCity(target, ai, "Empty");
		ai.government.militaryPoliceLimit = 2;
		var strongest = Spawn(ai, "Spearman", front);
		var first = Spawn(ai, "Warrior", front);
		var second = Spawn(ai, "Warrior", front);
		var third = Spawn(ai, "Warrior", front);
		foreach (var guard in new[] { strongest, first, second, third }) guard.Fortify();
		GarrisonAI.Reinforce(ai, []);
		GarrisonAI.Reinforce(ai, []);
		var relief = Assert.Single(front.unitsOnTile, u => u.currentAI is DefenderAI);
		Assert.NotSame(strongest, relief);
		Assert.False(relief.isFortified);
		await relief.currentAI.PlayTurn(ai, relief);
		Assert.Same(target, relief.location);
		Assert.Equal(3, front.unitsOnTile.Count(u => u.isFortified));
	}

	[Fact]
	public void ReserveKeepsPoliceAndRespectsOtherAssignments() {
		CityInteractions.BuildCity(front, ai, "Home");
		CityInteractions.BuildCity(target, ai, "Empty");
		ai.government.militaryPoliceLimit = 3;
		var guards = Enumerable.Range(0, 3).Select(_ => Spawn(ai, "Warrior", front)).ToList();
		foreach (var guard in guards) guard.Fortify();
		GarrisonAI.Reinforce(ai, []);
		Assert.All(guards, u => Assert.True(u.isFortified));
		ai.government.militaryPoliceLimit = 1;
		GarrisonAI.Reinforce(ai, [guards[0]]);
		Assert.All(guards, u => Assert.True(u.isFortified));
		War();
		GarrisonAI.Reinforce(ai, []);
		Assert.All(guards, u => Assert.True(u.isFortified));
	}

	[Fact]
	public void FullGarrisonStillWantsBetterTroopsAndProtectsUnrest() {
		var city = CityInteractions.BuildCity(front, ai, "Home");
		ai.government.militaryPoliceLimit = 2;
		var warrior = Spawn(ai, "Warrior", front).unitType;
		Spawn(ai, "Warrior", front);
		Spawn(ai, "Warrior", front);
		Assert.True(GarrisonAI.Redundant(city, warrior));
		Assert.False(GarrisonAI.Redundant(city, game.unitPrototypes.Single(t => t.name == "Spearman")));
		city.isInCivilDisorder = true;
		Assert.False(GarrisonAI.Redundant(city, warrior));
	}

	private MapUnit Spawn(Player owner, string name, Tile tile) {
		game.SpawnUnit(owner, game.unitPrototypes.First(p => p.name == name), tile);
		MapUnit unit = owner.units.Last();
		unit.hitPointsRemaining = unit.maxHitPoints;
		unit.OnBeginTurn();
		owner.tileKnowledge.AddTileToKnown(tile, recomputeActiveTiles: true);
		return unit;
	}

	[Theory]
	[InlineData(true, true, true)]
	[InlineData(false, true, false)]
	[InlineData(true, false, false)]
	public async Task JoinsOnlyVisibleSiegesByFormalAllies(bool allied, bool visible, bool join) {
		War();
		var partner = game.players.First(p => p != ai && !p.isHuman && !p.isBarbarians && !p.defeated);
		ai.EnsureRelationshipExists(partner);
		partner.EnsureRelationshipExists(enemy);
		if (allied) {
			Treaties.Sign(game, ai, partner, new TradeOffer { allianceAgainst = enemy });
		} else {
			partner.DeclareWarOn(enemy, game.turn);
		}
		var alternative = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		CityInteractions.BuildCity(alternative, enemy, "Open");
		CityInteractions.BuildCity(target, enemy, "Under siege");
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var flank = target.neighbors.Values.First(t => t.DistanceTo(alternative) > 1 && t != front);
		Spawn(partner, "Swordsman", flank);
		var soldier = Spawn(ai, "Swordsman", front);
		if (visible) {
			ai.tileKnowledge.activeTiles.Add(flank);
		} else {
			ai.tileKnowledge.activeTiles.Remove(flank);
		}
		C7GameData.GameData.rng = new FixedRandom(0);
		await LandWarAI.Execute(ai);
		Assert.Same(join ? target : alternative, soldier.location);
	}

	[Theory]
	[InlineData("coordinated")]
	[InlineData("hidden")]
	[InlineData("no treaty")]
	[InlineData("other objective")]
	[InlineData("wounded")]
	[InlineData("bad odds")]
	public async Task JointSiegeOnlyOpensAFavorableFightWithVisibleSupport(string state) {
		War();
		var ally = game.players.First(p => p != ai && !p.isHuman && !p.isBarbarians && !p.defeated);
		ai.EnsureRelationshipExists(ally);
		ally.EnsureRelationshipExists(enemy);
		if (state == "no treaty") ally.DeclareWarOn(enemy, game.turn);
		else Treaties.Sign(game, ai, ally, new TradeOffer { allianceAgainst = enemy });
		var city = CityInteractions.BuildCity(target, enemy, "Fortress");
		var flank = target.neighbors.Values.First(t => t != front);
		var reserve = Spawn(ally, "Tank", flank);
		if (state == "wounded") reserve.hitPointsRemaining = 1;
		var attacker = Spawn(ai, state == "bad odds" ? "Warrior" : "Tank", front);
		var defenders = Enumerable.Range(0, 2).Select(_ => Spawn(enemy, "Spearman", target)).ToList();
		ai.campaign = new CampaignPlan(enemy.id, city.id, city.id, game.turn, false, true);
		if (state != "other objective") ally.campaign = ai.campaign;
		ai.tileKnowledge.activeTiles.Add(target);
		if (state == "hidden") ai.tileKnowledge.activeTiles.Remove(flank);
		else ai.tileKnowledge.activeTiles.Add(flank);
		// Keep one attack order, even for the tank.
		attacker.movementPoints.reset(1);
		C7GameData.GameData.rng = new FixedRandom(0);
		var moves = reserve.movementPoints.remaining;
		await LandWarAI.Assault(ai, target, [attacker]);
		Assert.Equal(state == "coordinated" ? 1 : 2, defenders.Count(game.mapUnits.Contains));
		Assert.Same(enemy, city.owner);
		Assert.Same(flank, reserve.location);
		Assert.Equal(moves, reserve.movementPoints.remaining);
	}

	[Fact]
	public async Task TwoOpenFrontsReceiveSeparateAssaultsAndOccupationGuards() {
		War();
		var other = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		var west = CityInteractions.BuildCity(target, enemy, "West");
		var east = CityInteractions.BuildCity(other, enemy, "East");
		foreach (var city in new[] { west, east })
			city.perPlayerCulture[enemy] = city.perPlayerCulture[ai] = 10; // Worth keeping.
		var soldiers = Enumerable.Range(0, 4).Select(_ => Spawn(ai, "Swordsman", front)).ToList();
		await LandWarAI.Execute(ai);
		Assert.Same(ai, west.owner);
		Assert.Same(ai, east.owner);
		Assert.Equal(2, soldiers.Count(u => u.location == target));
		Assert.Equal(2, soldiers.Count(u => u.location == other));
	}

	[Fact]
	public async Task ConcentratesEnoughOrdersOnTheCampaignBeforeTakingASecondTown() {
		War();
		var other = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		var city = CityInteractions.BuildCity(target, enemy, "Objective");
		CityInteractions.BuildCity(other, enemy, "Open");
		city.perPlayerCulture[enemy] = city.perPlayerCulture[ai] = 10; // Worth keeping.
		ai.campaign = new(enemy.id, city.id, city.id, game.turn, false, true);
		for (int i = 0; i < 2; i++) Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var soldiers = Enumerable.Range(0, 4).Select(_ => Spawn(ai, "Swordsman", front)).ToList();
		C7GameData.GameData.rng = new FixedRandom(0);
		await LandWarAI.Execute(ai);
		Assert.Same(ai, city.owner);
		Assert.NotSame(enemy, other.cityAtTile?.owner);
		Assert.Equal(2, soldiers.Count(u => u.hasAttackedThisTurn));
		Assert.Contains(soldiers, u => u.location == other);
	}

	[Fact]
	public async Task BypassesNearbyStackWhenOnlyTheSecondCityCanBeTaken() {
		War();
		var other = target.GetTilesWithinRankDistance(3).First(t => t.DistanceTo(front) >= 3 && t.IsAllowCities());
		CityInteractions.BuildCity(target, enemy, "Stack");
		CityInteractions.BuildCity(other, enemy, "Opening");
		for (int i = 0; i < 2; i++) Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var attacker = Spawn(ai, "Swordsman", front);
		ai.tileKnowledge.AddTilesToKnown(target.GetTilesWithinRankDistance(3), false);
		ai.tileKnowledge.activeTiles.Add(other);
		await LandWarAI.Execute(ai);
		Assert.NotSame(front, attacker.location);
		Assert.True(attacker.location.DistanceTo(other) < front.DistanceTo(other));
		Assert.False(attacker.hasAttackedThisTurn);
	}

	[Fact]
	public async Task WoundedUnitWithdrawsToCityAndRestsWithoutSpendingMoves() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Spearman", target);
		var home = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		CityInteractions.BuildCity(home, ai, "Hospital");
		Spawn(ai, "Spearman", home);
		var wounded = Spawn(ai, "Swordsman", front);
		wounded.hitPointsRemaining = 1;

		Assert.Contains(wounded, await LandWarAI.Execute(ai));
		Assert.Same(home, wounded.location);
		Assert.False(wounded.hasAttackedThisTurn);
		wounded.OnBeginTurn();
		Assert.Contains(wounded, await LandWarAI.Execute(ai));
		Assert.True(wounded.isFortified);
		Assert.Equal(wounded.MaxMovementPoints(), wounded.movementPoints.remaining);
		wounded.OnBeginTurn();
		Assert.True(wounded.hitPointsRemaining > 1);
	}

	[Fact]
	public async Task WoundedUnitWithdrawsBeyondReachOfVisibleMobileRaider() {
		War();
		game.healRateInNeutralField = 1;
		var wounded = Spawn(ai, "Swordsman", front);
		wounded.hitPointsRemaining = 1;
		PlaceRaider(front, 4, true);
		var raider = enemy.units.Last();

		await LandWarAI.Execute(ai);
		Assert.True(wounded.location.DistanceTo(raider.location) > 2);
		Assert.True(wounded.HealRateAt(wounded.location) > 0);
		Assert.False(wounded.hasAttackedThisTurn);
	}

	[Theory]
	[InlineData(4, true)]
	[InlineData(1, false)]
	public async Task RetreatPrefersFriendlyCityOnlyWhenReachableThisTurn(int moves, bool reachesCity) {
		War();
		var home = target.GetTilesWithinRankDistance(3).First(t => t.DistanceTo(target) == 3
			&& t.DistanceTo(front) == 2 && t.IsAllowCities());
		CityInteractions.BuildCity(home, ai, "Hospital");
		Spawn(ai, "Spearman", home);
		Spawn(enemy, "Warrior", target);
		var wounded = Spawn(ai, "Swordsman", front);
		wounded.unitType.movement = 4;
		wounded.movementPoints.reset(moves);
		wounded.hitPointsRemaining = 1;
		game.healRateInFriendlyField = game.healRateInNeutralField = 1;
		game.healRateInCity = 2;

		await LandWarAI.Execute(ai);
		Assert.Equal(reachesCity, wounded.location == home);
		Assert.Equal(reachesCity ? 2 : 1, wounded.location.DistanceTo(front));
		Assert.True(wounded.location.DistanceTo(target) > 1);
		Assert.False(wounded.hasAttackedThisTurn);
	}

	[Fact]
	public async Task WoundedUnitLeavesHostileTerritoryEvenWithoutAVisibleDefender() {
		War();
		CityInteractions.BuildCity(target, enemy, "Empty");
		var wounded = Spawn(ai, "Swordsman", front);
		wounded.hitPointsRemaining = 1;
		game.healRateInHostileField = 0;
		game.healRateInNeutralField = 1;
		Assert.Equal(0, wounded.HealRateAt(front));
		await LandWarAI.Execute(ai);
		Assert.True(wounded.HealRateAt(wounded.location) > 0);
		Assert.Same(enemy, target.cityAtTile.owner);
	}

	[Fact]
	public async Task SurroundedWoundedUnitHoldsInsteadOfAttackingThroughTheEnemy() {
		War();
		var wounded = Spawn(ai, "Swordsman", target);
		wounded.hitPointsRemaining = 1;
		foreach (var tile in target.neighbors.Values) {
			Spawn(enemy, "Warrior", tile);
		}
		Assert.Contains(wounded, await LandWarAI.Execute(ai));
		Assert.Same(target, wounded.location);
		Assert.True(wounded.isFortified);
		Assert.False(wounded.hasAttackedThisTurn);
	}

	[Fact]
	public async Task MobileThreatDrawsReinforcementsFromBeyondTwoTiles() {
		War();
		CityInteractions.BuildCity(target, ai, "Border");
		Spawn(ai, "Spearman", target);
		var raider = Spawn(enemy, "Warrior", target.GetTilesWithinRankDistance(3).First(t => t.DistanceTo(target) == 3));
		raider.unitType.movement = 3;
		var reserve = Spawn(ai, "Spearman", front);
		ai.tileKnowledge.activeTiles.Add(raider.location);
		await LandWarAI.Execute(ai);
		Assert.Same(target, reserve.location);
	}

	[Fact]
	public async Task ReserveCanFreeTheOnlyFieldThatFeedsReturningCitizens() {
		War();
		var city = CityInteractions.BuildCity(target, ai, "Border");
		city.lastConquestTurn = game.turn;
		ai.PersonalDifficulty(game).MilitaryLaw = 1;
		foreach (var tile in city.GetWorkableTiles()) {
			tile.Resource = Resource.NONE;
			tile.overlays.Clear();
			tile.baseTerrainType = tile.overlayTerrainType = game.terrainTypes.First(t => t.Key == "desert");
		}
		var raids = target.neighbors.Values.Intersect(front.neighbors.Values)
			.OrderBy(t => t.XCoordinate).ThenBy(t => t.YCoordinate).ToList();
		var field = raids.Last();
		field.baseTerrainType = field.overlayTerrainType = game.terrainTypes.First(t => t.Key == "grassland");
		var returning = new CityResident { nationality = ai.civilization, city = city,
			citizenType = game.citizenTypes.First(t => t.IsDefaultCitizen) };
		city.AddCitizen(returning);
		foreach (var resident in city.residents) Resistance.StartResisting(resident);
		Spawn(enemy, "Warrior", raids.First()).hitPointsRemaining = 1;
		Spawn(enemy, "Warrior", field).hitPointsRemaining = 1;
		var reserve = Spawn(ai, "Swordsman", front);
		for (int i = 0; i < 3; i++) Spawn(ai, "Spearman", target);
		ai.tileKnowledge.AddTilesToKnown(raids, true);
		Assert.False(LandWarAI.FreesFood(ai, raids.First()));
		Assert.True(LandWarAI.FreesFood(ai, field));
		ai.PersonalDifficulty(game).MilitaryLaw = 0;
		Assert.False(LandWarAI.FreesFood(ai, field));
		ai.PersonalDifficulty(game).MilitaryLaw = 1;
		city.lastConquestTurn = game.turn - 11;
		Assert.False(LandWarAI.FreesFood(ai, field));
		city.lastConquestTurn = game.turn;
		city.foodStored = 2;
		Assert.False(LandWarAI.FreesFood(ai, field));
		city.foodStored = 0;
		C7GameData.GameData.rng = new FixedRandom(0);
		await LandWarAI.Execute(ai);
		Assert.Same(field, reserve.location);
		Assert.True(MapUnit.HasHostileUnits(raids.First(), ai));
		Resistance.QuellResisters(city, game);
		Assert.Equal(0, city.ResisterCount());
		Assert.Equal(0, city.FoodGrowthPerTurn());
		city.HandleCityGrowth(game);
		Assert.Equal(2, city.residents.Count);
	}

	[Fact]
	public async Task InterceptsVisibleRaidBeforeAdvancingOnAnEmptyTown() {
		War();
		var town = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		CityInteractions.BuildCity(town, enemy, "Empty");
		var raider = Spawn(enemy, "Warrior", target);
		raider.hitPointsRemaining = 1;
		var attacker = Spawn(ai, "Swordsman", front);
		C7GameData.GameData.rng = new FixedRandom(0);
		await LandWarAI.Execute(ai);
		Assert.True(attacker.hasAttackedThisTurn);
		Assert.Same(target, attacker.location);
		Assert.Same(enemy, town.cityAtTile.owner);
	}

	[Fact]
	public async Task DoesNotCommitASecondWaveAfterLosingTheFirstWithoutInflictingDamage() {
		War();
		var defender = Spawn(enemy, "Spearman", target);
		defender.Fortify();
		var soldiers = Enumerable.Range(0, 6).Select(_ => Spawn(ai, "Warrior", front)).ToList();
		C7GameData.GameData.rng = new FixedRandom(0.999);
		double defense = LandWarAI.Resistance(ai, target, soldiers[0]);
		Assert.True(defense > LandWarAI.Attack(soldiers[0]) && defense <= soldiers.Sum(LandWarAI.Attack));
		await LandWarAI.Execute(ai);
		Assert.Contains(soldiers, s => s.hasAttackedThisTurn);
		Assert.Contains(soldiers, s => s.isFortified && !s.hasAttackedThisTurn);
		Assert.Equal(defender.maxHitPoints, defender.hitPointsRemaining);
	}

	[Theory]
	[InlineData("Tank", 2, 2, true)]
	[InlineData("Tank", 1, 2, false)]
	[InlineData("Modern Armor", 3, 3, true)]
	[InlineData("Cavalry", 3, 2, false)]
	public async Task BlitzAssaultUsesOnlyRemainingAttacks(string type, int movement, int defenders, bool capture) {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort").perPlayerCulture[enemy] = 10;
		for (int i = 0; i < defenders; ++i) {
			Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		}
		var attacker = Spawn(ai, type, front);
		attacker.movementPoints.reset(movement);
		C7GameData.GameData.rng = new FixedRandom(0);

		await LandWarAI.Execute(ai);
		Assert.Equal(capture, attacker.hasAttackedThisTurn);
		Assert.Same(capture ? target : front, attacker.location);
		Assert.Same(capture ? ai : enemy, target.cityAtTile.owner);
	}

	[Fact]
	public async Task InfantryHandlesWeakRaidWhileTankStormsTheCity() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var flank = front.neighbors.Values.First(t => t.DistanceTo(target) == 2);
		Spawn(enemy, "Warrior", flank).hitPointsRemaining = 1;
		var tank = Spawn(ai, "Tank", front);
		var infantry = Spawn(ai, "Swordsman", front);
		C7GameData.GameData.rng = new FixedRandom(0);
		await LandWarAI.Execute(ai);
		Assert.Same(flank, infantry.location);
		Assert.Same(target, tank.location);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LoneAttackerCannotClearTwoWeakCityDefenders(bool individualOrder) {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var soldier = Spawn(ai, "Swordsman", front);
		Assert.True(LandWarAI.Attack(soldier) > LandWarAI.Resistance(ai, target, soldier));
		C7GameData.GameData.rng = new FixedRandom(0);

		if (individualOrder) {
			var order = new CombatAIData { destination = target, path = new TilePath(target, new(new[] { target })) };
			C7GameData.UnitAI combat = new CombatAI(order);
			await combat.PlayTurn(ai, soldier);
		} else {
			await LandWarAI.Execute(ai);
			Assert.True(soldier.isFortified);
		}
		Assert.False(soldier.hasAttackedThisTurn);
		Assert.Equal(2, target.unitsOnTile.Count);
	}

	[Fact]
	public async Task FailedFirstAttackLeavesTooFewOrdersToTakeTheCity() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var first = Spawn(ai, "Swordsman", front);
		var reserve = Spawn(ai, "Swordsman", front);
		C7GameData.GameData.rng = new FixedRandom(0.999);
		await LandWarAI.Execute(ai);
		Assert.True(first.hasAttackedThisTurn);
		Assert.True(LandWarAI.Attack(reserve) > LandWarAI.Resistance(ai, target, reserve));
		Assert.False(reserve.hasAttackedThisTurn);
		Assert.True(reserve.isFortified);
	}

	[Fact]
	public async Task WaitsForTheSecondAttackNeededToClearTwoWeakDefenders() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var first = Spawn(ai, "Swordsman", front);
		var second = Spawn(ai, "Swordsman", front.neighbors.Values.First(t => t.DistanceTo(target) == 2));
		Assert.True(LandWarAI.Attack(first) > LandWarAI.Resistance(ai, target, first));
		await LandWarAI.Execute(ai);
		Assert.False(first.hasAttackedThisTurn);
		Assert.True(first.isFortified);
		Assert.Equal(1, second.location.DistanceTo(target));

		first.OnBeginTurn();
		second.OnBeginTurn();
		C7GameData.GameData.rng = new FixedRandom(0);
		await LandWarAI.Execute(ai);
		Assert.True(first.hasAttackedThisTurn);
		Assert.True(second.hasAttackedThisTurn);
		Assert.NotSame(enemy, target.cityAtTile?.owner);
	}

	[Fact]
	public async Task DoesNotCounterattackAnUnseenStack() {
		War();
		Spawn(enemy, "Warrior", target);
		var soldier = Spawn(ai, "Swordsman", front);
		ai.tileKnowledge.activeTiles.Remove(target);
		Assert.DoesNotContain(soldier, await LandWarAI.Execute(ai));
		Assert.False(soldier.hasAttackedThisTurn);
	}

	[Fact]
	public async Task IndividualOrdersCannotSendALoneUnitIntoAStrongerFieldArmy() {
		War();
		Spawn(enemy, "Spearman", target).Fortify();
		var soldier = Spawn(ai, "Warrior", front);
		var order = new CombatAIData { destination = target, path = new TilePath(target, new(new[] { target })) };
		C7GameData.UnitAI combat = new CombatAI(order);
		Assert.Equal(C7GameData.UnitAI.Result.Done, await combat.PlayTurn(ai, soldier));
		Assert.False(soldier.hasAttackedThisTurn);
	}

	[Fact]
	public async Task BypassesAnOverwhelmingFieldStackToBreakIntoTheTown() {
		War();
		CityInteractions.BuildCity(target, enemy, "Opening");
		var flank = front.neighbors.Values.First(t => t.DistanceTo(target) == 2);
		var fort = Spawn(enemy, "Infantry", flank);
		var soldier = Spawn(ai, "Swordsman", front);
		Assert.True(LandWarAI.Resistance(ai, flank, soldier) > LandWarAI.Attack(soldier));
		await LandWarAI.Execute(ai);
		Assert.Same(target, soldier.location);
		Assert.False(soldier.hasAttackedThisTurn);
		Assert.Equal(fort.maxHitPoints, fort.hitPointsRemaining);
	}

	[Fact]
	public async Task ApproachingColumnChoosesTheDryBankBeforeAnAssault() {
		War();
		CityInteractions.BuildCity(target, enemy, "River");
		var north = target.neighbors[TileDirection.NORTH];
		var rear = north.neighbors[TileDirection.NORTHEAST];
		var dry = target.neighbors[TileDirection.NORTHEAST];
		target.riverNorth = true;
		target.riverNortheast = false;
		var plain = game.map.tiles.First(t => t.IsLand() && t.IsFlatLand() && t.IsAllowCities()).baseTerrainType;
		foreach (var tile in new[] { north, rear, dry }) {
			tile.baseTerrainType = tile.overlayTerrainType = plain;
			tile.continent = target.continent;
		}
		var soldier = Spawn(ai, "Swordsman", rear);
		ai.tileKnowledge.AddTileToKnown(target, true);
		ai.tileKnowledge.activeTiles.Add(target);
		await LandWarAI.Execute(ai);
		Assert.Same(dry, soldier.location);
		Assert.False(soldier.hasAttackedThisTurn);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task StalledSiegeCoversVisibleRoadInPairsAndKeepsOriginalPosition(bool visible) {
		War();
		CityInteractions.BuildCity(target, enemy, "Fortress");
		for (int i = 0; i < 5; i++) Spawn(enemy, "Infantry", target);
		var soldiers = Enumerable.Range(0, 4).Select(_ => Spawn(ai, "Swordsman", front)).ToList();
		var road = front.neighbors.Values.First(t => t.DistanceTo(target) == 1 && !t.HasGoodyHut());
		road.overlays.Add(game.Terraforms.First(t => t.ProvidesRoad()).Improvement);
		if (!visible) ai.tileKnowledge.activeTiles.Remove(road);
		await LandWarAI.Execute(ai);
		Assert.Equal(visible ? 2 : 0, soldiers.Count(u => u.location == road));
		Assert.True(soldiers.Count(u => u.location == front) >= 2);
		Assert.All(soldiers, u => Assert.False(u.hasAttackedThisTurn));
		Assert.All(soldiers.GroupBy(u => u.location), stack => Assert.True(stack.Count() >= 2));
	}

	[Fact]
	public async Task SiegeUsesActualOddsWhenTheStrongerAttackerMustCrossARiver() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort").perPlayerCulture[enemy] = 10;
		target.riverNorth = true;
		target.riverSouth = false;
		var across = Spawn(ai, "Swordsman", target.neighbors[TileDirection.NORTH]);
		var dry = Spawn(ai, "Warrior", target.neighbors[TileDirection.SOUTH]);
		var guard = Spawn(enemy, "Spearman", target);
		across.unitType.attack = 11;
		dry.unitType.attack = 10;
		guard.unitType.defense = 8;
		Assert.True(LandWarAI.Attack(across) > LandWarAI.Attack(dry));
		Assert.True(dry.PreviewAttack(target)?.WinChance > across.PreviewAttack(target)?.WinChance);
		C7GameData.GameData.rng = new FixedRandom(0);
		await LandWarAI.Execute(ai);
		Assert.True(dry.hasAttackedThisTurn);
		Assert.False(across.hasAttackedThisTurn);
	}

	[Fact]
	public async Task PrefersAnEqualAttackerOnTheSafeSideOfTheRiver() {
		War();
		CityInteractions.BuildCity(target, enemy, "Empty");
		target.riverNorth = true;
		target.riverSouth = false;
		var across = Spawn(ai, "Swordsman", target.neighbors[TileDirection.NORTH]);
		var dry = Spawn(ai, "Swordsman", target.neighbors[TileDirection.SOUTH]);
		await LandWarAI.Execute(ai);
		Assert.Same(target, dry.location);
		Assert.False(across.hasAttackedThisTurn);
	}

	[Fact]
	public async Task KeepsAnEscortWithTheBatteryWhileTheAttackGoesIn() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var attacker = Spawn(ai, "Swordsman", front);
		var gun = Spawn(ai, "Catapult", front);
		var escort = Spawn(ai, "Spearman", front.neighbors.Values.First(t => t.DistanceTo(target) == 2));
		C7GameData.GameData.rng = new FixedRandom(0);
		var assigned = await LandWarAI.Execute(ai);
		Assert.Contains(escort, assigned);
		Assert.Same(gun.location, escort.location);
		Assert.Same(target, attacker.location);
	}

	[Fact]
	public async Task NewlyArrivedTroopsCoverTheGunSoFreshTroopsCanAttack() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var rear = front.neighbors.Values.First(t => t.DistanceTo(target) == 2
			&& t.neighbors.Values.Count(n => n.DistanceTo(target) == 1) == 1);
		var attacker = Spawn(ai, "Swordsman", front);
		var gun = Spawn(ai, "Catapult", front);
		var escort = Spawn(ai, "Swordsman", rear);
		C7GameData.GameData.rng = new FixedRandom(0);

		await LandWarAI.Execute(ai);
		Assert.Same(gun.location, escort.location);
		Assert.Same(target, attacker.location);
	}

	[Fact]
	public async Task EscortStaysWithSpentGunInsteadOfMarchingAwayFromARaider() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		var rear = front.neighbors.Values.First(t => t.DistanceTo(target) == 2);
		var gun = Spawn(ai, "Catapult", rear);
		gun.movementPoints.onConsumeAll();
		var escort = Spawn(ai, "Swordsman", rear);
		ai.tileKnowledge.AddTileToKnown(target, true);
		PlaceRaider(rear, 4, true);

		await LandWarAI.Execute(ai);
		Assert.Same(gun.location, escort.location);
		Assert.True(escort.isFortified);
	}

	private void PlaceRaider(Tile position, int movement, bool visible) {
		var origin = target.GetTilesWithinRankDistance(3).First(t => t.DistanceTo(position) == 2 && t.DistanceTo(target) == 3);
		var via = position.neighbors.Values.First(t => t.DistanceTo(origin) == 1 && t.IsLand());
		var raider = Spawn(enemy, "Warrior", origin);
		raider.unitType.movement = movement;
		ai.tileKnowledge.AddTileToKnown(via, true);
		if (visible) {
			ai.tileKnowledge.activeTiles.Add(origin);
		} else {
			ai.tileKnowledge.activeTiles.Remove(origin);
		}
	}

	[Theory]
	[InlineData(4, true, true)]
	[InlineData(1, true, false)]
	[InlineData(4, false, false)]
	public async Task EscortOnlyStaysForVisibleRaiderWithEnoughMovement(int movement, bool visible, bool danger) {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(ai, "Catapult", front);
		var escort = Spawn(ai, "Swordsman", front);
		PlaceRaider(front, movement, visible);
		await LandWarAI.Execute(ai);
		Assert.Same(danger ? front : target, escort.location);
	}

	[Fact]
	public async Task LastEscortDoesNotAbandonArtilleryUnderThreat() {
		War();
		Spawn(enemy, "Warrior", target).hitPointsRemaining = 1;
		var gun = Spawn(ai, "Catapult", front);
		var escort = Spawn(ai, "Swordsman", front);
		await LandWarAI.Execute(ai);
		Assert.Same(gun.location, escort.location);
		Assert.True(escort.isFortified);
		Assert.False(escort.hasAttackedThisTurn);
	}

	[Fact]
	public async Task DefendsThreatenedCityWithoutStrippingAnotherGarrison() {
		War();
		CityInteractions.BuildCity(target, ai, "Border");
		Tile rear = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		CityInteractions.BuildCity(rear, ai, "Rear");
		MapUnit lastGuard = Spawn(ai, "Spearman", rear);
		MapUnit guard = Spawn(ai, "Spearman", target);
		MapUnit reserve = Spawn(ai, "Spearman", front);
		reserve.Fortify();
		Spawn(enemy, "Warrior", target.neighbors.Values.First(t => t != front));

		var assigned = await LandWarAI.Execute(ai);
		Assert.Contains(lastGuard, assigned);
		Assert.Same(rear, lastGuard.location);
		Assert.Same(target, guard.location);
		Assert.Same(target, reserve.location);
	}

	[Fact]
	public async Task WaitsForReinforcementsThenAttacksAsAGroup() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Spearman", target).Fortify();
		var first = Spawn(ai, "Warrior", front);
		Assert.Contains(first, await LandWarAI.Execute(ai));
		Assert.False(first.hasAttackedThisTurn);
		Assert.Same(front, first.location);

		first.OnBeginTurn();
		var reinforcements = Enumerable.Range(0, 4).Select(_ => Spawn(ai, "Swordsman", front)).ToList();
		var assigned = await LandWarAI.Execute(ai);
		Assert.All(reinforcements, u => Assert.Contains(u, assigned));
		Assert.Contains(reinforcements, u => u.hasAttackedThisTurn);
	}

	private City OccupiedTown(int population) {
		var town = CityInteractions.BuildCity(target, enemy, "Border");
		// Our own culture keeps every citizen, and the AI from razing the town.
		town.perPlayerCulture[enemy] = town.perPlayerCulture[ai] = 10;
		while (town.residents.Count < population) {
			var resident = new CityResident {
				nationality = enemy.civilization, city = town,
				citizenType = game.citizenTypes.First(t => t.IsDefaultCitizen)
			};
			town.AddCitizen(resident);
			CityTileAssignmentAI.AssignNewCitizenToTile(game, resident);
		}
		return town;
	}

	[Theory]
	[InlineData(1, 4)]
	[InlineData(2, 2)]
	public async Task OccupationScalesWithResistanceAndReleasesTroopsAfterOrderReturns(int rate, int guards) {
		War();
		ai.PersonalDifficulty(game).MilitaryLaw = rate;
		var town = OccupiedTown(4);
		C7GameData.GameData.rng = new FixedRandom(0);
		var force = Enumerable.Range(0, 6).Select(_ => Spawn(ai, "Swordsman", front)).ToList();
		await LandWarAI.Execute(ai);
		Assert.Same(ai, town.owner);
		Assert.Equal(4, town.ResisterCount());
		Assert.Equal(guards, force.Count(u => u.location == target));
		foreach (var troop in force) troop.OnBeginTurn();
		var holding = await LandWarAI.Execute(ai);
		Assert.Equal(guards, force.Count(u => holding.Contains(u) && u.location == target));
		C7GameData.GameData.rng = new FixedRandom(0.999);
		Resistance.QuellResisters(town, game);
		Assert.Equal(0, town.ResisterCount());
		foreach (var troop in force) troop.OnBeginTurn();
		var released = await LandWarAI.Execute(ai);
		Assert.Single(force, u => released.Contains(u) && u.location == target);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[InlineData(false, 0)]
	public async Task OccupationCallsForPoliceToFeedTheNextWorkforce(bool resisting, int content = 1) {
		War();
		var city = CityInteractions.BuildCity(target, ai, "Border");
		city.lastConquestTurn = game.turn - 1;
		ai.PersonalDifficulty(game).MilitaryLaw = 1;
		ai.PersonalDifficulty(game).NumberOfCitizensBornContent = content;
		ai.luxuryRate = 0;
		ai.government.militaryPoliceLimit = 3;
		var fields = city.GetWorkableTiles();
		foreach (var tile in fields) {
			tile.Resource = Resource.NONE;
			tile.overlays.Clear();
			var terrain = tile == fields[2] ? "grassland" : "plains";
			tile.baseTerrainType = tile.overlayTerrainType = game.terrainTypes.First(t => t.Key == terrain);
		}
		var farmer = city.residents.Single();
		if (farmer.tileWorked != Tile.NONE) farmer.tileWorked.personWorkingTile = null;
		farmer.tileWorked = fields[0];
		fields[0].personWorkingTile = farmer;
		var second = new CityResident { city = city, nationality = ai.civilization,
			citizenType = farmer.citizenType, tileWorked = fields[1] };
		city.AddCitizen(second);
		fields[1].personWorkingTile = second;
		var third = new CityResident { city = city, nationality = ai.civilization,
			citizenType = resisting ? farmer.citizenType : ai.GetKnownSpecialists(game).MaxBy(t => t.Luxuries) };
		city.AddCitizen(third);
		if (resisting) Resistance.StartResisting(third);
		Spawn(ai, "Spearman", target);
		var relief = Spawn(ai, "Swordsman", front);
		Assert.Equal(resisting ? 0 : -2, city.FoodGrowthPerTurn());
		if (resisting) {
			ai.PersonalDifficulty(game).MilitaryLaw = 0;
			Assert.Equal(0, CityTileAssignmentAI.PoliceForHarvest(city, game));
			ai.PersonalDifficulty(game).MilitaryLaw = 1;
		}
		Assert.Equal(3 - content, CityTileAssignmentAI.PoliceForHarvest(city, game));
		Assert.Equal(resisting, third.isResisting);
		Assert.Same(Tile.NONE, third.tileWorked);
		var assigned = await LandWarAI.Execute(ai);
		if (content == 0) {
			Assert.DoesNotContain(relief, assigned);
			return;
		}
		Assert.Same(target, relief.location);
		Resistance.QuellResisters(city, game);
		CityTileAssignmentAI.RescueHarvest(city, game);
		Assert.Equal(0, city.FoodGrowthPerTurn());
		Assert.Equal(City.Mood.Happy, city.RecalculateCitizenMoods(game));
		Assert.All(city.residents, r => Assert.Same(r, r.tileWorked.personWorkingTile));
	}

	[Fact]
	public async Task OccupationKeepsOnlyThePoliceThatProtectTheHarvest() {
		War();
		var city = CityInteractions.BuildCity(target, ai, "Border");
		city.lastConquestTurn = game.turn - 1;
		ai.PersonalDifficulty(game).NumberOfCitizensBornContent = 1;
		ai.luxuryRate = 0;
		ai.government.militaryPoliceLimit = 3;
		for (int i = 0; i < 2; ++i)
			city.AddCitizen(new CityResident { nationality = ai.civilization, city = city,
				citizenType = game.citizenTypes.First(t => t.IsDefaultCitizen) });
		var guards = Enumerable.Range(0, 3).Select(_ => Spawn(ai, "Swordsman", target)).ToList();
		city.residents[0].hasImportedMood = true;
		var faces = city.residents.Select(r => (r.mood, r.hasImportedMood)).ToList();
		Assert.Equal(2, city.PoliceNeededForOrder(game));
		Assert.Equal(faces, city.residents.Select(r => (r.mood, r.hasImportedMood)));
		var held = await LandWarAI.Execute(ai);
		Assert.Equal(2, guards.Count(held.Contains));
		city.foodStored = 10;
		foreach (var guard in guards) guard.OnBeginTurn();
		held = await LandWarAI.Execute(ai);
		Assert.Single(guards, held.Contains);
	}

	[Fact]
	public async Task PeaceKeepsReliefMovingUntilResistanceEndsWithoutStrippingRearCity() {
		War();
		ai.PersonalDifficulty(game).MilitaryLaw = 1;
		var town = OccupiedTown(3);
		C7GameData.GameData.rng = new FixedRandom(0);
		CityInteractions.CaptureCity(ai, town);
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		var rear = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		CityInteractions.BuildCity(rear, ai, "Rear");
		var last = Spawn(ai, "Spearman", rear);
		Spawn(ai, "Spearman", target);
		var reserves = Enumerable.Range(0, 3).Select(_ => Spawn(ai, "Swordsman", front)).ToList();
		await LandWarAI.Execute(ai);
		Assert.Equal(2, reserves.Count(u => u.location == target));
		Assert.Same(rear, last.location);
		Resistance.QuellResisters(town, game);
		Assert.Equal(0, town.ResisterCount());
		Assert.Empty(await LandWarAI.Execute(ai));
	}

	[Fact]
	public async Task ReinforcesACapturedTownImmediatelyWithoutMovingTheEntireColumn() {
		War();
		var city = CityInteractions.BuildCity(target, enemy, "Town");
		city.perPlayerCulture[enemy] = 10;
		var first = Spawn(ai, "Swordsman", front);
		var reserve = Spawn(ai, "Swordsman", front);
		var rear = Spawn(ai, "Warrior", front);
		await LandWarAI.Execute(ai);
		Assert.Same(ai, city.owner);
		Assert.Same(target, first.location);
		Assert.Same(target, reserve.location);
		Assert.False(reserve.hasAttackedThisTurn);
		Assert.Same(front, rear.location);
	}

	[Fact]
	public async Task StopsAfterTheFirstUnitTakesAnEmptyCity() {
		War();
		CityInteractions.BuildCity(target, enemy, "Empty");
		var first = Spawn(ai, "Swordsman", front);
		var second = Spawn(ai, "Warrior", front);
		await LandWarAI.Execute(ai);
		Assert.Same(target, first.location);
		Assert.NotSame(enemy, target.cityAtTile?.owner);
		Assert.Same(front, second.location);
	}

	private (MapUnit soldier, MapUnit bomber, MapUnit defender) PrepareAirSupport() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		var defender = Spawn(enemy, "Spearman", target);
		defender.unitType.defense = 4;
		var airbase = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities());
		CityInteractions.BuildCity(airbase, ai, "Airfield");
		Spawn(ai, "Spearman", airbase);
		Spawn(ai, "Spearman", airbase);
		var soldier = Spawn(ai, "Swordsman", front);
		var bomber = Spawn(ai, "Bomber", airbase);
		return (soldier, bomber, defender);
	}

	[Fact]
	public async Task BomberWeakensGarrisonBeforeAssaultAndSparePlaneKeepsItsTurn() {
		var (soldier, bomber, _) = PrepareAirSupport();
		bomber.unitType.isLandBombardmentLethal = false;
		bomber.unitType.rateOfFire = 5;
		var spare = Spawn(ai, "Bomber", bomber.location);
		var fighter = Spawn(ai, "Fighter", bomber.location);
		Assert.True(LandWarAI.Attack(soldier) < LandWarAI.Resistance(ai, target, soldier));
		C7GameData.GameData.rng = new GarrisonHitRandom();

		var assigned = await LandWarAI.Execute(ai);
		Assert.Contains(bomber, assigned);
		Assert.True(bomber.hasAttackedThisTurn);
		Assert.False(bomber.movementPoints.canMove);
		Assert.True(soldier.hasAttackedThisTurn);
		Assert.Same(target, soldier.location);
		Assert.DoesNotContain(spare, assigned);
		Assert.True(spare.CanFlyMission());
		Assert.True(fighter.CanFlyMission());
	}

	[Theory]
	[InlineData(false, 10)]
	[InlineData(true, 1)]
	public async Task NoAirSupportThroughFogOrBeyondRange(bool visible, int range) {
		var (_, bomber, defender) = PrepareAirSupport();
		bomber.unitType.operationalRange = range;
		if (!visible) {
			ai.tileKnowledge.activeTiles.Remove(target);
		}
		var assigned = await LandWarAI.Execute(ai);
		Assert.DoesNotContain(bomber, assigned);
		Assert.True(bomber.CanFlyMission());
		Assert.Equal(defender.maxHitPoints, defender.hitPointsRemaining);
		Assert.Null(AirAI.BombingTarget(game, ai, bomber, [enemy]));
	}

	[Fact]
	public async Task OccupyingAFieldDisplacesOnlyItsWorkerUntilTheBlockadeLifts() {
		City city = CityInteractions.BuildCity(target, enemy, "Farm");
		var worker = city.residents.Single();
		var field = worker.tileWorked;
		Assert.NotSame(Tile.NONE, field);
		var soldier = Spawn(ai, "Warrior", field.neighbors.Values.First(t => t != target && t.IsLand()));
		Assert.True(await soldier.Move(soldier.location.DirectionTo(field)));
		Assert.Contains(field, city.GetWorkableTiles());
		Assert.Same(worker, field.personWorkingTile);

		War();
		city.RelocateBlockedWorker(worker, game);
		Assert.DoesNotContain(field, city.GetWorkableTiles());
		Assert.Contains(field, city.GetWorkableTiles(includeOccupied: true));
		Assert.Null(field.personWorkingTile);
		Assert.NotSame(field, worker.tileWorked);
		Assert.Same(worker, worker.tileWorked.personWorkingTile);
		soldier.RemoveFromPlay();
		Assert.Contains(field, city.GetWorkableTiles());
	}

	[Fact]
	public async Task GunBreachesWallsEvenAtOneHitPointThenSparesTheTown() {
		War();
		var city = CityInteractions.BuildCity(target, enemy, "Fort");
		city.AddBuilding(game.Buildings.Single(b => b.civilopediaEntry == "BLDG_Walls"));
		var guard = Spawn(enemy, "Spearman", target);
		guard.hitPointsRemaining = 1;
		var gun = Spawn(ai, "Catapult", front);
		var spare = Spawn(ai, "Catapult", front);
		C7GameData.GameData.rng = new FixedRandom(0);

		await LandWarAI.Execute(ai);

		Assert.Single(new[] { gun, spare }, g => g.hasAttackedThisTurn);
		Assert.False(city.HasWalls());
		Assert.Equal(1, guard.hitPointsRemaining);
		Assert.Single(city.residents);
	}

	[Fact]
	public async Task BombardsDuringASiegeEvenWhileTheAssaultIsTooWeak() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Spearman", target);
		Spawn(enemy, "Spearman", target);
		var soldier = Spawn(ai, "Warrior", front);
		var gun = Spawn(ai, "Catapult", front);
		gun.unitType.name = "Катапульта";
		gun.Fortify();
		Assert.Contains(gun, await LandWarAI.Execute(ai));
		Assert.True(gun.hasAttackedThisTurn);
		Assert.False(soldier.hasAttackedThisTurn);
	}

	[Fact]
	public async Task FiresOnlyAtVisibleHostileTargetsThatCanStillTakeDamage() {
		var victim = Spawn(enemy, "Warrior", target);
		var gun = Spawn(ai, "Catapult", front);
		Assert.Empty(await LandWarAI.Execute(ai));
		War();
		ai.tileKnowledge.activeTiles.Remove(target);
		await LandWarAI.Execute(ai);
		Assert.False(gun.hasAttackedThisTurn);
		ai.tileKnowledge.RecomputeActiveTiles();
		victim.hitPointsRemaining = 1;
		await LandWarAI.Execute(ai);
		Assert.False(gun.hasAttackedThisTurn);
		victim.hitPointsRemaining = victim.maxHitPoints;
		await LandWarAI.Execute(ai);
		Assert.True(gun.hasAttackedThisTurn);
	}

	[Fact]
	public async Task PeaceCancelsFireEvenDuringAnotherWar() {
		War();
		var other = game.players.First(p => !p.isHuman && !p.isBarbarians && p != ai && !p.defeated);
		ai.DeclareWarOn(other, game.turn);
		Spawn(enemy, "Spearman", target);
		var gun = Spawn(ai, "Catapult", front);
		PlayerRelationship.SignPeaceAfterWar(ai, enemy, game);
		Assert.True(PlayerRelationship.AtWar(ai, other));
		await LandWarAI.Execute(ai);
		Assert.False(gun.hasAttackedThisTurn);
	}

	[Fact]
	public async Task GunMovesWithInfantryThenFiresOnTheFollowingTurn() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Spearman", target);
		var gun = Spawn(ai, "Catapult", target.GetTilesWithinRankDistance(2).First(t => t.DistanceTo(target) == 2));
		gun.unitType.wheeled = false;
		ai.tileKnowledge.AddTileToKnown(target, true);
		var infantry = Spawn(ai, "Warrior", gun.location);
		await LandWarAI.Execute(ai);
		Assert.Equal(1, infantry.location.DistanceTo(target));
		Assert.Same(infantry.location, gun.location);
		Assert.False(gun.hasAttackedThisTurn);
		gun.OnBeginTurn();
		infantry.OnBeginTurn();
		await LandWarAI.Execute(ai);
		Assert.True(gun.hasAttackedThisTurn);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task DistantBatteryNeedsItsOwnFreeEscortToJoinSiege(bool guard, bool civilian) {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		for (int i = 0; i < 3; i++) Spawn(enemy, "Spearman", target).unitType.attack = 0;
		var infantry = Spawn(ai, "Warrior", front);
		var rear = front.neighbors.Values.First(t => t.DistanceTo(target) == 2 && t.IsAllowCities()
			&& t.neighbors.Values.Any(n => n.DistanceTo(target) == 3 && n.IsAllowCities()));
		var origin = rear.neighbors.Values.First(t => t.DistanceTo(target) == 3 && t.IsAllowCities());
		var gun = Spawn(ai, "Catapult", origin);
		gun.unitType.wheeled = false;
		var escort = guard ? Spawn(ai, "Pikeman", origin) : null;
		if (civilian) Spawn(ai, "Settler", origin);
		ai.tileKnowledge.AddTilesToKnown(target.GetTilesWithinRankDistance(3), true);
		var orders = await LandWarAI.Execute(ai);
		Assert.False(gun.hasAttackedThisTurn);
		if (!guard || civilian) {
			Assert.Same(origin, gun.location);
			if (guard) Assert.Same(origin, escort.location);
			return;
		}
		Assert.Contains(escort, orders);
		Assert.Contains(gun, orders);
		Assert.Same(escort.location, gun.location);
		Assert.Equal(2, gun.location.DistanceTo(target));
		for (int i = 0; i < 2; i++) {
			foreach (var unit in new[] { infantry, gun, escort }) unit.OnBeginTurn();
			await LandWarAI.Execute(ai);
			Assert.Same(front, gun.location);
		}
		Assert.True(gun.hasAttackedThisTurn);
	}

	[Fact]
	public async Task DoesNotReassignSettlerEscortsOrSendAnUnprotectedGun() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		var rear = target.GetTilesWithinRankDistance(2).First(t => t.DistanceTo(target) == 2);
		var gun = Spawn(ai, "Catapult", rear);
		var escort = Spawn(ai, "Swordsman", rear);
		escort.currentAI = new EscortAI(new EscortAIData { unitToEscort = Spawn(ai, "Settler", rear) });
		ai.tileKnowledge.AddTileToKnown(target, true);
		var assigned = await LandWarAI.Execute(ai);
		Assert.DoesNotContain(escort, assigned);
		Assert.IsType<EscortAI>(escort.currentAI);
		Assert.Same(rear, gun.location);
	}

	[Fact]
	public async Task IndividualCombatOrderDoesNotOverrideAnUnfavorableSiege() {
		War();
		CityInteractions.BuildCity(target, enemy, "Fort");
		Spawn(enemy, "Spearman", target).Fortify();
		var unit = Spawn(ai, "Warrior", front);
		var order = new CombatAIData { destination = target, path = new TilePath(target, new(new[] { target })) };
		C7GameData.UnitAI combat = new CombatAI(order);
		Assert.Equal(C7GameData.UnitAI.Result.Done, await combat.PlayTurn(ai, unit));
		Assert.False(unit.hasAttackedThisTurn);
	}

	[Fact]
	public void DebtDefersRoutineTroopsButPreservesTheGarrisonAndVisibleRelief() {
		var city = CityInteractions.BuildCity(target, ai, "Home");
		ai.gold = 0;
		ai.government.allUnitsFree = false;
		ai.government.unitCost = 20;
		ai.government.freeUnitsPerTown = 0;
		game.gameDifficulty.AdditionalFreeUnitSupport = 0;
		game.gameDifficulty.UnitSupportBonusForEachSettlement = 0;
		var warrior = game.unitPrototypes.First(p => p.name == "Warrior");
		var wealth = game.Inflows.First();
		float Score(IProducible item) => ChooseProducible.Score(city, ai, item);
		Assert.True(Score(warrior) > Score(wealth));
		Spawn(ai, "Warrior", target);
		Assert.True(Score(warrior) < Score(wealth));
		Spawn(enemy, "Warrior", front);
		Assert.True(Score(warrior) < Score(wealth));
		War();
		Assert.True(Score(warrior) > Score(wealth));
		Spawn(ai, "Warrior", target);
		Assert.True(Score(warrior) < Score(wealth));
	}

	[Fact]
	public void ArtilleryBudgetRequiresWarAndCountsExistingGuns() {
		var city = CityInteractions.BuildCity(target, ai, "Home");
		var gun = game.unitPrototypes.First(p => p.name == "Catapult");
		for (int i = 0; i < 4; ++i) {
			Spawn(ai, "Swordsman", target);
		}
		Assert.Equal(int.MinValue, ChooseProducible.Score(city, ai, gun));
		War();
		Assert.True(ChooseProducible.Score(city, ai, gun) > int.MinValue);
		var second = CityInteractions.BuildCity(target.GetTilesWithinRankDistance(3)
			.First(t => t.IsAllowCities() && t.DistanceTo(target) >= 3), ai, "Other");
		second.itemBeingProduced = gun;
		Assert.Equal(int.MinValue, ChooseProducible.Score(city, ai, gun));
		second.itemBeingProduced = null;
		Spawn(ai, "Catapult", target);
		Assert.Equal(int.MinValue, ChooseProducible.Score(city, ai, gun));
	}
}
