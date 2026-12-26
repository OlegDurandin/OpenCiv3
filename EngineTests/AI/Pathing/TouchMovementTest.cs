using System.Linq;
using System.Threading.Tasks;
using C7.Map;
using C7Engine;
using C7Engine.Pathing;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI.Pathing;

public class TouchMovementTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly C7GameData.GameData game;
	private readonly Player player;
	private readonly Tile start, middle, goal;
	private readonly SaveGameFixture fixture;

	public TouchMovementTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.animationsEnabled = false;
		player = game.players.First(p => p.isHuman);
		middle = game.map.tiles.First(t => t.IsLand() && t.OwningPlayer() == null && !t.unitsOnTile.Any()
			&& t.neighbors.Values.All(n => Tile.IsTileValid(n) && n.IsLand() && n.OwningPlayer() == null
				&& !n.unitsOnTile.Any() && !t.HasRiverCrossing(t.DirectionTo(n))));
		start = middle.neighbors[TileDirection.WEST];
		goal = middle.neighbors[TileDirection.EAST];
		player.tileKnowledge.AddTilesToKnown([start, middle, goal], false);
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	[Fact]
	public void PencilReportsTheOwnerWithoutAnAttackerAndPrioritizesEnemies() {
		var rival = game.players.First(p => !p.isHuman && !p.isBarbarians);
		var warrior = game.unitPrototypes.Single(t => t.name == "Warrior");
		game.SpawnUnit(rival, warrior, middle);
		player.tileKnowledge.activeTiles.Add(middle);
		int contacts = player.playerRelationships.Count;
		var peaceful = Assert.Single(TouchIntel.Inspect(player, middle, MapUnit.NONE));
		Assert.Same(rival, peaceful.Owner);
		Assert.Equal(TouchIntel.Relation.Peace, peaceful.Status);
		Assert.Equal(contacts, player.playerRelationships.Count);

		player.EnsureRelationshipExists(rival);
		player.DeclareWarOn(rival, game.turn);
		game.SpawnUnit(rival, warrior, middle);
		var own = game.SpawnUnit(player, warrior, middle);
		var rows = TouchIntel.Inspect(player, middle, own);
		Assert.Equal(2, rows.Length);
		Assert.Equal(TouchIntel.Relation.Enemy, rows[0].Status);
		Assert.Same(rival, rows[0].Owner);
		Assert.Equal(2, rows[0].Count);
		Assert.Equal(TouchIntel.Relation.Own, rows[1].Status);
		player.tileKnowledge.activeTiles.Remove(middle);
		Assert.Empty(TouchIntel.Inspect(player, middle, own));
	}

	[Fact]
	public void PencilUsesTheWorkersCurrentOwnerAndRespectsLockedAlliances() {
		var ally = game.players.First(p => !p.isHuman && !p.isBarbarians);
		ally.alliance = player.alliance = new Alliance(1, "League");
		var worker = game.SpawnUnit(ally, game.unitPrototypes.Single(t => t.name == "Worker"), middle);
		worker.nationality = player.civilization;
		player.tileKnowledge.activeTiles.Add(middle);

		var row = Assert.Single(TouchIntel.Inspect(player, middle, null));
		Assert.Same(ally, row.Owner);
		Assert.Equal(TouchIntel.Relation.Ally, row.Status);
	}

	[Fact]
	public void PencilDoesNotRevealCargoSubmarinesOrPrivateerFlags() {
		var rival = game.players.First(p => !p.isHuman && !p.isBarbarians);
		MapUnit Place(string name) => game.SpawnUnit(rival, game.unitPrototypes.Single(t => t.name == name), middle);
		var ship = Place("Galley");
		Place("Warrior").loadedOnUnitId = ship.id;
		Place("Submarine");
		Place("Privateer");
		player.tileKnowledge.activeTiles.Add(middle);
		var rows = TouchIntel.Inspect(player, middle, null);
		Assert.Equal(2, rows.Length);
		Assert.All(rows, row => Assert.Equal(1, row.Count));
		Assert.Null(Assert.Single(rows.Where(r => r.Status == TouchIntel.Relation.Unidentified)).Owner);
		Assert.Same(rival, Assert.Single(rows.Where(r => r.Status == TouchIntel.Relation.Peace)).Owner);
	}

	[Fact]
	public void PencilOnlyShowsTheTopDefenderInAForeignCity() {
		var rival = game.players.First(p => !p.isHuman && !p.isBarbarians);
		CityInteractions.BuildCity(middle, rival, "Town");
		game.SpawnUnit(rival, game.unitPrototypes.Single(t => t.name == "Worker"), middle);
		var guard = game.SpawnUnit(rival, game.unitPrototypes.Single(t => t.name == "Spearman"), middle);
		player.tileKnowledge.activeTiles.Add(middle);
		var row = Assert.Single(TouchIntel.Inspect(player, middle, MapUnit.NONE));
		Assert.Equal(1, row.Count);
		Assert.Equal(guard.GetDisplayName(), row.Unit);
	}

	[Fact]
	public async Task BattleRejectsFogPeaceAndChangedAttackers() {
		var a = Spawn();
		var b = Spawn();
		player.tileKnowledge.activeTiles.Add(middle);
		var foreign = game.players.First(p => !p.isHuman && !p.isBarbarians);
		var guard = game.SpawnUnit(foreign, a.unitType, middle);
		Assert.Empty(TouchBattle.Targets(player, start, [a, b]));
		guard.RemoveFromPlay();
		var enemy = game.players.First(p => p.isBarbarians);
		guard = game.SpawnUnit(enemy, a.unitType, middle);
		player.tileKnowledge.activeTiles.Remove(middle);
		Assert.Empty(TouchBattle.Targets(player, start, [a, b]));
		player.tileKnowledge.activeTiles.Add(middle);
		var plan = Assert.Single(TouchBattle.Targets(player, start, [a, b]));
		Assert.All(plan.Forces, f => Assert.Equal(f.Unit.PreviewAttack(middle).WinChance, f.Chance));
		b.SkipTurn();
		Assert.Equal(0, (await TouchBattle.Execute(game, player, game.turn, start, plan)).Used);
		Assert.False(a.hasAttackedThisTurn);
	}

	[Fact]
	public async Task BattleChecksOddsBeforeSpendingMovesAndStopsOnFirstLoss() {
		var a = Spawn();
		var b = Spawn();
		var type = game.unitPrototypes.Single(t => t.name == "Spearman");
		var guard = game.SpawnUnit(game.players.First(p => p.isBarbarians), type, middle);
		player.tileKnowledge.activeTiles.Add(middle);
		var open = TouchBattle.Opening(a, guard);
		guard.isFortified = true;
		Assert.True(TouchBattle.Opening(a, guard).Defense > open.Defense);
		middle.riverWest = true;
		var crossing = TouchBattle.Opening(a, guard);
		Assert.True(crossing.River);
		Assert.Equal(guard.StrengthVersus(a, CombatRole.Defense, TileDirection.EAST), crossing.Defense);
		type.defense = 100000;
		a.hitPointsRemaining = b.hitPointsRemaining = 1;
		var plan = Assert.Single(TouchBattle.Targets(player, start, [a, b]));
		var state = game.RandomState;
		var stop = await TouchBattle.Execute(game, player, game.turn, start, plan, TouchBattle.Limit.EvenOdds);
		Assert.Equal(new TouchBattle.Result(0, 0, TouchBattle.Limit.EvenOdds), stop);
		Assert.Equal(state, game.RandomState);
		Assert.True(a.CanBeActive() && b.CanBeActive());
		var reverse = plan with { Forces = plan.Forces.Reverse().ToArray() };
		var loss = await TouchBattle.Execute(game, player, game.turn, start, reverse, TouchBattle.Limit.FirstLoss);
		Assert.Equal(new TouchBattle.Result(1, 1, TouchBattle.Limit.FirstLoss), loss);
		Assert.DoesNotContain(b, player.units);
		Assert.True(a.CanBeActive());
	}

	[Fact]
	public async Task BattleStopsOnCaptureAndKeepsReservesInPlace() {
		var a = Spawn();
		var b = Spawn();
		game.SpawnUnit(game.players.First(p => p.isBarbarians), Spawn("Worker").unitType, middle);
		player.tileKnowledge.activeTiles.Add(middle);
		var plan = Assert.Single(TouchBattle.Targets(player, start, [a, b]));
		Assert.Equal(0, (await TouchBattle.Execute(game, player, game.turn + 1, start, plan)).Used);
		Assert.Equal(1, (await TouchBattle.Execute(game, player, game.turn, start, plan)).Used);
		Assert.Same(middle, a.location);
		Assert.True(b.CanBeActive());
		Assert.Same(start, b.location);
	}

	[Fact]
	public async Task BattleUsesOnlyEligibleGunsAndStopsWhenThereIsNothingToHit() {
		var a = Spawn("Catapult");
		var b = Spawn("Catapult");
		var guard = game.SpawnUnit(game.players.First(p => p.isBarbarians), Spawn().unitType, middle);
		guard.hitPointsRemaining = 3;
		player.tileKnowledge.activeTiles.Add(middle);
		var plan = Assert.Single(TouchBattle.Targets(player, start, [a, b]));
		Assert.Equal(TouchBattle.Mode.Fire, plan.Mode);
		Assert.Equal(2, (await TouchBattle.Execute(game, player, game.turn, start, plan)).Used);
		Assert.All(new[] { a, b }, u => Assert.True(u.hasAttackedThisTurn));
		guard.hitPointsRemaining = 1;
		Assert.Empty(TouchBattle.Targets(player, start, [Spawn("Catapult")]));
	}

	[Fact]
	public async Task BattleAllowsOnlyAmphibiousPassengersOnHostileBeach() {
		start.baseTerrainType = start.overlayTerrainType = game.map.tiles.First(t => t.IsCoast()).baseTerrainType;
		var ship = Spawn("Galley");
		var marine = Spawn();
		marine.unitType.amphibious = true;
		var regular = Spawn("Spearman");
		marine.BoardTransport(ship);
		regular.BoardTransport(ship);
		game.SpawnUnit(game.players.First(p => p.isBarbarians), Spawn("Worker").unitType, middle);
		player.tileKnowledge.activeTiles.Add(middle);
		var plan = Assert.Single(TouchBattle.Targets(player, start, [marine, regular]));
		Assert.Equal(TouchBattle.Mode.Landing, plan.Mode);
		Assert.Same(marine, Assert.Single(plan.Forces).Unit);
		Assert.Equal(1, (await TouchBattle.Execute(game, player, game.turn, start, plan)).Used);
		Assert.True(regular.IsLoadedIn(ship));
		Assert.Same(middle, marine.location);
		Assert.False(marine.IsLoaded());
	}

	[Fact]
	public async Task WorkCrewRechecksEveryWorkerBeforeStarting() {
		var plans = new TouchWorks();
		var a = Spawn("Worker");
		var b = Spawn("Worker");
		var road = game.Terraforms.First(t => t.ProvidesRoad());
		Assert.True(TouchWorks.Turns(start, [a, b], road) <= a.TurnsToCompleteTerraform(road));
		b.SkipTurn();
		Assert.False(await plans.Start(game, game.turn, player, [a, b], start, road));
		Assert.Null(a.WorkerJob);
		b.OnBeginTurn();
		Assert.True(await plans.Start(game, game.turn, player, [a, b], start, road));
		Assert.True(start.IsRoaded() || (a.WorkerJob == road && b.WorkerJob == road));
	}

	[Fact]
	public async Task DefenseOnlyCallsAvailableNearbyFightersAndChecksTheCityAgain() {
		var city = CityInteractions.BuildCity(middle, player, "Home");
		var guard = Spawn("Spearman");
		var watch = Spawn();
		watch.Sentry(enemyOnly: true);
		Spawn("Worker");
		var busy = Spawn();
		busy.isAutomated = true;
		CityInteractions.BuildCity(goal, player, "Other");
		var other = game.SpawnUnit(player, guard.unitType, goal);
		other.OnBeginTurn();
		var plan = Assert.Single(TouchAtlas.Reserves(player, city));
		Assert.Same(guard, plan.Unit);
		Assert.False(await TouchAtlas.SendReserve(game, player, game.turn + 1, plan));
		guard.isFortified = true;
		Assert.False(await TouchAtlas.SendReserve(game, player, game.turn, plan));
		guard.Wake();
		var rival = game.players.First(p => p.isBarbarians);
		city.owner = rival;
		Assert.False(await TouchAtlas.SendReserve(game, player, game.turn, plan));
		city.owner = player;
		Assert.Same(start, guard.location);
		Assert.True(await TouchAtlas.SendReserve(game, player, game.turn, plan));
		Assert.Same(guard, Assert.Single(TouchAtlas.Guards(player, middle)));
		Assert.True(watch.IsOnSentry);
		Assert.Same(goal, other.location);
		Assert.False(await TouchAtlas.SendReserve(game, player, game.turn, plan));
	}

	[Fact]
	public async Task RoadCrewBuildsMissingLinkAndStopsAtExistingRoad() {
		var plans = new TouchWorks();
		var worker = Spawn("Worker");
		var town = CityInteractions.BuildCity(start, player, "From");
		var destination = CityInteractions.BuildCity(goal, player, "To");
		player.tileKnowledge.activeTiles.Add(middle);
		var road = game.Terraforms.First(t => t.ProvidesRoad());
		var path = TouchWorks.Roads(player, start, [worker], road).Single(p => p.City == destination);
		Assert.Equal(new[] { middle }, path.Sites);
		Assert.True(await plans.Start(game, game.turn, player, [worker], start, road, path));
		Assert.Same(middle, worker.location);
		for (int i = 1; i < 50 && plans.Active(worker) != null; i++) {
			await worker.PerformEndOfTurnAction();
			worker.OnBeginTurn();
			await plans.Continue(game.turn + i);
		}
		Assert.True(middle.IsRoaded());
		Assert.Null(plans.Active(worker));
		Assert.Same(middle, worker.location);
		Assert.DoesNotContain(TouchWorks.Roads(player, start, [worker], road), r => r.City == destination);
	}

	[Fact]
	public async Task DistrictTourStaysWithinBordersAndCanBeCancelled() {
		var worker = Spawn("Worker");
		var town = CityInteractions.BuildCity(start, player, "Home");
		player.tileKnowledge.activeTiles.Add(middle);
		var road = game.Terraforms.First(t => t.ProvidesRoad());
		var plans = new TouchWorks();
		var area = TouchWorks.District(town, [worker], road);
		Assert.NotNull(area);
		Assert.Contains(middle, area.Sites);
		Assert.All(area.Steps, tile => Assert.Same(player, tile.OwningPlayer()));
		Assert.True(await plans.Start(game, game.turn, player, [worker], start, road, area));
		plans.Cancel(plans.Active(worker));
		var where = worker.location;
		worker.OnBeginTurn();
		await plans.Continue(game.turn + 1);
		Assert.Null(plans.Active(worker));
		Assert.Same(where, worker.location);
	}

	[Fact]
	public async Task AirOrdersRespectCarrierSlotsAndRecheckReservations() {
		var planes = new[] { Spawn("Bomber"), Spawn("Fighter") };
		var carrier = game.SpawnUnit(player, Spawn("Carrier").unitType, goal);
		carrier.unitType.capacity = 1;
		var wing = new TouchAir.Wing(player, game.turn, start, UnitAction.Rebase, planes);
		Assert.Null(wing.Preview(start));
		var plan = wing.Preview(goal);
		Assert.Same(planes[0], Assert.Single(plan.Planes));
		Assert.Equal(1, (await wing.Execute(game, plan)).used);
		Assert.True(planes[0].IsLoadedIn(carrier));
		Assert.Same(start, planes[1].location);
		Assert.Null(wing.Preview(goal));
		Assert.Equal(0, (await wing.Execute(game, plan)).used);
	}

	[Fact]
	public async Task AirOrdersRecheckFogPeaceAndTurnBeforeBombing() {
		var planes = new[] { Spawn("Bomber"), Spawn("Bomber") };
		var wing = new TouchAir.Wing(player, game.turn, start, UnitAction.Bombing, planes);
		var unit = Spawn().unitType;
		var guard = game.SpawnUnit(game.players.First(p => !p.isHuman && !p.isBarbarians), unit, middle);
		player.tileKnowledge.activeTiles.Add(middle);
		Assert.Null(wing.Preview(middle));
		guard.RemoveFromPlay();
		guard = game.SpawnUnit(game.players.First(p => p.isBarbarians), unit, middle);
		guard.hitPointsRemaining = 3;
		var plan = wing.Preview(middle);
		Assert.Equal(2, plan.Planes.Length);
		player.tileKnowledge.activeTiles.Remove(middle);
		Assert.Equal(0, (await wing.Execute(game, plan)).used);
		player.tileKnowledge.activeTiles.Add(middle);
		Assert.Equal(0, (await (wing with { Turn = game.turn - 1 }).Execute(game, plan)).used);
		Assert.All(planes, plane => Assert.False(plane.hasAttackedThisTurn));
		Assert.InRange((await wing.Execute(game, plan)).used, 1, 2);
		Assert.True(planes[0].hasAttackedThisTurn);
	}

	[Fact]
	public void ProximityAlertsSeparateDangerFromContactAndCountOnlyLandDefenders() {
		var city = CityInteractions.BuildCity(start, player, "Home");
		var enemy = game.players.First(p => p.isBarbarians);
		var soldier = game.unitPrototypes.Single(t => t.name == "Warrior");
		var worker = game.unitPrototypes.Single(t => t.name == "Worker");
		var neutral = game.players.First(p => !p.isBarbarians && !p.isHuman);
		game.SpawnUnit(neutral, soldier, middle);
		game.SpawnUnit(enemy, worker, middle);
		player.tileKnowledge.activeTiles.UnionWith([middle, goal]);
		int contacts = player.playerRelationships.Count;
		Assert.Empty(TouchAtlas.Threats(player));
		game.SpawnUnit(enemy, soldier, goal);
		var far = Assert.Single(TouchAtlas.Threats(player));
		Assert.Same(city, far.City);
		Assert.Equal(2, far.Distance);
		Assert.Equal(0, far.Defenders);
		game.SpawnUnit(enemy, soldier, middle);
		Spawn("Worker");
		var guard = Spawn();
		guard.isFortified = true;
		var close = Assert.Single(TouchAtlas.Threats(player));
		Assert.Equal(1, close.Distance);
		Assert.Same(middle, close.Tile);
		Assert.Same(enemy, close.Enemy);
		Assert.Equal(2, close.Count);
		Assert.Equal(1, close.Defenders);
		Assert.True(guard.isFortified);
		player.tileKnowledge.activeTiles.Remove(middle);
		Assert.Same(goal, Assert.Single(TouchAtlas.Threats(player)).Tile);
		player.tileKnowledge.activeTiles.Remove(goal);
		Assert.Empty(TouchAtlas.Threats(player));
		Assert.Equal(contacts, player.playerRelationships.Count);
	}

	[Fact]
	public void AtlasDoesNotDisclosePrivateFlagsOrAnEntireEnemyGarrison() {
		CityInteractions.BuildCity(start, player, "Home");
		var enemy = game.players.First(p => !p.isHuman && !p.isBarbarians);
		player.EnsureRelationshipExists(enemy);
		player.DeclareWarOn(enemy, game.turn);
		var type = game.unitPrototypes.Single(t => t.name == "Warrior");
		game.SpawnUnit(enemy, type, middle);
		player.tileKnowledge.activeTiles.Add(middle);
		type.hiddenNationality = true;
		Assert.Empty(TouchAtlas.Fronts(player));
		Assert.Empty(TouchAtlas.Threats(player));
		type.hiddenNationality = false;
		CityInteractions.BuildCity(goal, enemy, "Fort");
		game.SpawnUnit(enemy, type, goal);
		game.SpawnUnit(enemy, type, goal);
		player.tileKnowledge.activeTiles.Add(goal);
		Assert.Equal(2, Assert.Single(TouchAtlas.Fronts(player)).Count);
		Assert.Equal(2, Assert.Single(TouchAtlas.Threats(player)).Count);
	}

	[Fact]
	public void AtlasGroupsOnlyVisibleHostileNeighbors() {
		var enemy = game.players.First(p => p.isBarbarians);
		var type = Spawn().unitType;
		game.SpawnUnit(enemy, type, middle);
		game.SpawnUnit(enemy, type, goal);
		game.SpawnUnit(enemy, type, goal);
		game.SpawnUnit(game.players.First(p => !p.isHuman && !p.isBarbarians), type, start);
		player.tileKnowledge.activeTiles.UnionWith([start, middle, goal]);
		var front = Assert.Single(TouchAtlas.Fronts(player));
		Assert.Equal(3, front.Count);
		Assert.Same(goal, front.Tile);
		player.tileKnowledge.activeTiles.Remove(goal);
		Assert.Equal(1, Assert.Single(TouchAtlas.Fronts(player)).Count);
	}

	[Fact]
	public void AtlasLimitsSessionHistoryAndRestoresOnlyValidBookmarks() {
		var atlas = new TouchAtlas();
		for (int i = 0; i < 80; i++) atlas.Record(i, "Alert", middle);
		atlas.Record(79, "Alert", middle);
		Assert.Equal(64, atlas.Events.Count);
		Assert.Equal(79, atlas.Events[0].Turn);
		var folder = System.IO.Directory.CreateTempSubdirectory();
		try {
			atlas.Load(folder.FullName, game.map, player);
			Assert.True(atlas.Toggle(start, player));
			Assert.True(atlas.Toggle(middle, player));
			Assert.True(atlas.Toggle(start, player));
			System.IO.File.AppendAllText(System.IO.Path.Combine(folder.FullName, "ipad-pins.txt"),
				$"bad\n-1,1\n999999,99\n{middle.XCoordinate},{middle.YCoordinate}\n");
			var reload = new TouchAtlas();
			reload.Load(folder.FullName, game.map, player);
			Assert.Same(middle, Assert.Single(reload.Pins));
			Assert.Empty(reload.Events);
		} finally {
			folder.Delete(true);
		}
	}

	[Fact]
	public void MiniMapSkipsIdleScansAndUpdatesOnDiscoveryTurnAndReveal() {
		var cache = new TouchMiniMap();
		var knowledge = player.tileKnowledge;
		var hidden = game.map.tiles.First(t => !knowledge.isTileKnown(t));
		Assert.True(cache.NeedsScan(game, 0));
		Assert.False(cache.Changed(0, hidden, knowledge));
		Assert.False(cache.NeedsScan(game, .1));
		game.revealMap = true;
		Assert.True(cache.NeedsScan(game, 0));
		Assert.True(cache.Changed(0, hidden, knowledge));
		game.revealMap = false;
		Assert.True(cache.NeedsScan(game, 0));
		Assert.True(cache.Changed(0, hidden, knowledge));
		knowledge.AddTileToKnown(hidden, false);
		Assert.True(cache.NeedsScan(game, 0));
		Assert.True(cache.Changed(0, hidden, knowledge));
		Assert.False(cache.Changed(0, hidden, knowledge));
		Assert.True(cache.NeedsScan(game, .51));
		game.turn++;
		Assert.True(cache.NeedsScan(game, 0));
		CityInteractions.BuildCity(start, player, "Port");
		Assert.True(cache.NeedsScan(game, 0));
		Assert.True(cache.Changed(1, start, knowledge));
		Assert.False(cache.Changed(1, start, knowledge));
	}

	[Fact]
	public void MapKeepsDrawingAnimationsWhileReusingStaticLayers() {
		var refresh = new TouchMapRefresh();
		var view = new TouchMapRefresh.Window(1, 1, 20, 20, 30, false);
		TouchMapRefresh.Changes Tick(bool city = false, Tile inspect = null, double elapsed = .01) =>
			refresh.Update(view, game, player, false, inspect, city, elapsed);
		player.tileKnowledge.activeTiles.Clear();
		player.tileKnowledge.activeTiles.Add(middle);
		Assert.True(Tick().Window);
		Assert.Equal(default, Tick());
		player.tileKnowledge.activeTiles.Remove(middle);
		player.tileKnowledge.activeTiles.Add(goal);
		var sight = Tick();
		Assert.True(sight.Fog);
		Assert.False(sight.Window);
		Assert.True(Tick(inspect: start).Fog);
		Assert.True(Tick().Fog);
		Assert.True(Tick(city: true).Assignments);
		Assert.True(Tick().Assignments);
		Assert.False(Tick().Assignments);
		Assert.True(Tick(elapsed: .6).Terrain);
		refresh.Invalidate();
		Assert.True(Tick().Terrain);
		view = view with { Left = -1 };
		Assert.True(Tick().Window);
		view = view with { Known = 31 };
		Assert.True(Tick().Window);
		view = view with { Reveal = true };
		Assert.True(Tick().Window);
	}

	[Fact]
	public void OnlyIdenticalGarrisonDefendersBypassComparison() {
		var first = Spawn();
		var second = Spawn();
		var attacker = Spawn("Archer");
		Assert.True(TouchMapRefresh.SameDefense(first, first));
		Assert.True(TouchMapRefresh.SameDefense(first, second));
		Assert.False(second.HasPriorityAsDefender(first, attacker));
		Assert.False(TouchMapRefresh.SameDefense(first, attacker));
		second.hitPointsRemaining--;
		Assert.False(TouchMapRefresh.SameDefense(first, second));
		second.hitPointsRemaining++;
		second.isFortified = true;
		Assert.False(TouchMapRefresh.SameDefense(first, second));
		Assert.False(TouchMapRefresh.SameDefense(Spawn("Army"), Spawn("Army")));
	}

	[Fact]
	public void PanningRepositionsCitiesWithoutRecomputingTheirYields() {
		var refresh = new TouchMapRefresh();
		int Tick(int left, bool city = false) {
			refresh.Update(new(left, 1, left + 20, 20, 30, false), game, player, false, null, city, .11);
			return refresh.CityRevision;
		}
		int first = Tick(1);
		for (int x = 2; x <= 5; x++) Assert.Equal(first, Tick(x));
		Assert.True(Tick(6) > first);
		int entered = Tick(6, true);
		Assert.Equal(entered, Tick(6, true));
		refresh.InvalidateCity();
		Assert.True(Tick(6, true) > entered);
		int back = Tick(6);
		Assert.Equal(back, Tick(7));
		game.turn++;
		Assert.True(Tick(7) > back);
		int turn = refresh.CityRevision;
		refresh.Invalidate();
		Assert.True(Tick(7) > turn);
	}

	[Fact]
	public void IPadVegetationSizeMatchesTheOriginalAtEveryMapEdge() {
		foreach (var tile in game.map.tiles) {
			bool large = tile.GetEdgeNeighbors().Count(t => t.IsFlatLand()) > 3;
			Assert.Equal(large, TouchMapRefresh.HasFourFlatEdges(tile));
		}
	}

	[Fact]
	public void IdleCityRetainsFogAndAssignmentsUntilChangesOrExit() {
		var refresh = new TouchMapRefresh();
		var window = new TouchMapRefresh.Window(1, 1, 20, 20, 30, false);
		TouchMapRefresh.Changes Tick(bool city = true, double delta = .01) =>
			refresh.Update(window, game, player, false, null, city, delta);
		Tick(false);
		Assert.Equal(new TouchMapRefresh.Changes(false, false, true, true), Tick());
		Assert.Equal(default, Tick());
		refresh.InvalidateCity();
		Assert.Equal(new TouchMapRefresh.Changes(false, false, false, true), Tick());
		Assert.Equal(default, Tick());
		refresh.Invalidate();
		Assert.Equal(new TouchMapRefresh.Changes(false, true, true, true), Tick());
		window = window with { Left = -1 };
		Assert.True(Tick().Assignments);
		Assert.True(Tick(delta: .6).Assignments);
		Assert.Equal(new TouchMapRefresh.Changes(false, false, true, true), Tick(false));
		Assert.Equal(default, Tick(false));
	}

	[Fact]
	public void ShortcutsKeepMoveAndExploreAndSkipHiddenOrDestructivePins() {
		string[] available = [C7Action.UnitWait, C7Action.UnitDisband, C7Action.UnitFortify, C7Action.UnitExplore,
			C7Action.UnitGoto, C7Action.UnitSentry, C7Action.UnitHold];
		string[] pins = [C7Action.UnitDisband, C7Action.UnitHold, C7Action.UnitHold, C7Action.UnitBuildMine, C7Action.UnitFortify];
		string[] defaults = [C7Action.UnitWait, C7Action.UnitSentry, C7Action.UnitHold];
		Assert.Equal(new[] { C7Action.UnitGoto, C7Action.UnitExplore, C7Action.UnitHold, C7Action.UnitFortify, C7Action.UnitWait },
			TouchShortcuts.MainRow(available, pins, defaults));
		Assert.Equal(new[] { C7Action.UnitGoto, C7Action.UnitWait },
			TouchShortcuts.MainRow([C7Action.UnitGoto, C7Action.UnitWait], [], defaults));
	}

	[Fact]
	public void CycleSkipsBusyAndSpentUnitsWithoutCancellingExploration() {
		var first = Spawn();
		var scout = Spawn();
		var spent = Spawn();
		var last = Spawn();
		scout.automation = MapUnit.AutomationMode.Explore;
		scout.isAutomated = true;
		spent.SkipTurn();
		Assert.Same(last, TouchRoster.Cycle(player, first, 1));
		Assert.Same(first, TouchRoster.Cycle(player, last, -1));
		Assert.True(TouchRoster.Exploring(player, scout));
		scout.CancelStandingOrders();
		Assert.False(TouchRoster.Exploring(player, scout));
		Assert.Same(scout, TouchRoster.Cycle(player, first, 1));
		scout.automation = MapUnit.AutomationMode.Worker;
		scout.isAutomated = true;
		Assert.False(TouchRoster.Exploring(player, scout));
	}

	[Fact]
	public void QuietEmpireSlowsPollingButNotChangesOrWakeup() {
		var pacing = new TouchFramePacing(60, _ => { });
		pacing.SetBatterySaver(true);
		var refresh = new TouchStatusRefresh();
		bool Tick(double elapsed) => refresh.ShouldRefresh(player, game.turn, elapsed, pacing.Resting);
		Assert.True(Tick(.01));
		pacing.Update(3, false);
		Assert.False(Tick(2));
		Assert.True(Tick(1));
		player.gold++;
		Assert.True(Tick(.01));
		Assert.False(Tick(1));
		pacing.Wake();
		Assert.True(Tick(.01));
	}

	[Fact]
	public void EmpireStatusRespondsToChangesAndPeriodicallyPicksUpUnsignalledYields() {
		var refresh = new TouchStatusRefresh();
		bool Tick(double elapsed = .01) => refresh.ShouldRefresh(player, game.turn, elapsed);
		Assert.True(Tick());
		Assert.False(Tick(.3));
		Assert.True(Tick(.21));
		player.gold++;
		Assert.True(Tick());
		player.scienceRate++;
		Assert.True(Tick());
		player.beakers++;
		Assert.True(Tick());
		Spawn();
		Assert.True(Tick());
		game.turn++;
		Assert.True(Tick());
		Assert.False(Tick());
		refresh.Invalidate();
		Assert.True(Tick());
		Assert.False(Tick());
	}

	[Fact]
	public void ForeignNoticesDoNotDelayTheTurnOrConsumePrompts() {
		EngineStorage.messagesToUI.Clear();
		var other = game.players.First(p => !p.isHuman);
		for (int i = 0; i < 15; i++) new MsgShowTemporaryPopup(other.id, "AI", goal).send();
		var prompt = new MsgPromptResearch();
		var ours = new MsgShowTemporaryPopup(player.id, "Ours", start);
		var turn = new MsgStartTurn();
		prompt.send();
		ours.send();
		turn.send();
		var delivered = new System.Collections.Generic.List<MessageToUI>();
		TouchTurnInbox.Process(player.id, delivered.Add);
		Assert.Same(prompt, Assert.Single(delivered));
		TouchTurnInbox.Process(player.id, delivered.Add);
		Assert.Equal(2, delivered.Count);
		Assert.Same(ours, delivered[1]);
		TouchTurnInbox.Process(player.id, delivered.Add);
		Assert.Same(turn, delivered[2]);
		Assert.False(EngineStorage.HasPendingMessagesToUI());
	}

	[Fact]
	public void AreaOrdersValidateEveryOriginBeforeApplying() {
		var a = Spawn();
		var b = game.SpawnUnit(player, a.unitType, middle);
		b.OnBeginTurn();
		Assert.False(TouchSquad.ApplyArea(player, [(a, start), (b, goal)], UnitAction.Hold));
		Assert.False(TouchSquad.ApplyArea(player, [(a, start), (b, middle)], UnitAction.Automate));
		Assert.True(a.CanBeActive());
		Assert.True(TouchSquad.ApplyArea(player, [(a, start), (b, middle)], UnitAction.Hold));
		Assert.False(a.movementPoints.canMove);
		Assert.False(b.movementPoints.canMove);
	}

	[Fact]
	public void AreaSelectionIncludesWrappedCopiesOnlyWhenVisible() {
		Assert.True(TouchSquad.InRange(-5, 90, 100, 100));
		Assert.True(TouchSquad.InRange(205, 5, 20, 100));
		Assert.False(TouchSquad.InRange(205, 6, 20, 100));
		Assert.False(TouchSquad.InRange(-5, 90, 100, 0));
	}

	[Fact]
	public void RosterOrdersRecheckEveryUnitBeforeChangingAnyOfThem() {
		var a = Spawn();
		var b = game.SpawnUnit(player, a.unitType, goal);
		b.OnBeginTurn();
		var first = TouchSquad.Plan(player, a, UnitAction.SentryEnemyOnly);
		var second = TouchSquad.Plan(player, b, UnitAction.SentryEnemyOnly);
		Assert.NotNull(first);
		Assert.NotNull(second);
		Assert.Null(TouchSquad.Plan(player, a, null));
		bool Apply(params TouchSquad.Order[] orders) => TouchSquad.Execute(game, player, game.turn, orders);
		Assert.False(Apply(first, first));
		Assert.False(Apply(first, TouchSquad.Plan(player, b, UnitAction.Hold)));
		Assert.False(TouchSquad.Execute(game, player, game.turn + 1, [first, second]));
		b.isFortified = true;
		Assert.False(Apply(first, second));
		Assert.False(a.IsOnSentry);
		b.Wake();
		Assert.True(Apply(first, second));
		Assert.Equal(MapUnit.SentryMode.EnemyOnly, b.sentry);
		Assert.Equal(MapUnit.SentryMode.EnemyOnly, a.sentry);
		var wakeA = TouchSquad.Plan(player, a, null);
		var wakeB = TouchSquad.Plan(player, b, null);
		b.sentry = MapUnit.SentryMode.Any;
		Assert.False(Apply(wakeA, wakeB));
		Assert.True(a.IsOnSentry);
		b.isAutomated = true;
		Assert.Null(TouchSquad.Plan(player, b, null));
		b.isAutomated = false;
		Assert.True(Apply(wakeA, TouchSquad.Plan(player, b, null)));
		Assert.False(a.IsOnSentry);
		Assert.False(b.IsOnSentry);
		Assert.False(Apply(wakeA));
		Assert.True(Apply(TouchSquad.Plan(player, a, UnitAction.Hold)));
		Assert.False(a.movementPoints.canMove);
		Assert.True(b.movementPoints.canMove);
	}

	private MapUnit Spawn(string name = "Warrior") {
		game.SpawnUnit(player, game.unitPrototypes.First(p => p.name == name), start);
		var unit = player.units.Last();
		unit.OnBeginTurn();
		return unit;
	}

	[Fact]
	public async Task FleetReservesBerthsForArmyMembersAndDisembarksTheWholeFormation() {
		CityInteractions.BuildCity(start, player, "Port");
		var ship = Spawn("Galleon");
		var army = Spawn("Army");
		var troops = new[] { Spawn(), Spawn(), Spawn() };
		foreach (var troop in troops) troop.BoardTransport(army);
		var other = Spawn();
		var seats = TouchFleet.Allocate(player, start, [army, other]);
		Assert.Same(army, Assert.Single(seats).Unit);
		Assert.Equal(1, await TouchFleet.Board(game, player, game.turn, start, seats));
		Assert.True(ship.IsFull());
		Assert.Equal(1, TouchFleet.Unload(game, player, game.turn, start, seats));
		Assert.False(army.IsLoaded());
		Assert.Equal(troops, army.ArmyMembers());
		Assert.False(other.IsLoaded());
	}

	[Fact]
	public async Task FleetFillsMultipleShipsAndUnloadsOnlyChosenPassengers() {
		CityInteractions.BuildCity(start, player, "Port");
		var first = Spawn("Galley");
		var second = Spawn("Galley");
		var troops = new[] { Spawn(), Spawn(), Spawn("Worker"), Spawn("Settler"), Spawn() };
		var seats = TouchFleet.Allocate(player, start, troops);
		Assert.Equal(4, seats.Length);
		Assert.All(troops, u => Assert.False(u.IsLoaded()));
		Assert.Equal(4, await TouchFleet.Board(game, player, game.turn, start, seats));
		Assert.True(first.IsFull());
		Assert.True(second.IsFull());
		Assert.False(troops.Last().IsLoaded());
		Assert.Equal(1, TouchFleet.Unload(game, player, game.turn, start, [seats[1]]));
		Assert.False(seats[1].Unit.IsLoaded());
		Assert.All(seats.Where(s => s != seats[1]), s => Assert.True(s.Unit.IsLoadedIn(s.Ship)));
		Assert.Equal(3, troops.Count(u => u.IsLoaded()));
		Assert.Equal(0, TouchFleet.Unload(game, player, game.turn, start, seats));
		Assert.Equal(3, troops.Count(u => u.IsLoaded()));
	}

	[Fact]
	public void FleetKeepsUnrestrictedDecksForMountedTroops() {
		CityInteractions.BuildCity(start, player, "Port");
		var galley = Spawn("Galley");
		galley.unitType.canCarryFootUnitsOnly = true;
		var caravel = Spawn("Caravel");
		var infantry = new[] { Spawn(), Spawn() };
		infantry[0].unitType.footSoldier = true;
		var riders = new[] { Spawn("Horseman"), Spawn("Horseman"), Spawn("Horseman") };
		riders[0].unitType.footSoldier = false;
		var seats = TouchFleet.Allocate(player, start, infantry.Concat(riders));
		Assert.Equal(5, seats.Length);
		Assert.All(seats, s => Assert.Same(s.Unit.unitType.footSoldier ? galley : caravel, s.Ship));
	}

	[Fact]
	public async Task FleetRevalidatesReservedShipAndDoesNotInterruptOrders() {
		CityInteractions.BuildCity(start, player, "Port");
		var first = Spawn("Galley");
		var second = Spawn("Galley");
		var a = Spawn();
		var b = Spawn();
		var sentry = Spawn();
		sentry.Sentry();
		var worker = Spawn("Worker");
		worker.isAutomated = true;
		var army = Spawn("Army");
		Assert.Single(TouchFleet.Allocate(player, start, [army], first));
		// With two members the formation no longer fits on either galley.
		Spawn().BoardTransport(army);
		Spawn().BoardTransport(army);
		var seats = TouchFleet.Allocate(player, start, [a, a, b, sentry, worker, army], second);
		Assert.Equal(2, seats.Length);
		Assert.Empty(TouchFleet.Allocate(player, start, [sentry, worker, army]));
		Assert.Equal(0, await TouchFleet.Board(game, player, game.turn + 1, start, seats, second));
		Spawn().BoardTransport(second);
		Assert.Equal(0, await TouchFleet.Board(game, player, game.turn, start, seats, second));
		Assert.False(a.IsLoaded());
		Assert.False(b.IsLoaded());
		Assert.True(first.IsEmpty());
		Assert.True(sentry.IsOnSentry);
		Assert.True(worker.isAutomated);
	}

	[Fact]
	public async Task FleetPicksUpTroopsFromShoreUsingNormalMovement() {
		middle.overlayTerrainType = middle.baseTerrainType = game.map.tiles.First(t => t.IsCoast()).baseTerrainType;
		var first = game.SpawnUnit(player, game.unitPrototypes.First(p => p.name == "Galley"), middle);
		var second = game.SpawnUnit(player, first.unitType, middle);
		var troops = new[] { Spawn(), Spawn(), Spawn() };
		var seats = TouchFleet.Allocate(player, middle, troops);
		Assert.Equal(3, seats.Length);
		Assert.Equal(3, await TouchFleet.Board(game, player, game.turn, middle, seats));
		Assert.All(seats, s => {
			Assert.True(s.Unit.IsLoadedIn(s.Ship));
			Assert.Same(middle, s.Unit.location);
			Assert.False(s.Unit.movementPoints.canMove);
		});
		Assert.Equal(0, TouchFleet.Unload(game, player, game.turn, middle, [new(troops[2], middle, second)]));
	}

	[Fact]
	public async Task FleetLandingRequiresOneVisiblePeacefulShoreForEveryPassenger() {
		start.baseTerrainType = start.overlayTerrainType = game.map.tiles.First(t => t.IsCoast()).baseTerrainType;
		var galley = Spawn("Galley");
		var a = Spawn();
		var b = Spawn();
		a.BoardTransport(galley);
		b.BoardTransport(galley);
		TouchFleet.Seat[] party = [new(a, start, galley), new(b, start, galley)];
		player.tileKnowledge.activeTiles.Remove(middle);
		Assert.DoesNotContain(middle, TouchFleet.Beaches(start, party));
		player.tileKnowledge.activeTiles.Add(middle);
		Assert.Contains(middle, TouchFleet.Beaches(start, party));
		Assert.Equal(0, await TouchFleet.Land(game, player, game.turn, start, party, goal));
		Assert.Equal(0, await TouchFleet.Land(game, player, game.turn + 1, start, party, middle));
		b.SkipTurn();
		Assert.Equal(0, await TouchFleet.Land(game, player, game.turn, start, party, middle));
		Assert.True(galley.IsFull());
		b.OnBeginTurn();
		var foreign = game.players.First(p => !p.isHuman && !p.isBarbarians);
		var guard = game.SpawnUnit(foreign, a.unitType, middle);
		Assert.Equal(0, await TouchFleet.Land(game, player, game.turn, start, party, middle));
		Assert.True(galley.IsFull());
		guard.RemoveFromPlay();
		Assert.Equal(2, await TouchFleet.Land(game, player, game.turn, start, party, middle));
		Assert.True(galley.IsEmpty());
		Assert.All(party, seat => {
			Assert.Same(middle, seat.Unit.location);
			Assert.False(seat.Unit.IsLoaded());
			Assert.False(seat.Unit.movementPoints.canMove);
		});
	}

	[Fact]
	public async Task FleetMovesCargoWithItsEscortAndCancelsOnlyThePreviewedRoute() {
		CityInteractions.BuildCity(start, player, "Port");
		var coast = game.map.tiles.First(t => t.IsCoast()).baseTerrainType;
		foreach (var tile in new[] { middle, goal, middle.neighbors[TileDirection.NORTHEAST] })
			tile.baseTerrainType = tile.overlayTerrainType = coast;
		var galley = Spawn("Galley");
		var frigate = Spawn("Frigate");
		var soldier = Spawn();
		soldier.BoardTransport(galley);
		var ships = new[] { galley, frigate };
		galley.movementPoints.reset(1);
		Assert.False(TouchFleet.ReadyToSail(game, player, game.turn, start, [galley, soldier]));
		Assert.False(TouchFleet.ReadyToSail(game, player, game.turn, start, [galley, galley]));
		Assert.True(TouchFleet.ReadyToSail(game, player, game.turn, start, ships));
		var group = new GroupMove(ships);
		var path = group.Plan(goal);
		Assert.Equal(2, group.Turns(path));
		Assert.True(await group.Execute(player, path));
		Assert.All(ships, s => Assert.Same(middle, s.location));
		Assert.Same(middle, soldier.location);
		Assert.True(soldier.IsLoadedIn(galley));
		var id = galley.path.GroupId.Value;
		Assert.False(TouchFleet.Stop(game, player, game.turn, middle, id, [galley]));
		Assert.False(TouchFleet.Stop(game, player, game.turn + 1, middle, id, ships));
		Assert.Equal(1, frigate.path.PathLength());
		Assert.True(TouchFleet.Stop(game, player, game.turn, middle, id, ships));
		Assert.All(ships, s => Assert.True(s.path.PathLength() <= 0));
		Assert.True(soldier.IsLoadedIn(galley));
	}

	[Fact]
	public void RosterSeparatesSpentMovesFromOrdersAndInjuries() {
		var worker = Spawn("Worker");
		var soldier = Spawn();
		Assert.True(TouchRoster.Listed(player, soldier));
		Assert.False(TouchRoster.Listed(game.players.First(p => p != player), soldier));
		Assert.True(TouchRoster.Matches(worker, TouchRoster.Filter.Workers));
		Assert.True(TouchRoster.Ready(worker));
		worker.SkipTurn();
		Assert.False(TouchRoster.Ready(worker));
		Assert.False(TouchRoster.Matches(worker, TouchRoster.Filter.Assigned));
		soldier.Sentry();
		soldier.hitPointsRemaining--;
		Assert.False(TouchRoster.Ready(soldier));
		Assert.True(TouchRoster.Matches(soldier, TouchRoster.Filter.Assigned));
		Assert.True(TouchRoster.Matches(soldier, TouchRoster.Filter.Wounded));
		Assert.True(soldier.IsOnSentry);
		soldier.hitPointsRemaining = 0;
		Assert.False(TouchRoster.Listed(player, soldier));
	}

	[Fact]
	public void RosterIncludesPassengersButCountsAnArmyOnce() {
		var carrier = Spawn("Galley");
		var soldier = Spawn();
		soldier.loadedOnUnitId = carrier.id;
		Assert.True(TouchRoster.Matches(carrier, TouchRoster.Filter.Fleet));
		Assert.True(TouchRoster.Listed(player, soldier));
		Assert.False(TouchRoster.Ready(soldier));
		Assert.False(TouchRoster.Matches(soldier, TouchRoster.Filter.Fleet));
		var army = Spawn("Army");
		soldier.loadedOnUnitId = army.id;
		Assert.False(TouchRoster.Listed(player, soldier));
		Assert.True(TouchRoster.Listed(player, army));
		Assert.False(TouchRoster.Matches(army, TouchRoster.Filter.Wounded));
		soldier.hitPointsRemaining--;
		Assert.True(TouchRoster.Matches(army, TouchRoster.Filter.Wounded));
	}

	[Fact]
	public void SquadFiltersDistinguishBusyUnitsAndWorkers() {
		var worker = Spawn("Worker");
		var soldier = Spawn();
		soldier.isFortified = true;
		Assert.True(TouchSquad.Matches(worker, TouchSquad.Filter.Workers));
		Assert.True(TouchSquad.Matches(worker, TouchSquad.Filter.Ready));
		Assert.False(TouchSquad.Matches(worker, TouchSquad.Filter.Military));
		Assert.True(TouchSquad.Matches(soldier, TouchSquad.Filter.Military));
		Assert.False(TouchSquad.Matches(soldier, TouchSquad.Filter.Workers));
		Assert.False(TouchSquad.Matches(soldier, TouchSquad.Filter.Ready));
	}

	[Theory]
	[InlineData(UnitAction.Fortify)]
	[InlineData(UnitAction.Hold)]
	[InlineData(UnitAction.Sentry)]
	public void SquadOrdersApplyToEverySelectedUnitOrNone(UnitAction action) {
		var a = Spawn();
		var b = Spawn();
		var idle = Spawn();
		b.isFortified = true;
		Assert.False(TouchSquad.Apply(player, start, [a, b], action));
		Assert.True(a.CanBeActive());
		Assert.False(a.IsOnSentry);
		b.Wake();
		Assert.False(TouchSquad.Apply(player, start, [a, a], action));
		Assert.True(TouchSquad.Apply(player, start, [a, b], action));
		foreach (var selected in new[] { a, b }) {
			Assert.Equal(action == UnitAction.Fortify, selected.isFortified);
			Assert.Equal(action == UnitAction.Sentry, selected.IsOnSentry);
			Assert.Equal(action == UnitAction.Hold, !selected.movementPoints.canMove);
		}
		Assert.True(idle.CanBeActive());
		Assert.False(idle.IsOnSentry);
	}

	[Fact]
	public async Task MovingAGroupKeepsIndividualOrdersAcrossReload() {
		var warrior = Spawn();
		var worker = Spawn("Worker");
		var idle = Spawn();
		var group = new GroupMove([warrior, worker]);
		var range = new MovementRange(group.Leader, group);
		Assert.True(range.Contains(middle));
		Assert.False(range.Contains(goal));
		var route = group.Plan(goal);
		Assert.Equal(2, group.Turns(route));
		Assert.Same(middle, TouchRoute.FirstStop(route, warrior, worker));
		Assert.True(await group.Execute(player, route));
		Assert.Equal(middle, warrior.location);
		Assert.Equal(middle, worker.location);
		Assert.Equal(start, idle.location);
		Assert.NotSame(warrior.path, worker.path);
		worker.CancelStandingOrders();
		Assert.Equal(goal, warrior.path.PeekNext());
		idle.path = new TilePath(middle, new([middle]));
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		var restored = loaded.GetUnit(warrior.id);
		var pending = restored.path;
		Assert.True(pending.PeacefulOnly);
		Assert.Same(loaded.map.tileAt(goal.XCoordinate, goal.YCoordinate), pending.PeekNext());
		Assert.False(loaded.GetUnit(worker.id).IsBusy());
		Assert.False(loaded.GetUnit(idle.id).path.PeacefulOnly);
		restored.OnBeginTurn();
		await restored.PerformBusyAction();
		Assert.Same(pending.destination, restored.location);
		Assert.False(restored.IsBusy());
	}

	[Fact]
	public async Task FastUnitWaitsForItsEscortAndBothResumeTogetherAfterSaving() {
		var fast = Spawn("Horseman");
		var slow = Spawn();
		fast.movementPoints.reset(5);
		var group = new GroupMove([fast, slow]);
		var route = group.Plan(goal);
		Assert.Equal(2, group.Turns(route));
		Assert.Same(middle, TouchRoute.FirstStop(route, fast, slow));
		Assert.True(await group.Execute(player, route));
		Assert.Equal(middle, fast.location);
		Assert.Equal(middle, slow.location);
		Assert.True(fast.movementPoints.canMove);
		Assert.False(slow.movementPoints.canMove);
		await fast.PerformBusyAction();
		Assert.Equal(middle, fast.location);

		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		var mounted = loaded.GetUnit(fast.id);
		var escort = loaded.GetUnit(slow.id);
		Assert.NotNull(mounted.path.GroupId);
		Assert.Equal(mounted.path.GroupId, escort.path.GroupId);
		mounted.OnBeginTurn();
		escort.OnBeginTurn();
		await escort.PerformBusyAction();
		Assert.Same(loaded.map.tileAt(goal.XCoordinate, goal.YCoordinate), mounted.location);
		Assert.Same(mounted.location, escort.location);
		Assert.False(escort.IsBusy());
		Assert.False(mounted.IsBusy());
	}

	[Fact]
	public async Task CancellingOneOfTwoGroupsOnTheSameRouteDoesNotAffectTheOther() {
		var first = Spawn();
		var second = Spawn();
		var third = Spawn();
		var fourth = Spawn();
		var group = new GroupMove([first, second]);
		var other = new GroupMove([third, fourth]);
		Assert.True(await group.Execute(player, group.Plan(goal)));
		Assert.True(await other.Execute(player, other.Plan(goal)));
		GroupMove.Cancel(player, first.path.GroupId.Value);
		Assert.False(first.IsBusy());
		Assert.False(second.IsBusy());
		Assert.False(first.movementPoints.canMove);
		Assert.True(third.IsBusy());
		Assert.True(fourth.IsBusy());
	}

	[Fact]
	public async Task NewlyBlockedPathStopsEveryoneBeforeEnteringTheTile() {
		var first = Spawn();
		var second = Spawn();
		var group = new GroupMove([first, second]);
		Assert.True(await group.Execute(player, group.Plan(goal)));
		var barbarian = game.players.First(p => p.isBarbarians);
		game.SpawnUnit(barbarian, first.unitType, goal);
		player.tileKnowledge.RecomputeActiveTiles();
		first.OnBeginTurn();
		second.OnBeginTurn();
		await second.PerformBusyAction();
		Assert.Equal(middle, first.location);
		Assert.Equal(middle, second.location);
		Assert.False(first.IsBusy());
		Assert.False(second.IsBusy());
		Assert.False(first.hasAttackedThisTurn);
	}

	[Fact]
	public void LoadingRejectsDiscontinuousRoutesInsteadOfSkippingTiles() {
		var unit = Spawn();
		unit.path = new TilePath(goal, new([goal]));
		var loaded = SaveGame.FromGameData(game).ToGameData(fixture.behaviors);
		Assert.False(loaded.GetUnit(unit.id).IsBusy());
	}

	[Fact]
	public async Task GroupUsesSlowestTravelTimeAndCanCancelAfterPreview() {
		var fast = Spawn("Horseman");
		var slow = Spawn();
		var group = new GroupMove([fast, slow]);
		Assert.Same(slow, group.Leader);
		var route = group.Plan(goal);
		Assert.Equal(2, group.Turns(route));
		Assert.False(fast.IsBusy());
		Assert.False(slow.IsBusy());
		Assert.Equal(start, slow.location);
		game.turn++;
		Assert.False(await group.Execute(player, route));
		Assert.Equal(start, fast.location);
	}

	[Fact]
	public async Task StaleSelectionAndDuplicateOrdersDoNotMoveAnyone() {
		var first = Spawn();
		var second = Spawn();
		Assert.False(new GroupMove([first, first]).Ready(player));
		var group = new GroupMove([first, second]);
		var route = group.Plan(middle);
		Assert.Equal(1, group.Turns(route));
		second.Sentry();
		Assert.False(await group.Execute(player, route));
		Assert.True(second.IsOnSentry);
		Assert.Equal(start, first.location);
		Assert.False(first.IsBusy());
	}

	[Fact]
	public async Task OccupiedDestinationBlocksGroupBeforeAndAfterConfirmation() {
		var first = Spawn();
		var second = Spawn();
		var group = new GroupMove([first, second]);
		var route = group.Plan(middle);
		var other = game.players.First(p => !p.isHuman && !p.isBarbarians);
		player.EnsureRelationshipExists(other);
		other.EnsureRelationshipExists(player);
		game.SpawnUnit(other, first.unitType, middle);
		player.tileKnowledge.RecomputeActiveTiles();
		Assert.Equal(0, group.Plan(middle).PathLength());
		Assert.False(await group.Execute(player, route));
		first.path = new TilePath(middle, new([middle])) { PeacefulOnly = true };
		await first.MoveAlongPath();
		Assert.Equal(start, first.location);
		Assert.False(first.IsBusy());
		Assert.Equal(1, first.movementPoints.remaining);
	}

	[Fact]
	public void LastFractionAllowsOneStepButNeitherFogNorAnotherStep() {
		var unit = Spawn();
		unit.movementPoints.reset(1f / 3);
		var route = new TilePath(goal, new([middle, goal]));
		Assert.Same(middle, TouchRoute.FirstStop(route, unit));
		Assert.Equal(2, route.PathLength());
		var range = new MovementRange(unit);
		Assert.True(range.Contains(middle));
		Assert.False(range.Contains(start));
		Assert.False(range.Contains(goal));
		player.tileKnowledge.knownTiles.Remove(middle);
		Assert.False(new MovementRange(unit).Contains(middle));
		unit.movementPoints.onConsumeAll();
		Assert.False(range.Matches(unit));
	}

	[Theory]
	[InlineData(Tile.TileOverlays.ROAD)]
	[InlineData(Tile.TileOverlays.RAILROAD)]
	public void FasterTerrainAllowsDetoursWithoutLoopsOrSpendingMoves(string key) {
		var unit = Spawn();
		var improvement = game.terrainImprovements.First(i => i.key == key);
		start.overlays.Add(improvement);
		middle.overlays.Add(improvement);
		var range = new MovementRange(unit);
		Assert.Equal(new[] { middle, goal }, range.PathTo(goal).path.ToArray());
		Assert.Same(goal, TouchRoute.FirstStop(range.PathTo(goal), unit));
		Assert.False(range.Contains(start));
		Assert.Equal(1, unit.movementPoints.remaining);
		Assert.False(unit.IsBusy());
	}
}
