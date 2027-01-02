using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using QueryCiv3;
using Xunit;

namespace EngineTests.GameData;

// Long-running opt-in test. Run each campaign in a separate process because the
// turn loop uses a global controller, queues and random generator.
public class ConquestsCampaignTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	public ConquestsCampaignTest(SaveGameFixture fixture) => this.fixture = fixture;

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private C7GameData.GameData Load(string number, out string file, out string difficulty, int seed = 123456, int? level = null) {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		var folder = Path.Combine(Civ3Location.GetCiv3Path(), "Conquests", "Conquests");
		Skip.IfNot(Directory.Exists(folder), "Conquests folder missing.");
		file = Directory.GetFiles(folder, number + " *.biq").SingleOrDefault();
		Skip.If(file == null, $"Conquest {number} missing.");
		var save = ImportCiv3.ImportBiq(file, PathUtils.defaultBicPath,
			mod => Path.GetFullPath(Path.Combine(folder, mod.Replace('\\', '/'), "Text", "PediaIcons.txt")),
			_ => Path.Combine(folder, "..", "Text", "Civilopedia.txt"));
		save.Seed = seed;
		save.RandomState = null;
		if (level is int index) {
			Assert.InRange(index, 0, save.Difficulties.Count - 1);
			save.GameDifficulty = save.Difficulties[index];
		}
		save.VictoryConditions.PreserveRandomSeed = true;
		difficulty = save.GameDifficulty.Name;
		return save.ToGameData(fixture.behaviors);
	}

	private C7GameData.GameData Scenario(string number) {
		var game = Load(number, out _, out _);
		EngineStorage.InitializeGameDataForTests(game);
		return game;
	}

	[SkippableTheory]
	[InlineData("1", 3)]
	[InlineData("2", 4)]
	[InlineData("3", 3)]
	[InlineData("4", 3)]
	[InlineData("5", 3)]
	[InlineData("6", 3)]
	[InlineData("7", 3)]
	[InlineData("8", 3)]
	[InlineData("9", 3)]
	[InlineData("Intro1", 3)]
	[InlineData("Intro2", 2)]
	[InlineData("Intro3", 3)]
	public void ScenarioRoadRateAndStartingMovement(string number, int rate) {
		var game = Scenario(number);
		var road = game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.ROAD);
		Assert.Equal(1f / rate, road.movementCost);
		Assert.Equal(0, game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.RAILROAD).movementCost);
		Assert.NotEmpty(game.mapUnits);
		Assert.All(game.mapUnits, u => Assert.Equal(u.MaxMovementPoints(), u.movementPoints.remaining));
	}

	[SkippableTheory]
	[InlineData("2", "BLDG_Great_Wall")]
	[InlineData("4", "BLDG_Great_Wall")]
	[InlineData("5", "BLDG_Art_of_War")]
	[InlineData("7", "BLDG_Great_Wall")]
	[InlineData("Intro2", "BLDG_Art_of_War")]
	public void ScenarioWonderDoublesWalls(string number, string entry) {
		var game = Reload(Save(Scenario(number)));
		EngineStorage.InitializeGameDataForTests(game);
		var wonder = game.Buildings.Single(b => b.civilopediaEntry == entry);
		var walls = game.Buildings.Single(b => b.civilopediaEntry == "BLDG_Walls");
		var tile = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && t.unitsOnTile.Count == 0
			&& t.GetTilesWithinRankDistance(3).All(n => Tile.IsTileValid(n) && !n.HasCity() && n.OwningPlayer() == null));
		var town = CityInteractions.BuildCity(tile, game.players.First(p => !p.isBarbarians), "Test");
		double Defense() => town.GetDefenseBonuses().Sum(b => b.amount);
		double unwalled = Defense();
		town.AddBuilding(walls);
		Assert.Equal(unwalled + 0.5, Defense(), 6);
		town.AddBuilding(wonder);
		// Mesoamerica's wonder only works under one government.
		if (wonder.requiredGovernment != null) {
			town.owner.government = game.governments.First(g => g.id != wonder.requiredGovernment.id);
			Assert.Equal(unwalled + 0.5, Defense(), 6);
			town.owner.government = wonder.requiredGovernment;
		}
		Assert.Equal(unwalled + 1, Defense(), 6);
	}

	// The editor leaves the Celts of Fall of Rome and the Spanish of Age of
	// Discovery without a palace. Conquests puts it in their first city.
	[SkippableTheory]
	[InlineData("2", null)]
	[InlineData("3", "Dalraida")]
	[InlineData("4", null)]
	[InlineData("6", "Salamanca")]
	[InlineData("8", null)]
	[InlineData("9", null)]
	[InlineData("Intro2", "Tenochtitlan")]
	public void EveryScenarioNationWithCitiesStartsWithOneCapital(string number, string without) {
		var game = Scenario(number);
		foreach (var player in game.players.Where(p => p.cities.Count > 0 && !p.isBarbarians)) {
			var capital = Assert.Single(player.cities, c => c.IsCapital());
			Assert.Single(capital.constructed_buildings, b => b.building.isCenterOfEmpire);
		}
		if (without != null)
			Assert.True(game.cities.Single(c => c.name == without).IsCapital());
	}

	private static byte[] Save(C7GameData.GameData game) =>
		System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(SaveGame.FromGameData(game), IosSaveJson.Options);

	private C7GameData.GameData Reload(byte[] bytes) {
		var game = System.Text.Json.JsonSerializer.Deserialize<SaveGame>(bytes, IosSaveJson.Options).ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		return game;
	}

	// Start one turn before the actual BIQ limit. Exercise the tie between
	// the calendar and a scenario victory on the same scoring pass.
	[SkippableTheory]
	[InlineData("1", typeof(WonderVictory))]
	[InlineData("2", typeof(TimeLimitVictory))]
	[InlineData("3", typeof(VictoryPointsVictory))]
	[InlineData("4", typeof(TimeLimitVictory))]
	[InlineData("5", typeof(TimeLimitVictory))]
	[InlineData("5", typeof(CulturalVictory))]
	[InlineData("6", typeof(TimeLimitVictory))]
	[InlineData("7", typeof(DiplomaticVictory))]
	[InlineData("8", typeof(TimeLimitVictory))]
	[InlineData("9", typeof(TimeLimitVictory))]
	public void CampaignFinalScoringSurvivesReload(string number, Type expected) {
		var game = Scenario(number);
		game.turn = game.timeOptions.turnLimit - 1;
		var leader = game.players.Last(p => !p.isBarbarians && !p.defeated);
		game.history[leader.id.ToString()] = [new HistTurnRecord { Score = 1000 }];
		leader.victoryPoints = expected == typeof(VictoryPointsVictory) ? game.rules.VictoryPointLimit - 1 : 1;
		if (expected == typeof(CulturalVictory) && leader.cities.Count == 0) {
			var site = leader.units.First(u => u.unitType.isSettler).location;
			CityInteractions.BuildCity(site, leader, "Capital");
		}
		var side = Coalition.Members(game, leader).Select(p => p.id).ToHashSet();
		var checkpoint = Save(game);
		CheckResult(game);
		CheckResult(Reload(checkpoint));

		void CheckResult(C7GameData.GameData position) {
			EngineStorage.messagesToUI.Clear();
			TurnHandling.CheckVictory(position);
			Assert.False(position.gameOver);
			Assert.Empty(EngineStorage.messagesToUI.OfType<MsgVictory>());
			position.turn++;
			if (expected == typeof(WonderVictory))
				position.GreatWondersBuilt.UnionWith(WonderVictory.GreatWonders(position).Select(w => w.name));
			if (expected == typeof(VictoryPointsVictory)) position.GetPlayer(leader.id).victoryPoints++;
			if (expected == typeof(CulturalVictory)) {
				var builder = position.GetPlayer(leader.id);
				builder.cities.First().perPlayerCulture[builder] = position.rules.OneCityCultureWin;
			}
			if (expected == typeof(DiplomaticVictory)) position.unitedNations.secretaryGeneral = leader.id;
			TurnHandling.CheckVictory(position);
			TurnHandling.CheckVictory(position);
			var message = Assert.Single(EngineStorage.messagesToUI.OfType<MsgVictory>());
			Assert.IsType(expected, message.victory);
			Assert.True(side.SetEquals(message.winners.Select(p => p.id)));
			var finished = Reload(Save(position));
			Assert.True(finished.gameOver);
			Assert.True(side.SetEquals(finished.Winners().Select(p => p.id)));
			EngineStorage.messagesToUI.Clear();
			TurnHandling.CheckVictory(finished);
			Assert.Empty(EngineStorage.messagesToUI.OfType<MsgVictory>());
		}
	}

	// Controlled final leg using the real scenario's flag, goal, units
	// and scoring. The empty garrison is deliberate, not a campaign win.
	[SkippableFact]
	public async Task MiddleAgesEscortDeliversOnceAfterTakingTheShrine() {
		var game = Scenario("4");
		EngineStorage.animationsEnabled = false;
		Assert.True(game.victoryConditions.ReverseCaptureTheFlag);
		var goal = Assert.Single(VictoryPoints.Locations(game));
		var city = goal.cityAtTile;
		var flag = game.mapUnits.First(u => u.unitType.isFlag && !u.owner.isHuman && u.owner != city.owner);
		var us = flag.owner;
		var type = us.units.First(u => u.CanDefendOnLand() && u.CanAttack() && !u.unitType.immobile
			&& !u.unitType.isKing && !u.IsLoaded()).unitType;
		var start = goal.GetLandNeighbors().First(t => !t.HasCity() && !t.unitsOnTile.Any() && !t.IsImpassableTo(type));
		var escort = game.SpawnUnit(us, type, flag.location);
		ScenarioFlags.Visit(game, escort);
		Assert.NotNull(escort.flagOrigin);
		// Stage the expedition on the last square of the route.
		escort.location.unitsOnTile.Remove(escort);
		escort.location = start;
		start.unitsOnTile.Add(escort);
		escort.OnBeginTurn();
		var vanguard = game.SpawnUnit(us, type, start);
		vanguard.OnBeginTurn();
		us.tileKnowledge.AddTilesToKnown([start, goal], true);
		us.EnsureRelationshipExists(city.owner);
		us.DeclareWarOn(city.owner, game.turn);
		foreach (var unit in goal.unitsOnTile.ToList()) game.RemoveUnit(unit);
		Assert.Null(C7Engine.AI.UnitAI.VictoryLocationAI.Deliver(escort, game));
		await vanguard.Move(start.DirectionTo(goal));
		Assert.Same(us, goal.cityAtTile?.owner);
		int before = us.victoryPoints;
		C7GameData.UnitAI delivery = C7Engine.AI.UnitAI.VictoryLocationAI.Deliver(escort, game);
		Assert.NotNull(delivery);
		await delivery.PlayTurn(us, escort);
		Assert.Same(goal, escort.location);
		Assert.Null(escort.flagOrigin);
		Assert.True(game.rules.FlagPoints > 0);
		Assert.Equal(before + game.rules.FlagPoints, us.victoryPoints);
		ScenarioFlags.Visit(game, escort);
		Assert.Equal(before + game.rules.FlagPoints, us.victoryPoints);
	}

	[SkippableTheory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task MiddleAgesAiStormsTheGarrisonAndReturnsTheRelic(bool fromSea) {
		var game = Scenario("4");
		var goal = Assert.Single(VictoryPoints.Locations(game));
		var enemy = goal.cityAtTile.owner;
		Assert.Contains(goal.unitsOnTile, u => u.owner == enemy && u.CanDefendOnLand());
		var flag = game.mapUnits.First(u => u.unitType.isFlag && !u.owner.isHuman && u.owner != enemy);
		var us = flag.owner;
		var cavalry = game.unitPrototypes.First(t => t.IsLandUnit() && t.attack == 5 && t.defense == 3 && t.movement == 2);
		var battery = game.unitPrototypes.First(LandWarAI.IsArtillery);
		var shore = goal.GetLandNeighbors().First(t => !t.HasCity() && !t.unitsOnTile.Any()
			&& !t.IsImpassableTo(cavalry) && !t.IsImpassableTo(battery));
		// Start at the siege or on the Mediterranean approach. Leave the original
		// garrison, combat rolls and all orders (including delivery) to the game.
		var carrier = game.SpawnUnit(us, cavalry, flag.location);
		ScenarioFlags.Visit(game, carrier);
		Assert.NotNull(carrier.flagOrigin);
		carrier.location.unitsOnTile.Remove(carrier);
		var start = fromSea ? game.map.tileAt(81, 107) : shore;
		carrier.location = start;
		start.unitsOnTile.Add(carrier);
		var troops = Enumerable.Range(0, 7).Select(_ => game.SpawnUnit(us, cavalry, start)).ToList();
		var gun = game.SpawnUnit(us, battery, start);
		if (fromSea) {
			Assert.True(start.IsCoast());
			Assert.Equal(3, start.DistanceTo(goal));
			var galley = game.unitPrototypes.First(t => NavalWarAI.Transport(t) && t.capacity == 4 && t.attack == 2);
			var ships = Enumerable.Range(0, 3).Select(_ => game.SpawnUnit(us, galley, start)).ToList();
			void Board(MapUnit unit, MapUnit ship) {
				Assert.Contains(ship, unit.GetTransportsToBoard(start));
				unit.BoardTransport(ship);
			}
			Board(carrier, ships[0]);
			Board(gun, ships[1]);
			for (int i = 0; i < troops.Count; i++) Board(troops[i], ships[i / 3]);
			us.tileKnowledge.AddTilesToKnown(goal.GetTilesWithinTileSquare(3).Where(Tile.IsTileValid), true);
		} else {
			us.tileKnowledge.AddTilesToKnown([shore, goal], true);
		}
		us.EnsureRelationshipExists(enemy);
		us.DeclareWarOn(enemy, game.turn);
		us.campaign = new(enemy.id, goal.cityAtTile.id, us.cities.First().id, game.turn, true, true,
			FirstLandingTurn: fromSea ? null : game.turn);
		int deliveries = 0;
		int landings = 0;
		int before = us.victoryPoints;
		bool animations = EngineStorage.animationsEnabled;
		try {
			EngineStorage.animationsEnabled = false;
			game.scenarioTrace = (p, e) => {
				if (p == us && e.StartsWith("delivered/")) deliveries++;
				if (p == us && e.StartsWith("landed/")) landings++;
			};
			for (int i = 0; i < 6 && deliveries == 0; i++, game.turn++) {
				foreach (var u in us.units) u.OnBeginTurn();
				await PlayerAI.DoUnitActions(us);
				if (fromSea && i == 0) {
					Assert.Same(enemy, goal.cityAtTile?.owner);
					Assert.True(carrier.IsLoaded());
					Assert.False(gun.IsLoaded());
					Assert.Equal(0, deliveries);
				}
			}
			if (fromSea) Assert.Equal(7, landings);
			Assert.Same(us, goal.cityAtTile?.owner);
			Assert.Same(goal, carrier.location);
			Assert.Null(carrier.flagOrigin);
			Assert.Equal(1, deliveries);
			Assert.True(us.victoryPoints >= before + game.rules.FlagPoints);
		} finally {
			game.scenarioTrace = null;
			EngineStorage.animationsEnabled = animations;
		}
	}

	[SkippableFact]
	public void FallOfRomePlagueUsesTheCampaignCalendar() {
		var game = Scenario("3");
		var plague = game.plague;
		Assert.NotNull(plague);
		int count = game.cities.Sum(c => c.residents.Count);
		for (; game.turn <= game.timeOptions.turnLimit; game.turn++) {
			plague.DoTurn(game);
			int after = game.cities.Sum(c => c.residents.Count);
			plague.DoTurn(game);
			Assert.Equal(after, game.cities.Sum(c => c.residents.Count));
		}
		Assert.InRange(plague.Occurrences, 1, plague.MaxOccurrences);
		Assert.True(game.cities.Sum(c => c.residents.Count) < count);
		Assert.All(game.cities, c => Assert.NotEmpty(c.residents));
	}

	[SkippableTheory]
	[InlineData("3")]
	[InlineData("4")]
	[InlineData("Intro3")]
	public void CampaignPlagueResumesWithTheSameLossesAndRandomState(string number) {
		var game = Scenario(number);
		var plague = game.plague;
		Assert.NotNull(plague);
		while (game.turn < game.timeOptions.turnLimit && plague.Affected.Count == 0) {
			game.turn++;
			plague.DoTurn(game);
		}
		Assert.NotEmpty(plague.Affected);
		var checkpoint = Save(game);
		// No production or AI orders between checks. The same city and
		// garrison order must consume the same draws after reloading.
		static string[] Replay(C7GameData.GameData position) {
			var trace = new System.Collections.Generic.List<string>();
			var outbreak = position.plague;
			var state = position.RandomState;
			outbreak.DoTurn(position);
			Assert.Equal(state, position.RandomState);
			while (outbreak.ActiveUntil != null && position.turn < position.timeOptions.turnLimit) {
				position.turn++;
				outbreak.DoTurn(position);
				trace.Add($"{position.turn}/{position.RandomState}/{outbreak.NextStart}/{outbreak.ActiveUntil}");
				trace.AddRange(position.cities.Select(c => $"{c.id}/{c.residents.Count}"));
				trace.AddRange(outbreak.LossCounters.OrderBy(c => c.Key).Select(c => $"{c.Key}/{c.Value}"));
				trace.AddRange(position.mapUnits.Select(u => u.id.ToString()));
			}
			return trace.ToArray();
		}
		var expected = Replay(game);
		Assert.NotEmpty(expected);
		Assert.Equal(expected, Replay(Reload(checkpoint)));
	}

	[SkippableFact]
	public void PacificScoresOccupiedLocationsPerPlayer() {
		var game = Scenario("9");
		var held = VictoryPoints.Locations(game).Select(VictoryPoints.Holder).Where(p => p != null).ToList();
		Assert.NotEmpty(held);
		Assert.True(game.rules.VictoryLocationPoints > 0);
		var scores = game.players.ToDictionary(p => p, p => p.victoryPoints);
		VictoryPoints.DoTurn(game);
		foreach (var p in game.players)
			Assert.Equal(scores[p] + held.Count(h => h == p) * game.rules.VictoryLocationPoints, p.victoryPoints);
	}

	[SkippableFact]
	public void DiscoveryCannotResearchAnEditorOnlyMarker() {
		var game = Scenario("6");
		var player = game.players.First(p => !p.isBarbarians);
		var marker = game.techs.First(t => t.IsHidden && !player.HasTech(t.id));
		Assert.DoesNotContain(marker, player.GetAvailableTechsToResearch(game.techs));
		player.CalculateFreshTechQueueAndAssignNewCurrent(marker);
		Assert.DoesNotContain(marker, player.ResearchQueue);
		player.freeTechsRemaining = 1;
		Assert.False(player.ClaimFreeTech(game, marker));
		Assert.Equal(1, player.freeTechsRemaining);
	}

	[SkippableFact]
	public void DiscoveryReplansOnlyAfterAResourceIsKnownAndPreservesWonders() {
		var game = Scenario("6");
		var producer = game.Buildings.First(b => C7Engine.AI.ScenarioAI.ProducesTreasure(b)
			&& b.requiredResources.Count == 1 && b.requiredResources.First().Prerequisite != null);
		var city = game.cities.First(c => c.IsCapital() && !c.owner.isBarbarians);
		var player = city.owner;
		player.isHuman = false;
		city.ClearProductionQueue();
		var resource = producer.requiredResources.Single();
		city.location.Resource = resource;
		game.InvalidateCachedTradeNetwork();
		player.tileKnowledge.AddTileToKnown(city.location, true);
		player.knownTechs.Remove(resource.Prerequisite);
		Assert.False(producer.CanProduce(city, city.GetAccessibleResources(game)));
		player.knownTechs.Add(resource.Prerequisite);
		player.knownTechs.Add(producer.requiredTech.id);
		Assert.True(producer.CanProduce(city, city.GetAccessibleResources(game)));
		var guard = game.unitPrototypes.First(u => u.IsLandUnit() && u.defense > 0 && !u.isKing && !u.isWorker && !u.isSettler);
		game.SpawnUnit(player, guard, city.location);
		var wonder = game.Buildings.First(b => b.IsGreatWonder());
		city.SetItemBeingProduced(wonder);
		C7Engine.AI.ScenarioAI.ReviewTreasureOrders(player, game);
		Assert.Same(wonder, city.itemBeingProduced);
		city.SetItemBeingProduced(guard);
		city.SetStoredShields(0);
		C7Engine.AI.ScenarioAI.ReviewTreasureOrders(player, game);
		Assert.True(city.itemBeingProduced is Building b && C7Engine.AI.ScenarioAI.ProducesTreasure(b));
		// One turn to build, three to produce and one for pickup.
		game.turn = game.timeOptions.turnLimit - 5;
		producer.unitFrequency = 3;
		city.SetStoredShields(player.ShieldCost(producer) - 1);
		Assert.True(C7Engine.AI.ScenarioAI.BuildingBonus(game, city, producer) > 0);
		producer.unitFrequency++;
		Assert.Equal(0, C7Engine.AI.ScenarioAI.BuildingBonus(game, city, producer));

		// Rushing saves a turn. Don't pay if pickup would be too late.
		city.SetItemBeingProduced(producer);
		player.government.hurryingType = Government.HurryProductionType.PaidLabor;
		player.gold = 100000;
		int cost = player.ShieldCost(producer);
		city.SetStoredShields(cost - city.CurrentProductionYield().useful - 1);
		Assert.Equal(2, city.TurnsToProduce(producer));
		ScenarioAI.ReviewTreasureOrders(player, game);
		Assert.True(city.shieldsStored < cost);
		producer.unitFrequency--;
		ScenarioAI.ReviewTreasureOrders(player, game);
		Assert.Equal(cost, city.shieldsStored);
	}

	[SkippableFact]
	public void DiscoveryProducesTreasureWithRequiredResources() {
		var game = Scenario("6");
		var city = game.cities.First(c => c.IsCapital() && !c.owner.isBarbarians);
		var producer = game.Buildings.First(b => b.unitProduced?.isFlag == true && b.requiredResources.Any());
		Assert.True(producer.unitFrequency > 0);
		city.AddBuilding(producer);
		for (int i = 1; i < producer.unitFrequency; i++) WonderEffects.ProduceUnits(game, city, []);
		int Count() => city.location.unitsOnTile.Count(u => u.unitType == producer.unitProduced);
		int before = Count();
		WonderEffects.ProduceUnits(game, city, []);
		Assert.Equal(before, Count());
		WonderEffects.ProduceUnits(game, city, producer.requiredResources.ToHashSet());
		Assert.Equal(before + 1, Count());
	}

	[SkippableTheory]
	[InlineData("4", 500, 10000)]
	[InlineData("6", 200, 1000)]
	public void DeliverOnceAtScenarioGoal(string number, int gold, int points) {
		var game = Scenario(number);
		var capital = game.cities.First(c => c.IsCapital() && !c.owner.isBarbarians);
		var player = capital.owner;
		var goal = number == "4" ? VictoryPoints.Locations(game).Single() : capital.location;
		var source = game.map.tiles.First(t => t.IsLand() && t != goal && !t.HasCity() && !t.unitsOnTile.Any());
		var flag = game.SpawnUnit(player, game.unitPrototypes.First(p => p.isFlag), source);
		if (!game.rules.CaptureAnyFlag)
			flag.flagOrigin = new(flag.unitType.name, game.players.First(p => !p.isBarbarians && p != player).id, new(source));
		var escort = game.SpawnUnit(player, game.mapUnits.First(u => u.CanDefendOnLand()).unitType, source);
		int money = player.gold, score = player.victoryPoints;
		ScenarioFlags.Visit(game, escort);
		Assert.NotNull(escort.flagOrigin);
		Assert.Equal(score, player.victoryPoints);
		source.unitsOnTile.Remove(escort);
		escort.location = goal;
		goal.unitsOnTile.Add(escort);
		ScenarioFlags.Visit(game, escort);
		Assert.Null(escort.flagOrigin);
		ScenarioFlags.Visit(game, escort);
		Assert.Equal(money + gold, player.gold);
		Assert.Equal(score + points, player.victoryPoints);
	}

	[SkippableFact]
	public void ThreeSistersDroppedFlagReturnsHomeAndWinsOnceAfterReload() {
		var game = Scenario("Intro2");
		var goal = VictoryPoints.Locations(game).First();
		var flag = game.mapUnits.First(u => u.unitType.isFlag && u.location != goal && !u.owner.isBarbarians);
		var home = flag.location;
		var original = flag.owner;
		var rival = game.players.First(p => p != original && !p.isBarbarians && !p.defeated);
		var type = game.mapUnits.First(u => u.CanDefendOnLand() && !u.unitType.isKing && !u.unitType.isFlag).unitType;
		ScenarioFlags.Surrender(flag, rival);
		var escort = game.SpawnUnit(rival, type, home);
		ScenarioFlags.Visit(game, escort);
		Assert.Equal(original.id, escort.flagOrigin.Owner);
		game.RemoveUnit(escort);
		var replacement = game.SpawnUnit(rival, type, home);
		ScenarioFlags.Visit(game, replacement);
		Assert.Equal(original.id, replacement.flagOrigin.Owner);
		Assert.True(game.rules.VictoryPointLimit >= game.rules.FlagPoints);
		rival.victoryPoints = game.rules.VictoryPointLimit - game.rules.FlagPoints;
		int money = rival.gold;
		var loaded = Reload(Save(game));
		var courier = loaded.GetUnit(replacement.id);
		var destination = loaded.map.tileAt(goal.XCoordinate, goal.YCoordinate);
		var start = courier.location;
		int flags = loaded.mapUnits.Count(u => u.unitType.isFlag);
		start.unitsOnTile.Remove(courier);
		courier.location = destination;
		destination.unitsOnTile.Add(courier);
		EngineStorage.messagesToUI.Clear();
		ScenarioFlags.Visit(loaded, courier);
		ScenarioFlags.Visit(loaded, courier);
		Assert.Equal(money + 75, courier.owner.gold);
		Assert.Equal(loaded.rules.VictoryPointLimit, courier.owner.victoryPoints);
		Assert.Equal(flags + 1, loaded.mapUnits.Count(u => u.unitType.isFlag));
		Assert.Contains(start.unitsOnTile, u => u.unitType.isFlag && u.owner.id == original.id);
		Assert.Equal(rival.id, Assert.Single(EngineStorage.messagesToUI.OfType<MsgVictory>()).winner.id);
	}

	private sealed class WinningRolls : Random {
		public override double NextDouble() => 0;
	}

	[SkippableFact]
	public async Task MesoamericanCaptiveNeedsRitualAndBenefitsFromAltar() {
		var game = Scenario("5");
		var founder = game.mapUnits.First(u => u.unitType.isSettler && !u.owner.isBarbarians);
		var player = founder.owner;
		var rival = game.players.First(p => !p.isBarbarians && p != player);
		var city = CityInteractions.BuildCity(founder.location, player, player.GetNextCityName());
		player.isHuman = false;
		player.EnsureRelationshipExists(rival);
		if (player.IsAtPeaceWith(rival)) player.DeclareWarOn(rival, game.turn);
		var captor = game.SpawnUnit(player, game.unitPrototypes.First(p => p.enslaves && p.IsLandUnit() && p.attack > 0), city.location);
		var field = city.location.neighbors.Values.First(t => Tile.IsTileValid(t) && t.IsLand()
			&& !t.HasCity() && !t.unitsOnTile.Any() && !t.IsImpassableTo(captor.unitType));
		var loser = game.SpawnUnit(rival, game.unitPrototypes.First(p => p.IsLandUnit() && p.defense > 0
			&& p.movement == 1 && !p.isKing && !p.isWorker), field);
		captor.OnBeginTurn();
		var rng = C7GameData.GameData.rng;
		bool animations = EngineStorage.animationsEnabled;
		try {
			EngineStorage.animationsEnabled = false;
			C7GameData.GameData.rng = new WinningRolls();
			Assert.True(await captor.Move(city.location.DirectionTo(field)));
		} finally {
			EngineStorage.animationsEnabled = animations;
			C7GameData.GameData.rng = rng;
		}
		Assert.DoesNotContain(loser, game.mapUnits);
		Assert.Same(field, captor.location);
		var captive = Assert.Single(city.location.unitsOnTile, u => u.owner == player && u.IsCaptive());
		Assert.Equal(rival.civilization, captive.nationality);
		Assert.False(captive.movementPoints.canMove);
		Assert.Equal(0, Sacrifice.Culture(captive));
		game.turn++;
		captive.OnBeginTurn();
		var ritual = game.techs.Single(t => t.PermitsSacrifice);
		player.knownTechs.Remove(ritual.id);
		Assert.Equal(0, Sacrifice.Culture(captive));
		player.knownTechs.Add(ritual.id);
		int reward = Sacrifice.Culture(captive);
		Assert.True(reward > 0);
		city.AddBuilding(game.Buildings.First(b => b.doublesSacrifice));
		Assert.Equal(2 * reward, Sacrifice.Culture(captive));
		int culture = city.GetCulture();
		// Leave the workforce required by the AI in addition to the prisoner.
		var worker = game.unitPrototypes.First(p => p.isWorker);
		for (int i = 0; i < player.cities.Count; i++) game.SpawnUnit(player, worker, city.location);
		await C7Engine.AI.ScenarioAI.UseCaptives(player, new());
		Assert.DoesNotContain(captive, game.mapUnits);
		Assert.False(Sacrifice.Execute(captive, city, 2 * reward));
		Assert.Equal(culture + 2 * reward, city.GetCulture());
	}

	// Notes each side's points whenever the engine judges the victories. The
	// players before the controller still move once the game is decided, and
	// what they earn then doesn't count.
	private class Scoreboard : IVictory {
		public readonly System.Collections.Generic.Dictionary<ID, int> Points = new();
		public string Header() => "Scoreboard";
		public VictoryStatus Evaluate(Player player, C7GameData.GameData game) {
			// A new round of judging: forget those destroyed since the last one.
			if (Points.ContainsKey(player.id)) Points.Clear();
			Points[player.id] = VictoryPoints.OfSide(game, player);
			return new VictoryStatus { Player = player };
		}
		public bool HasVictory(VictoryStatus status) => false;
		public System.Collections.Generic.IEnumerable<string[]> GenerateStatusRows(VictoryStatus status, System.Collections.Generic.List<VictoryStatus> rivals) => [];
	}

	[SkippableFact]
	public async Task PlayToVictory() {
		var number = Environment.GetEnvironmentVariable("OC3_CAMPAIGN");
		Skip.If(string.IsNullOrEmpty(number), "Set OC3_CAMPAIGN to a campaign number (1-9).");
		Assert.InRange(int.Parse(number), 1, 9);
		int seed = int.Parse(Environment.GetEnvironmentVariable("OC3_SEED") ?? "123456");
		Assert.InRange(seed, 0, int.MaxValue);
		int? level = Environment.GetEnvironmentVariable("OC3_DIFFICULTY") is string index ? int.Parse(index) : null;
		var game = Load(number, out var file, out var difficulty, seed, level);
		Assert.Equal(seed, game.seed);
		if (level.HasValue) Assert.Equal(level.Value, game.DifficultyIndex);
		var previous = EngineStorage.uiControllerID;
		bool animations = EngineStorage.animationsEnabled;
		EngineStorage.InitializeGameDataForTests(game);
		var scoreboard = new Scoreboard();
		game.victories.Insert(0, scoreboard);
		var controller = game.players.First(p => !p.isBarbarians && !p.defeated);
		foreach (var p in game.players) p.isHuman = false;
		var path = Environment.GetEnvironmentVariable("OC3_CAMPAIGN_LOG") ?? $"campaign-{number}.tsv";
		using var log = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
		log.WriteLine($"# {Path.GetFileName(file)} limit={game.timeOptions.turnLimit} seed={game.seed} difficulty={difficulty}");
		var events = new System.Collections.Generic.List<string>();
		int CountFlags() => game.mapUnits.Count(u => u.unitType.isFlag || u.flagOrigin != null);
		int outstanding = CountFlags();
		game.scenarioTrace = (player, detail) => {
			events.Add($"{player.civilization.name}/{detail}");
			if (detail.StartsWith("lost/") || detail.StartsWith("delivered/")) outstanding--;
		};
		log.WriteLine("turn\tcities\tunits\tplagues\tinfected\tflags\tescorts\tpoints\tlocations\tvictory\twinners\tobjectives\tevents");
		try {
			EngineStorage.animationsEnabled = false;
			EngineStorage.uiControllerID = controller.id;
			var producers = game.Buildings.Where(C7Engine.AI.ScenarioAI.ProducesTreasure).ToList();
			var seen = new System.Collections.Generic.HashSet<(ID, string)>();
			TurnHandling.OnBeginTurn();
			TurnHandling.InitTurnData();
			bool starting = true;
			while (!game.gameOver) {
				int before = game.turn;
				Assert.True(before < game.timeOptions.turnLimit, $"No victory by turn {before}");
				if (!starting) {
					TurnHandling.OnEndTurn(controller);
					controller.hasPlayedThisTurn = true;
				}
				await TurnHandling.AdvanceTurn();
				if (starting) {
					starting = false;
					// A controller sitting out the opening round (Pacific)
					// receives its first prompt after turn one has finished.
					if (game.turn == before) continue;
				}
				foreach (var building in producers) {
					foreach (var p in game.players.Where(p => !p.isBarbarians && !p.defeated)) {
						void First(string eventName) {
							string key = $"{eventName}/{building.name}";
							if (seen.Add((p.id, key))) game.scenarioTrace(p, key);
						}
						if (!p.HasRequiredTechnology(building)) continue;
						First("treasure-tech");
						if (p.cities.Any(c => c.itemBeingProduced == building)) First("treasure-build");
						if (p.cities.Any(c => c.ActiveBuildings().Contains(building))) First("treasure-ready");
					}
				}
				var result = EngineStorage.messagesToUI.OfType<MsgVictory>().SingleOrDefault();
				EngineStorage.messagesToUI.Clear();
				var holders = VictoryPoints.Locations(game).Select(t => VictoryPoints.Holder(t)?.civilization.name ?? "-");
				var campaigns = game.players.Where(p => !p.defeated && p.campaign != null)
					.Select(p => (player: p, city: game.GetPlayer(p.campaign.Enemy)?.cities.Find(c => c.id == p.campaign.Objective)))
					.Where(o => o.city != null).ToList();
				foreach (var (player, city) in campaigns.Where(o => ScenarioAI.RelicObjective(o.player, o.city.location))) {
					var port = player.cities.Find(c => c.id == player.campaign.Muster)?.location;
					var guns = player.units.Where(u => LandWarAI.IsArtillery(u.unitType)).ToList();
					int ready = guns.Count(u => !u.IsLoaded() && u.location == port);
					int afloat = guns.Count(u => u.IsLoaded() && u.location.IsWater());
					int inRange = guns.Count(u => !u.IsLoaded() && u.location.DistanceTo(city.location) <= u.unitType.bombardRange);
					game.scenarioTrace(player, $"artillery/{city.name}/{guns.Count}/{ready}/{afloat}/{inRange}");
					if (player.campaign.Relief is { } column) {
						var distances = player.units.Where(u => column.Troops.Contains(u.id) && !u.IsLoaded())
							.Select(u => u.location.DistanceTo(city.location)).Order();
						game.scenarioTrace(player, $"relief-march/{city.name}/{column.Distance}/{string.Join(",", distances)}");
					}
				}
				var objectives = campaigns
					.Select(o => $"{o.player.civilization.name}/{o.city.name}/{(o.player.campaign.Overseas ? "sea" : "land")}/{(o.player.campaign.Launched ? "attack" : "prepare")}");
				log.WriteLine(string.Join("\t", game.turn, game.cities.Count, game.mapUnits.Count,
					game.plague?.Occurrences ?? 0, game.plague?.Affected.Count ?? 0,
					game.mapUnits.Count(u => u.unitType.isFlag), game.mapUnits.Count(u => !u.unitType.isFlag && u.flagOrigin != null),
					game.players.Sum(p => (long)p.victoryPoints), string.Join(",", holders),
					result?.victory.GetType().Name, string.Join(",", game.Winners().Select(p => p.civilization.name)),
					string.Join(",", objectives), string.Join(" | ", events)));
				if (number == "4" && !game.rules.RespawnFlags && producers.Count == 0)
					Assert.Equal(outstanding, CountFlags());
				events.Clear();
				// A destroyed town must not survive in a player's production or defense list.
				var towns = game.players.SelectMany(p => p.cities).ToHashSet();
				Assert.True(towns.SetEquals(game.cities), $"City roster mismatch on turn {game.turn}");
				Assert.All(game.cities, c => Assert.Same(c, c.location.cityAtTile));
				Assert.Equal(before + 1, game.turn);
				Assert.Equal(game.gameOver, result != null);
			}
			Assert.NotNull(game.winner);
			Assert.NotEmpty(game.Winners());
			Assert.True(game.turn <= game.timeOptions.turnLimit);
			if (game.turn == game.timeOptions.turnLimit && VictoryPoints.On(game)) {
				Assert.Equal(scoreboard.Points.Values.Max(), scoreboard.Points[game.winner.id]);
			}
		} finally {
			game.scenarioTrace = null;
			EngineStorage.messagesToUI.Clear();
			EngineStorage.uiControllerID = previous;
			EngineStorage.animationsEnabled = animations;
		}
	}
}
