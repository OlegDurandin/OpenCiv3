using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7Engine.AI.StrategicAI;
using C7GameData;
using C7GameData.AIData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

public class CampaignAITest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player us, enemy, other;
	private readonly City home, rear, objective;

	public CampaignAITest(SaveGameFixture fixture) {
		this.fixture = fixture;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.animationsEnabled = false;
		us = game.players.First(p => !p.isHuman && !p.isBarbarians);
		enemy = game.players.Single(p => p.isHuman);
		other = game.players.First(p => p != us && !p.isHuman && !p.isBarbarians);
		game.turn = 150;
		us.gold = 500;
		// Use Regent for the five-turn, neutral preparation baseline.
		game.gameDifficulty = game.difficulties[2];
		us.civilization.aggression = 0;
		Tile center = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities()
			&& t.GetTilesWithinTileSquare(3).All(n => Tile.IsTileValid(n) && n.IsLand()
				&& !n.HasCity() && !n.unitsOnTile.Any() && !n.HasBarbarianCamp() && !n.HasGoodyHut()));
		home = CityInteractions.BuildCity(center, us, "Frontier");
		rear = CityInteractions.BuildCity(Offset(-3), us, "Rear");
		objective = CityInteractions.BuildCity(Offset(3), enemy, "Objective");
		us.EnsureRelationshipExists(enemy);
		us.tileKnowledge.AddTilesToKnown(center.GetTilesWithinTileSquare(3), true);
		Spawn(us, "Spearman", home.location);
		Spawn(us, "Spearman", rear.location);
		EngineStorage.messagesToUI.Clear();
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private Tile Offset(int distance) =>
		game.map.tileAt(home.location.XCoordinate + distance * 2, home.location.YCoordinate);

	private MapUnit Spawn(Player player, string name, Tile location) {
		var unit = game.SpawnUnit(player, game.unitPrototypes.First(p => p.name == name), location);
		unit.OnBeginTurn();
		player.tileKnowledge.AddTileToKnown(location, true);
		return unit;
	}

	[Fact]
	public void OlderCityWinsAnEqualCulturalClaimRegardlessOfSweepOrder() {
		var rival = CityInteractions.BuildCity(Offset(2), other, "Border");
		var contested = Offset(1);
		home.foundedTurn = 10;
		rival.foundedTurn = 10;
		game.UpdateTileOwners(false);
		var sameTurn = contested.owningCity;
		foreach (bool reverse in new[] { false, true }) {
			home.foundedTurn = reverse ? 11 : 9;
			game.UpdateTileOwners(false);
			Assert.Same(reverse ? rival : home, contested.owningCity);
			game.cities.Reverse();
		}
		home.foundedTurn = null;
		game.UpdateTileOwners(false);
		Assert.Same(sameTurn, contested.owningCity);
		home.perPlayerCulture[us] = 2;
		home.foundedTurn = 11;
		game.UpdateTileOwners(false);
		Assert.Same(home, contested.owningCity);
	}

	private City SetUpIntervention(bool atWar = true) {
		City allyBase = CityInteractions.BuildCity(game.map.tileAt(home.location.XCoordinate, home.location.YCoordinate + 6), other, "Ally");
		us.EnsureRelationshipExists(other);
		other.EnsureRelationshipExists(enemy);
		us.knownTechs.Add(game.techs.First(t => t.EnablesMilitaryAlliances).id);
		us.playerRelationships[other.id].hasEmbassy = true;
		other.playerRelationships[us.id].hasEmbassy = true;
		us.playerRelationships[other.id].giftGold = 50;
		other.playerRelationships[us.id].giftGold = 50;
		us.playerRelationships[enemy.id].attitudeMemory = 6;
		other.playerRelationships[enemy.id].attitudeMemory = 10;
		other.gold = 0;
		for (int i = 0; i < 3; i++) {
			Spawn(us, "Swordsman", home.location);
			Spawn(other, "Swordsman", allyBase.location);
		}
		if (!atWar) return allyBase;
		for (int i = 0; i < 12 && !Treaties.MilitaryLeader(game, us, enemy); i++) {
			Spawn(enemy, "Swordsman", objective.location);
		}
		Assert.True(Treaties.MilitaryLeader(game, us, enemy));
		enemy.DeclareWarOn(other, game.turn);
		other.playerRelationships[enemy.id].citiesLostThisWar = 1;
		return allyBase;
	}

	[Theory]
	[InlineData("urgent", true)]
	[InlineData("ongoing war", true)]
	[InlineData("early", false)]
	[InlineData("truce", false)]
	[InlineData("human ally", false)]
	[InlineData("unknown capital", false)]
	[InlineData("own launch", false)]
	[InlineData("outmatched", false)]
	[InlineData("no embassy", false)]
	public void JointLaunchInterventionRequiresBothSidesToBeReady(string reason, bool expected) {
		var allyBase = SetUpIntervention(atWar: false);
		CityInteractions.BuildCity(game.map.tileAt(home.location.XCoordinate - 6, home.location.YCoordinate + 6), other, "Ally rear");
		other.gold = 500;
		game.victoryConditions.AllowSpaceRaceVictory = true;
		enemy.spaceshipParts.AddRange(SpaceRace.Parts(game).Take(reason == "early" ? 7 : 8).Select(b => b.name));
		if (reason != "unknown capital")
			other.tileKnowledge.AddTilesToKnown(home.location.GetTilesWithinTileSquare(3), true);
		switch (reason) {
			case "ongoing war": enemy.DeclareWarOn(other, game.turn); break;
			case "human ally": other.isHuman = true; break;
			case "truce":
				enemy.DeclareWarOn(other, game.turn);
				PlayerRelationship.SignPeaceAfterWar(other, enemy, game);
				break;
			case "own launch":
				other.spaceshipParts.AddRange(enemy.spaceshipParts.Take(6));
				other.cities.First().AddBuilding(game.Buildings.Single(VictoryPlan.Apollo));
				break;
			case "outmatched":
				for (int i = 0; i < 20; i++) Spawn(enemy, "Tank", objective.location);
				break;
			case "no embassy":
				us.playerRelationships[other.id].hasEmbassy = other.playerRelationships[us.id].hasEmbassy = false;
				break;
		}
		PlayerAI.MaybeRecruitAllies(us, game);
		Assert.Equal(expected, Treaties.AlliedAgainst(us, other, enemy));
		foreach (var member in new[] { us, other }) {
			Assert.Equal(expected, PlayerRelationship.AtWar(member, enemy));
			Assert.Equal(500, member.gold);
			if (expected) Assert.Equal(objective.id, member.campaign.Objective);
			else Assert.Null(member.campaign);
		}
		if (expected) Assert.Equal(allyBase.id, other.campaign.Muster);
	}

	[Theory]
	[InlineData("needed", true)]
	[InlineData("already supplied", false)]
	[InlineData("unrevealed", false)]
	public void CampaignPrefersAnAccessibleMissingInputToAnOrdinaryCapital(string reason, bool preferMine) {
		var mine = CityInteractions.BuildCity(game.map.tileAt(home.location.XCoordinate, home.location.YCoordinate + 6), enemy, "Mine");
		var metal = new Resource { Key = "TEST_METAL", Category = ResourceCategory.STRATEGIC };
		if (reason == "unrevealed") metal.Prerequisite = game.techs.Single(t => t.Name == "Flight").id;
		game.Resources.Add(metal);
		game.unitPrototypes.Add(new UnitPrototype { name = "Guard", defense = 4,
			producibleBy = [us.civilization], requiredResources = [metal] });
		mine.location.Resource = metal;
		if (reason == "already supplied") home.location.Resource = metal;
		game.InvalidateCachedTradeNetwork();
		for (int i = 0; i < 3; i++) Spawn(us, "Swordsman", home.location);
		CampaignAI.Review(us, game);
		Assert.Equal(preferMine ? mine.id : objective.id, us.campaign.Objective);
		Assert.True(us.IsAtPeaceWith(enemy));
	}

	[Fact]
	public async Task SurplusSettlerJoinsTownWithoutTakingItsGarrison() {
		var settler = Spawn(us, "Settler", home.location);
		Spawn(us, "Settler", rear.location);
		Spawn(us, "Settler", rear.location);
		var guard = home.location.unitsOnTile.First(u => u.CanDefendOnLand());
		int population = home.residents.Count;
		Assert.True(await SettlementAI.TryRecover(settler));
		Assert.DoesNotContain(settler, us.units);
		Assert.Equal(population + settler.unitType.populationCost, home.residents.Count);
		Assert.Contains(guard, home.location.unitsOnTile);
	}

	[Fact]
	public void WaitingSettlersRecheckDistanceReservationsAndDiscoveries() {
		var first = Spawn(us, "Settler", home.location);
		var second = Spawn(us, "Settler", rear.location);
		var known = us.tileKnowledge.knownTiles;
		known.Clear();
		known.UnionWith(game.map.tiles.Where(t => t.continent == home.location.continent));
		var waiting = new SettlerLocationAI.WaitingSettlers(us);
		void CheckOrders(City city) {
			var fresh = new SettlerLocationAI.WaitingSettlers(us);
			Assert.Equal(fresh.Available(city.location).ToList(), waiting.Available(city.location).ToList());
			Assert.Equal(ChooseProducible.NumberOfReachableOpenCitySpots(city, fresh),
				ChooseProducible.NumberOfReachableOpenCitySpots(city, waiting));
		}
		CheckOrders(home);
		Tile best = SettlerLocationAI.FindSettlerLocation(home.location, us);
		Assert.NotSame(Tile.NONE, best);
		Assert.Same(best, waiting.Find(home.location));
		var plan = new SettlerAI(new SettlerAIData { destination = best });
		first.currentAI = plan;
		CheckOrders(rear);
		Assert.DoesNotContain(waiting.Available(home.location), pair => pair.Key == best);
		Assert.True(plan.WaitsForEscort(first));
		Assert.NotSame(best, waiting.Find(home.location));
		Assert.Same(SettlerLocationAI.FindSettlerLocation(rear.location, us), waiting.Find(rear.location));

		plan.data.escort = second;
		Assert.False(plan.WaitsForEscort(first));
		first.currentAI = null;
		CheckOrders(home);
		Assert.Same(best, waiting.Find(home.location));
		known.Clear();
		Assert.Same(Tile.NONE, waiting.Find(home.location));
		known.Add(best);
		Assert.Same(best, waiting.Find(home.location));
		plan.data.escort = null;
		plan.data.destination = first.location;
		Assert.False(plan.WaitsForEscort(first));
		plan.data.goal = SettlerAIData.SettlerGoal.JOIN_CITY;
		plan.data.destination = rear.location;
		Assert.False(plan.WaitsForEscort(first));
	}

	[Fact]
	public void IpadSettlementReservationsRespectCoastsAndMapEdges() {
		var inland = Spawn(us, "Settler", home.location);
		var destination = game.map.tiles.First(t => t.IsLand() && t.NeighborsWater());
		inland.currentAI = new SettlerAI(new SettlerAIData { destination = destination });
		var landing = Spawn(us, "Settler", rear.location);
		landing.settlementTarget = game.map.tiles.First(t => t.XCoordinate == 0);
		var expected = destination.GetLandNeighbors().SelectMany(t => t.GetLandNeighbors())
			.Concat(destination.GetLandNeighbors()).Append(destination).ToHashSet();
		expected.UnionWith(game.map.tiles.Where(t => landing.settlementTarget.DistanceTo(t) <= 2));
		var actual = SettlerLocationAI.ReservedSites([inland, landing]);
		actual.Remove(Tile.NONE);
		Assert.True(expected.SetEquals(actual));
	}

	[Fact]
	public void IpadBorderCandidatesMatchEdgeNeighbors() {
		foreach (var t in game.map.tiles)
			Assert.Equal(t.GetEdgeNeighbors().Any(e => e.owningCity != null), C7GameData.GameData.HasOwnedEdge(t));
	}

	[Fact]
	public void IpadCampSearchKeepsKnownReachableCampsInDiscoveryOrder() {
		var unit = Spawn(us, "Warrior", home.location);
		var camp = new TerrainImprovement(Tile.TileOverlays.BARBARIAN_CAMP, TerrainImprovement.Layer.BarbarianCamp);
		var known = us.tileKnowledge.knownTiles;
		known.Clear();
		foreach (int distance in new[] { 2, -2, 1, 4 }) {
			Offset(distance).overlays.Add(camp);
			known.Add(Offset(distance));
		}
		Offset(-1).overlays.Add(camp);
		Assert.Equal(new[] { Offset(2), Offset(-2), Offset(1) }, PlayerAI.NearbyCamps(unit, us));
	}

	[Fact]
	public void VolunteerReliefRequiresSharedIntelligenceAndCostsDefenderNothing() {
		City allyBase = SetUpIntervention();
		Assert.False(other.tileKnowledge.isTileKnown(objective.location));
		PlayerAI.MaybeRecruitAllies(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		other.tileKnowledge.AddTilesToKnown(home.location.GetTilesWithinTileSquare(3), true);
		Assert.Contains(enemy, Treaties.Available(game, us, other).allianceTargets);
		Assert.NotNull(Treaties.Price(us, other, new TradeOffer { allianceAgainst = enemy }, game));
		Assert.Equal(0, Treaties.Price(other, us, new TradeOffer { allianceAgainst = enemy }, game));
		Assert.NotNull(CampaignAI.JointTarget(us, other, enemy));
		PlayerAI.MaybeRecruitAllies(us, game);
		Assert.True(Treaties.AlliedAgainst(us, other, enemy));
		Assert.True(PlayerRelationship.AtWar(us, enemy));
		Assert.Equal(0, other.gold);
		Assert.Equal(500, us.gold);
		Assert.Equal(allyBase.id, other.campaign.Muster);
		Assert.Equal(home.id, us.campaign.Muster);
		Assert.All(new[] { us, other }, p => {
			Assert.True(p.campaign.Launched);
			Assert.Equal(objective.id, p.campaign.Objective);
		});
		game.turn += 20;
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
	}

	[Theory]
	[InlineData("ready")]
	[InlineData("between reviews")]
	[InlineData("no treaty")]
	[InlineData("no route")]
	[InlineData("late")]
	[InlineData("no reserves")]
	[InlineData("occupied")]
	public void AlliesCanRejoinOnReviewWithoutRenewingTheDeadline(string state) {
		City allyBase = SetUpIntervention();
		other.tileKnowledge.AddTilesToKnown(home.location.GetTilesWithinTileSquare(3), true);
		if (state == "no treaty") us.DeclareWarOn(enemy, game.turn);
		else Treaties.Sign(game, us, other, new TradeOffer { allianceAgainst = enemy });
		var original = new CampaignPlan(enemy.id, objective.id, allyBase.id, game.turn - 22, false, true,
			ObjectiveTurn: game.turn - (state == "late" ? 19 : 4));
		other.campaign = original;
		us.turnsUntilPriorityReevaluation = 0;
		if (state == "between reviews") {
			us.turnsUntilPriorityReevaluation = 12;
			game.turn = 152;
		}
		if (state == "no route") {
			us.tileKnowledge.knownTiles.Clear();
			us.tileKnowledge.AddTileToKnown(objective.location, false);
		}
		if (state == "no reserves")
			foreach (var unit in us.units) unit.hitPointsRemaining = 1;
		if (state == "occupied") us.campaign = original with { Muster = rear.id };
		CampaignAI.Review(us, game);
		Assert.Same(original, other.campaign);
		if (state is "ready" or "between reviews") {
			Assert.Equal(objective.id, us.campaign?.Objective);
			Assert.Equal(home.id, us.campaign.Muster);
			Assert.Equal(original.ObjectiveTurn, us.campaign.ObjectiveTurn);
		} else if (state == "occupied") Assert.Equal(rear.id, us.campaign?.Muster);
		else Assert.Null(us.campaign);
	}

	[Fact]
	public void BothColumnsCanReachTheSameFrontBeforeTheCloserEmptyTown() {
		SetUpIntervention(false);
		other.tileKnowledge.AddTilesToKnown(home.location.GetTilesWithinTileSquare(3), true);
		Treaties.Sign(game, us, other, new TradeOffer { allianceAgainst = enemy });
		var open = CityInteractions.BuildCity(game.map.tileAt(home.location.XCoordinate,
			home.location.YCoordinate + 2), enemy, "Open");
		Spawn(enemy, "Spearman", objective.location);
		Spawn(us, "Swordsman", Offset(2));
		var flank = objective.location.neighbors.Values.First(t => t != Offset(2)
			&& t.IsLand() && t.DistanceTo(open.location) > 1 && us.tileKnowledge.isTileKnown(t));
		Spawn(other, "Swordsman", flank);
		Assert.Same(objective, CampaignAI.JointTarget(us, other, enemy)?.Target);
	}

	[Fact]
	public void RecruitedArmyJoinsTheExistingOffensiveWithoutRestartingIt() {
		City allyBase = SetUpIntervention();
		other.tileKnowledge.AddTilesToKnown(home.location.GetTilesWithinTileSquare(3), true);
		other.gold = 1000;
		var original = new CampaignPlan(enemy.id, objective.id, allyBase.id, game.turn - 7,
			Overseas: false, Launched: true, ObjectiveTurn: game.turn - 5);
		other.campaign = original;
		PlayerAI.MaybeRecruitAllies(other, game);
		Assert.True(Treaties.AlliedAgainst(us, other, enemy));
		Assert.Same(original, other.campaign);
		Assert.Equal(original.Objective, us.campaign.Objective);
		Assert.Equal(game.turn, us.campaign.ObjectiveTurn);
	}

	[Theory]
	[InlineData("human")]
	[InlineData("truce")]
	[InlineData("no losses")]
	[InlineData("unreliable")]
	public void InterventionRespectsCommitmentsAndRequiresAThreatenedAIPartner(string reason) {
		SetUpIntervention();
		other.tileKnowledge.AddTilesToKnown(home.location.GetTilesWithinTileSquare(3), true);
		switch (reason) {
			case "human": other.isHuman = true; break;
			case "truce":
				enemy.DeclareWarOn(us, game.turn);
				PlayerRelationship.SignPeaceAfterWar(us, enemy, game);
				break;
			case "no losses": other.playerRelationships[enemy.id].citiesLostThisWar = 0; break;
			case "unreliable": other.dealsBroken = 1; break;
		}
		PlayerAI.MaybeRecruitAllies(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		Assert.Null(us.campaign);
		Assert.Null(other.campaign);
	}

	[Theory]
	[InlineData(true, 25, true)]
	[InlineData(true, 0, false)]
	[InlineData(false, 25, false)]
	public void OccupationIncomeCanOutweighAnOrdinaryCapital(bool scoring, int points, bool preferSite) {
		var site = CityInteractions.BuildCity(game.map.tileAt(home.location.XCoordinate, home.location.YCoordinate + 6), enemy, "Site");
		site.location.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		game.victoryConditions.VictoryLocations = scoring;
		game.rules.VictoryLocationPoints = points;
		for (int i = 0; i < 3; i++) Spawn(us, "Swordsman", home.location);
		CampaignAI.Review(us, game);
		Assert.Equal(preferSite ? site.id : objective.id, us.campaign.Objective);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task DistantRelicExpeditionRequiresAChartedRoadAndKeepsTheEscortHome(bool charted) {
		const int distance = 16;
		var road = game.map.tiles.Where(t => t.YCoordinate >= 6 && t.YCoordinate < game.map.numTilesTall - 6)
			.Select(t => Enumerable.Range(0, distance + 1)
				.Select(i => game.map.tileAt(t.XCoordinate + 2 * i, t.YCoordinate)).ToArray())
			.First(line => line.All(t => Tile.IsTileValid(t) && !t.HasCity() && t.OwningPlayer() == null
				&& !t.unitsOnTile.Any() && !t.HasBarbarianCamp() && !t.HasGoodyHut())
				&& line[0].DistanceTo(line[^1]) == distance);
		var plain = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && t.IsFlatLand()).baseTerrainType;
		foreach (var tile in road) {
			tile.baseTerrainType = tile.overlayTerrainType = plain;
			tile.continent = 101;
		}
		var baseCity = CityInteractions.BuildCity(road[0], us, "Base");
		var shrine = CityInteractions.BuildCity(road[^1], enemy, "Shrine");
		shrine.location.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		game.victoryConditions.ReverseCaptureTheFlag = true;
		game.victoryConditions.VictoryLocations = true;
		Spawn(us, "Spearman", road[0]);
		var escort = Spawn(us, "Warrior", road[0]);
		escort.flagOrigin = new FlagOrigin("Relic", us.id, new TileLocation(road[0]));
		var army = Enumerable.Range(0, 3).Select(_ => Spawn(us, "Swordsman", road[0])).ToList();
		us.tileKnowledge.knownTiles.Clear();
		us.tileKnowledge.AddTilesToKnown(road, false);
		if (!charted) us.tileKnowledge.knownTiles.Remove(road[8]);
		CampaignAI.Review(us, game);
		if (!charted) {
			Assert.Null(us.campaign);
			return;
		}
		Assert.Equal(shrine.id, us.campaign.Objective);
		Assert.Equal(baseCity.id, us.campaign.Muster);
		Assert.False(us.campaign.Overseas);
		game.turn += 6;
		CampaignAI.Review(us, game);
		Assert.True(us.campaign.Launched);
		await LandWarAI.Execute(us);
		Assert.All(army, u => Assert.True(u.location.DistanceTo(road[^1]) < distance));
		Assert.Same(road[0], escort.location);
		Assert.NotNull(escort.flagOrigin);
	}

	[Theory]
	[InlineData("passage", true)]
	[InlineData("detour", true)]
	[InlineData("hostile", false)]
	[InlineData("human", false)]
	[InlineData("no funds", false)]
	[InlineData("truce", false)]
	[InlineData("no map", false)]
	public void RelicRoadRequiresEveryTransitAgreementBeforeSpending(string condition, bool expected) {
		var second = game.players.First(p => p != us && p != other && p != enemy && !p.isBarbarians);
		var hosts = new[] { other, second };
		for (int i = 0; i < hosts.Length; i++) {
			var host = hosts[i];
			host.isIncludedInGame = true;
			us.EnsureRelationshipExists(host);
			us.playerRelationships[host.id].giftGold = 100;
			host.playerRelationships[us.id].giftGold = 100;
			var city = CityInteractions.BuildCity(game.map.tileAt(home.location.XCoordinate,
				home.location.YCoordinate + (i == 0 ? 6 : -6)), host, "Border");
			Offset(i + 1).owningCity = city;
		}
		// Restrict the known road to two successive borders.
		Offset(1).owningCity = other.cities.Last();
		us.knownTechs.Add(game.techs.First(t => t.EnablesRightOfPassage).id);
		us.knownTechs.Add(game.techs.First(t => t.EnablesDiplomats).id);
		game.victoryConditions.ReverseCaptureTheFlag = true;
		game.victoryConditions.VictoryLocations = true;
		objective.location.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		var escort = Spawn(us, "Warrior", home.location);
		escort.flagOrigin = new FlagOrigin("Relic", us.id, new TileLocation(home.location));
		for (int i = 0; i < 3; i++) Spawn(us, "Swordsman", home.location);
		us.tileKnowledge.knownTiles.Clear();
		us.tileKnowledge.AddTilesToKnown(Enumerable.Range(0, 4).Select(Offset), false);
		us.turnsUntilPriorityReevaluation = 10;
		switch (condition) {
			case "hostile": second.playerRelationships[us.id].attitudeMemory = 50; break;
			case "human": second.isHuman = true; break;
			case "no funds": us.gold = 60; break;
			case "detour":
				// The two-hop detour around the first border costs only
				// the second embassy. The shorter road requires both.
				foreach (int dx in new[] { 1, 3 }) {
					var tile = game.map.tileAt(home.location.XCoordinate + dx, home.location.YCoordinate - 1);
					tile.owningCity = null;
					us.tileKnowledge.knownTiles.Add(tile);
				}
				us.gold = 2 * Treaties.EmbassyCost(us, second).Value;
				break;
			case "truce":
				us.DeclareWarOn(enemy, game.turn);
				PlayerRelationship.SignPeaceAfterWar(us, enemy, game);
				break;
			case "no map": us.tileKnowledge.knownTiles.Remove(Offset(2)); break;
		}
		int gold = us.gold;
		CampaignAI.Review(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		Assert.Equal(expected, us.campaign?.Objective == objective.id);
		Assert.All(hosts, host => {
			bool needed = expected && (condition != "detour" || host == second);
			Assert.Equal(needed, PlayerRelationship.HaveActiveRightOfPassage(us, host));
			Assert.Equal(needed, Treaties.HasEmbassy(us, host));
		});
		if (expected) Assert.True(us.gold < gold);
		else Assert.Equal(gold, us.gold);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void AllyCanSupportARelicFleetOnlyWithItsOwnRoute(bool charted) {
		var allyBase = SetUpIntervention();
		game.victoryConditions.ReverseCaptureTheFlag = true;
		objective.location.overlays.Add(game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
		var escort = Spawn(us, "Warrior", home.location);
		escort.flagOrigin = new FlagOrigin("Relic", us.id, new TileLocation(home.location));
		var fleet = new CampaignPlan(enemy.id, objective.id, home.id, game.turn - 8, true, true);
		us.campaign = fleet;
		other.tileKnowledge.knownTiles.Clear();
		if (charted) other.tileKnowledge.AddTilesToKnown(home.location.GetTilesWithinTileSquare(3), true);
		else other.tileKnowledge.AddTileToKnown(objective.location, false);
		var joint = CampaignAI.JointTarget(us, other, enemy);
		Assert.Equal(charted, joint != null);
		joint?.Launch(game.turn);
		Assert.Same(fleet, us.campaign);
		if (charted) {
			Assert.Equal(objective.id, other.campaign.Objective);
			Assert.Equal(allyBase.id, other.campaign.Muster);
			Assert.False(other.campaign.Overseas);
		} else Assert.Null(other.campaign);
	}

	private void Prepare() {
		for (int i = 0; i < 3; i++) {
			Spawn(us, "Swordsman", home.location);
		}
		CampaignAI.Review(us, game);
		Assert.NotNull(us.campaign);
		Assert.Equal(objective.id, us.campaign.Objective);
		Assert.Equal(home.id, us.campaign.Muster);
		Assert.True(us.IsAtPeaceWith(enemy));
	}

	[Fact]
	public void DemonstratedNuclearCapabilityDetersAMarginalOffensive() {
		Prepare();
		for (int i = 0; i < 20 && us.CalculateMilitaryStrength() > 1.45 * enemy.CalculateMilitaryStrength(); i++)
			Spawn(enemy, "Warrior", objective.location);
		Assert.InRange(us.CalculateMilitaryStrength() / enemy.CalculateMilitaryStrength(), 1.15f, 1.48f);
		CampaignAI.Review(us, game);
		Assert.NotNull(us.campaign);
		enemy.usedNuclearWeapons = true;
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		Assert.True(us.IsAtPeaceWith(enemy));
	}

	[Fact]
	public void CulturalFinishCancelsPreparationsWithoutDeclaringWar() {
		Prepare();
		game.victoryConditions.AllowCulturalVictory = true;
		if (!game.victories.Any(v => v is CulturalVictory))
			game.victories.Add(new CulturalVictory());
		home.perPlayerCulture[us] = game.rules.OneCityCultureWin - 1;
		var plan = VictoryPlan.Evaluate(us, game);
		Assert.Equal(VictoryAim.Culture, plan.Aim);
		Assert.Same(home, plan.Focus);
		Assert.True(plan.ProtectLead);
		var temple = game.Buildings.Single(b => b.name == "Temple");
		Assert.True(plan.BuildingBonus(home, temple) > plan.BuildingBonus(rear, temple));
		game.turn += 6;
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		Assert.True(us.IsAtPeaceWith(enemy));
		home.UpdateCultureAndCheckForExpansion();
		TurnHandling.CheckVictory(game);
		Assert.Same(us, game.winner);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgVictory v && v.victory is CulturalVictory);
	}

	[Fact]
	public void MilitaryGoalRequiresAnEnabledVictoryAndAContact() {
		us.eraCivilopediaName = EraUtils.MODERN_ERA_CVLPD;
		game.victoryConditions = new VictoryConditions { AllowConquestVictory = true };
		Assert.Equal(VictoryAim.Military, VictoryPlan.Evaluate(us, game).Aim);
		Prepare();
		Assert.False(us.campaign.Launched);
		us.campaign = null;
		game.victoryConditions.AllowConquestVictory = false;
		Assert.Equal(VictoryAim.Balanced, VictoryPlan.Evaluate(us, game).Aim);
		game.victoryConditions.AllowConquestVictory = true;
		us.playerRelationships.Clear();
		Assert.Equal(VictoryAim.Balanced, VictoryPlan.Evaluate(us, game).Aim);
	}

	private sealed class Rolls(params int[] values) : System.Random {
		public readonly System.Collections.Generic.List<int> bounds = [];
		public override int Next(int maxValue) {
			bounds.Add(maxValue);
			int roll = values[bounds.Count - 1];
			Assert.InRange(roll, 0, maxValue - 1);
			return roll;
		}
	}

	[Theory]
	[InlineData(-2, 16)]
	[InlineData(0, 12)]
	[InlineData(2, 8)]
	public void WarInitiativeTestsRankBeforeAggression(int setting, int bound) {
		game.aggressionOffset = setting;
		var missesRank = new Rolls(1);
		Assert.False(WarPlanning.ConsidersWar(us, game, 3, missesRank));
		Assert.Equal(new[] { 3 }, missesRank.bounds);
		var missesAggression = new Rolls(0, 1);
		Assert.False(WarPlanning.ConsidersWar(us, game, 3, missesAggression));
		Assert.Equal(new[] { 3, bound }, missesAggression.bounds);
	}

	[Fact]
	public void ChieftainAndWarWearinessHaveSeparateWarInitiativeRolls() {
		game.gameDifficulty = game.difficulties[0];
		us.government.warWeariness = 1;
		var rolls = new Rolls(0, 0, 0, 1);
		Assert.False(WarPlanning.ConsidersWar(us, game, 1, rolls));
		Assert.Equal(new[] { 1, 32, 14, 2 }, rolls.bounds);
	}

	[Theory]
	[InlineData(-2, 7)]
	[InlineData(0, 5)]
	[InlineData(2, 3)]
	public void AiAgainstAiLaunchWaitsForTheCurrentAggressionSetting(int setting, int preparation) {
		enemy.isHuman = false;
		game.aggressionOffset = setting;
		Prepare();
		game.turn += preparation - 1;
		CampaignAI.OnTurn(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		game.turn++;
		CampaignAI.OnTurn(us, game);
		Assert.True(PlayerRelationship.AtWar(us, enemy));
		Assert.Single(EngineStorage.messagesToUI.OfType<MsgWarDeclarationNotification>());
	}

	[Fact]
	public void WarTargetPriorityUsesRankAndNetLossesPerCityWithoutDrawingRandomNumbers() {
		enemy.isHuman = false;
		var ranks = PeaceTalks.PowerRanks(game);
		ranks[enemy] = 1;
		var before = game.RandomState;
		int high = WarPlanning.TargetScore(game, us, enemy, ranks);
		ranks[enemy] = 2;
		int low = WarPlanning.TargetScore(game, us, enemy, ranks);
		Assert.Equal(high - 2, low);
		us.playerRelationships[enemy.id].warDamage = 5;
		enemy.playerRelationships[us.id].warDamage = 1;
		us.playerRelationships[enemy.id].attitudeMemory -= 5;
		Assert.Equal(low / 3, WarPlanning.TargetScore(game, us, enemy, ranks));
		Assert.Equal(before, game.RandomState);
	}

	[Fact]
	public void AContactRefusalInterruptsAPreparedAiOffensive() {
		enemy.isHuman = false;
		Prepare();
		game.turn += 5;
		us.playerRelationships[enemy.id].refuseContactUntilTurn = game.turn + 1;
		CampaignAI.OnTurn(us, game);
		Assert.Null(us.campaign);
		Assert.True(us.IsAtPeaceWith(enemy));
	}

	[Fact]
	public void RankingIsPureAndOnlyAReadyCampaignDeclaresWarOnce() {
		Prepare();
		var priority = new WarPriority();
		game.turn += 4;
		priority.CalculateWeightAndMetadata(us);
		Assert.True(priority.GetCalculatedWeight() > 0);
		CampaignAI.Review(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		game.turn++;
		CampaignAI.Review(us, game);
		CampaignAI.Review(us, game);
		Assert.True(us.campaign.Launched);
		Assert.True(PlayerRelationship.AtWar(us, enemy));
		Assert.Single(EngineStorage.messagesToUI.OfType<MsgWarDeclarationNotification>());
		PlayerRelationship.SignPeaceAfterWar(us, enemy, game);
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
	}

	[Theory]
	[InlineData("reinforce")]
	[InlineData("peace")]
	[InlineData("timeout")]
	[InlineData("resistance")]
	[InlineData("overwhelming")]
	[InlineData("reload")]
	public async Task LandColumnRegroupsBeforeTheNextObjective(string outcome) {
		var next = CityInteractions.BuildCity(game.map.tileAt(home.location.XCoordinate,
			home.location.YCoordinate + 6), enemy, "Next");
		us.tileKnowledge.AddTileToKnown(next.location, true);
		if (us.IsAtPeaceWith(enemy)) us.DeclareWarOn(enemy, game.turn);
		us.campaign = new CampaignPlan(enemy.id, objective.id, home.id, game.turn - 5, false, true);
		CityInteractions.CaptureCity(us, objective);
		var guard = Spawn(us, "Spearman", objective.location);
		Spawn(us, "Swordsman", objective.location);
		foreach (var citizen in objective.residents) citizen.isResisting = outcome == "resistance";
		CampaignAI.Review(us, game);
		Assert.Equal(game.turn, us.campaign?.ConsolidatingSince);
		if (outcome == "reload") {
			var restored = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
			EngineStorage.InitializeGameDataForTests(restored);
			var ai = restored.GetPlayer(us.id);
			Assert.Equal(us.campaign, ai.campaign);
			restored.turn += 2;
			CampaignAI.Review(ai, restored);
			Assert.Equal(game.turn, ai.campaign?.ConsolidatingSince);
			restored.turn++;
			CampaignAI.Review(ai, restored);
			Assert.Null(ai.campaign);
			return;
		}
		var reinforcement = Spawn(us, "Swordsman", Offset(2));
		await LandWarAI.Execute(us);
		Assert.Same(objective.location, reinforcement.location);
		Assert.Same(objective.location, guard.location);
		if (outcome == "peace") PlayerRelationship.SignPeaceAfterWar(us, enemy, game);
		if (outcome == "overwhelming") {
			for (int i = 0; i < 5; i++) Spawn(enemy, "Tank", next.location);
			us.tileKnowledge.activeTiles.Add(next.location);
		}
		if (outcome == "timeout") reinforcement.hitPointsRemaining = 1;
		game.turn += outcome == "timeout" ? 3 : 1;
		CampaignAI.Review(us, game);
		if (outcome == "reinforce") {
			Assert.Equal(next.id, us.campaign?.Objective);
			Assert.Equal(objective.id, us.campaign.Muster);
			Assert.Equal(game.turn, us.campaign.ObjectiveTurn);
			Assert.Null(us.campaign.ConsolidatingSince);
		} else if (outcome is "peace" or "timeout") Assert.Null(us.campaign);
		else Assert.Equal(objective.id, us.campaign?.Objective);
	}

	[Fact]
	public void StalledObjectiveExpiresWithoutEndingTheWar() {
		Prepare();
		game.turn += 5;
		CampaignAI.Review(us, game);
		game.turn += 19;
		CampaignAI.Review(us, game);
		Assert.True(us.campaign.Launched);
		game.turn++;
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		Assert.True(PlayerRelationship.AtWar(us, enemy));
	}

	[Fact]
	public async Task MovesSpareTroopsToTheFrontAndPreservesBothGarrisons() {
		var reserve = Spawn(us, "Swordsman", rear.location);
		var score = ChooseProducible.Score(home, us, reserve.unitType);
		CampaignAI.Review(us, game);
		Assert.NotNull(us.campaign);
		Assert.True(ChooseProducible.Score(home, us, reserve.unitType) > score);
		for (int i = 0; i < 5; i++) {
			await CampaignAI.Muster(us, new());
			reserve.OnBeginTurn();
			game.turn++;
		}
		Assert.Same(home.location, reserve.location);
		Assert.Contains(rear.location.unitsOnTile, u => u.owner == us && u.isFortified);
		Assert.Contains(home.location.unitsOnTile, u => u.owner == us && u.isFortified);
		CampaignAI.Review(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		game.turn += 11;
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
	}

	[Fact]
	public void IgnoresUnscoutedCitiesAndPrefersAWeakerNeighbor() {
		City rival = CityInteractions.BuildCity(game.map.tileAt(home.location.XCoordinate, home.location.YCoordinate + 6), other, "Rival");
		us.EnsureRelationshipExists(other);
		for (int i = 0; i < 6; i++) {
			Spawn(other, "Infantry", rival.location);
		}
		us.tileKnowledge.knownTiles.Remove(objective.location);
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		us.tileKnowledge.AddTileToKnown(objective.location, true);
		Prepare();
		Assert.Equal(enemy.id, us.campaign.Enemy);
	}

	[Theory]
	[InlineData("peace")]
	[InlineData("alliance")]
	[InlineData("passage")]
	[InlineData("pact")]
	[InlineData("other war")]
	[InlineData("lost target")]
	[InlineData("lost base")]
	[InlineData("treasury")]
	[InlineData("stronger army")]
	public void RechecksConditionsBeforeAttacking(string change) {
		Prepare();
		game.turn += 6;
		us.EnsureRelationshipExists(other);
		switch (change) {
			case "peace":
				PlayerRelationship.RegisterMultiTurnDeal(us, enemy, new MultiTurnDeal(DealType.DiplomaticAgreement,
					DealSubType.Peace, DealDetails.Exchange, turnStartDeal: game.turn));
				break;
			case "alliance":
				us.alliance = enemy.alliance = new Alliance(1, "League");
				break;
			case "passage":
				PlayerRelationship.RegisterMultiTurnDeal(us, enemy, new MultiTurnDeal(DealType.DiplomaticAgreement,
					DealSubType.RightOfPassage, DealDetails.Exchange, turnStartDeal: game.turn));
				break;
			case "pact":
				enemy.EnsureRelationshipExists(other);
				PlayerRelationship.RegisterMultiTurnDeal(enemy, other, MultiTurnDeal.DEFAULT_MUTUAL_PROTECTION_PACT);
				for (int i = 0; i < 5; i++) {
					Spawn(other, "Infantry", Offset(2));
				}
				break;
			case "other war":
				other.DeclareWarOn(us, game.turn);
				break;
			case "lost target":
				CityInteractions.CaptureCity(other, objective);
				Assert.Same(other, objective.owner);
				break;
			case "lost base":
				CityInteractions.CaptureCity(other, home);
				break;
			case "treasury":
				us.gold = 0;
				PlayerRelationship.RegisterMultiTurnDeal(us, other, new MultiTurnDeal(DealType.DiplomaticAgreement,
					DealSubType.GoldPerTurn, DealDetails.Outbound, goldPerTurn: 100, turnStartDeal: game.turn));
				Assert.True(us.CalculateGoldPerTurn() < 0);
				break;
			case "stronger army":
				for (int i = 0; i < 5; i++) {
					Spawn(enemy, "Infantry", objective.location);
				}
				break;
		}
		CampaignAI.Review(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		Assert.Null(us.campaign);
	}

	[Fact]
	public void UnreachableTargetsAndUnmetNationsAreNotCandidates() {
		us.tileKnowledge.knownTiles.ExceptWith(objective.location.neighbors.Values);
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		us.tileKnowledge.AddTilesToKnown(objective.location.neighbors.Values, true);
		us.playerRelationships.Remove(enemy.id);
		enemy.playerRelationships.Remove(us.id);
		CampaignAI.Review(us, game);
		Assert.Null(us.campaign);
		Assert.False(us.playerRelationships.ContainsKey(enemy.id));
	}

	[Fact]
	public void HealthyReinforcementsAreRequiredEvenWhenOurMilitaryIsStronger() {
		Prepare();
		foreach (var soldier in home.location.unitsOnTile.Where(u => u.unitType.name == "Swordsman")) {
			soldier.hitPointsRemaining = 1;
		}
		game.turn += 6;
		CampaignAI.Review(us, game);
		Assert.True(us.IsAtPeaceWith(enemy));
		Assert.False(us.campaign.Launched);
	}

	[Fact]
	public void SaveRoundTripPreservesTargetAndPreparationTime() {
		Prepare();
		var restored = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(restored);
		var ai = restored.GetPlayer(us.id);
		Assert.Equal(us.campaign, ai.campaign);
		restored.turn += 5;
		CampaignAI.Review(ai, restored);
		Assert.True(PlayerRelationship.AtWar(ai, restored.GetPlayer(enemy.id)));
	}
}
