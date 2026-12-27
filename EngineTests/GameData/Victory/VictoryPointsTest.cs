using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.Lua;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData.Victory;

// Civ3's victory point scoring in a real generated game (see VictoryPoints).
public class VictoryPointsTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private C7GameData.GameData gameData;
	private Player us;
	private Player rival;

	public VictoryPointsTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		Start(on: true);
	}

	public void Dispose() {
		EngineStorage.messagesToUI.Clear();
	}

	private void Start(bool on) {
		SaveGame save = fixture.saveGame.Clone();
		save.VictoryConditions = new VictoryConditions { VictoryLocations = on };
		gameData = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		us = gameData.players.First(p => p.isHuman);
		rival = gameData.players.First(p => !p.isHuman && !p.isBarbarians);
	}

	[Fact]
	public async Task RelicWaitsForTheArmyAndScoresAfterTheDefenderLeaves() {
		gameData.victoryConditions.ReverseCaptureTheFlag = true;
		var goal = EmptyLand();
		MakeVictoryLocation(goal);
		var origin = goal.neighbors.Values.First(t => t.IsLand() && t.unitsOnTile.Count == 0);
		var escort = gameData.SpawnUnit(rival, Unit("Warrior"), origin);
		rival.tileKnowledge.AddTileToKnown(goal, true);
		Assert.False(C7Engine.AI.ScenarioAI.RelicObjective(rival, goal));
		escort.flagOrigin = new FlagOrigin("Relic", rival.id, new TileLocation(origin));
		Assert.True(C7Engine.AI.ScenarioAI.RelicObjective(rival, goal));
		var defender = gameData.SpawnUnit(us, Unit("Spearman"), goal);
		us.DeclareWarOn(rival, 0);
		Assert.Null(C7Engine.AI.UnitAI.VictoryLocationAI.Deliver(escort, gameData));
		gameData.RemoveUnit(defender);
		C7GameData.UnitAI plan = C7Engine.AI.UnitAI.VictoryLocationAI.Deliver(escort, gameData);
		Assert.NotNull(plan);
		await plan.PlayTurn(rival, escort);
		Assert.Equal(goal, escort.location);
		Assert.Null(escort.flagOrigin);
		Assert.Equal(gameData.rules.FlagPoints, rival.victoryPoints);
	}

	[Fact]
	public void RemovingADroppedRelicReportsOneLossAndPickupReportsNone() {
		gameData.victoryConditions.ReverseCaptureTheFlag = true;
		gameData.rules.CaptureAnyFlag = true;
		Unit("Worker").flags.Add(SaveUnitPrototype.Flag.FlagUnit);
		var tile = EmptyLand();
		gameData.SpawnUnit(rival, Unit("Worker"), tile);
		var carrier = gameData.SpawnUnit(rival, Unit("Warrior"), tile);
		var events = new System.Collections.Generic.List<string>();
		gameData.scenarioTrace = (_, detail) => events.Add(detail.Split('/')[0]);
		ScenarioFlags.Visit(gameData, carrier);
		gameData.RemoveUnit(carrier);
		gameData.RemoveUnit(tile.unitsOnTile.Single(u => u.unitType.isFlag));
		Assert.Equal(new[] { "pickup", "dropped", "lost" }, events);
	}

	[Fact]
	public async Task SpareGuardFetchesTreasureWithoutLeavingTheCapitalEmpty() {
		var home = Found(rival, "Capital").location;
		var site = home.neighbors.Values.First(t => t.IsLand() && t.unitsOnTile.Count == 0 && !t.HasGoodyHut());
		gameData.victoryConditions.CaptureTheFlag = true;
		gameData.rules.CaptureAnyFlag = true;
		Unit("Worker").flags.Add(SaveUnitPrototype.Flag.FlagUnit);
		var flag = gameData.SpawnUnit(rival, Unit("Worker"), site);
		var guard = gameData.SpawnUnit(rival, Unit("Warrior"), home);
		await C7Engine.AI.ScenarioAI.CollectFlags(rival, gameData, []);
		Assert.Equal(home, guard.location);
		var other = gameData.SpawnUnit(rival, Unit("Warrior"), home);
		await C7Engine.AI.ScenarioAI.CollectFlags(rival, gameData, []);
		Assert.DoesNotContain(flag, rival.units);
		Assert.Single(new[] { guard, other }, u => u.location == home);
		Assert.Single(new[] { guard, other }, u => u.location == site && u.flagOrigin != null);
	}

	private sealed class AlwaysStrike : System.Random {
		public override int Next(int maxValue) => 0;
	}

	[Fact]
	public void OutbreakCanKillOneLandUnitButLeavesTheKingAndLastResident() {
		var city = Found(us, "Port");
		city.AddDefaultCitizen(gameData);
		var king = gameData.SpawnUnit(us, Unit("Spearman"), city.location);
		king.unitType.isKing = true;
		var first = gameData.SpawnUnit(us, Unit("Warrior"), city.location);
		var second = gameData.SpawnUnit(us, Unit("Warrior"), city.location);
		var plague = new ScenarioPlague {
			EarliestStart = 1000, Duration = 100, Strength = 100, MaxOccurrences = 1
		};
		gameData.timeOptions = new TimeOptions { startYear = 1000 };
		var random = C7GameData.GameData.rng;
		try {
			C7GameData.GameData.rng = new AlwaysStrike();
			gameData.turn = 0;
			plague.DoTurn(gameData);
			gameData.turn++;
			plague.DoTurn(gameData);
		} finally {
			C7GameData.GameData.rng = random;
		}
		Assert.Contains(king, us.units);
		Assert.Single(new[] { first, second }, u => us.units.Contains(u));
		Assert.Single(city.residents);
	}

	[Fact]
	public void OneResidentTownCanLoseTheGarrisonButNotTheLastCitizen() {
		var town = Found(us, "Fort");
		var troop = gameData.SpawnUnit(us, Unit("Warrior"), town.location);
		var outbreak = new ScenarioPlague { EarliestStart = 1000, Duration = 100, Strength = 100, MaxOccurrences = 1 };
		gameData.timeOptions = new TimeOptions { startYear = 1000 };
		var previous = C7GameData.GameData.rng;
		try {
			C7GameData.GameData.rng = new AlwaysStrike();
			outbreak.DoTurn(gameData);
		} finally {
			C7GameData.GameData.rng = previous;
		}
		Assert.Single(town.residents);
		Assert.DoesNotContain(troop, us.units);
		Assert.Contains(town.id, outbreak.Affected);
	}

	[Fact]
	public void ExposureDependsOnStrengthAndAnUnbrokenTradeRoute() {
		var start = gameData.map.tiles.First(t => t.IsLand() && t.IsAllowCities()
			&& t.XCoordinate + 12 < gameData.map.numTilesWide && Enumerable.Range(0, 7).All(i => {
				var tile = gameData.map.tileAt(t.XCoordinate + 2 * i, t.YCoordinate);
				return !tile.HasCity() && tile.unitsOnTile.Count == 0;
			}));
		var path = Enumerable.Range(0, 7).Select(i => gameData.map.tileAt(start.XCoordinate + 2 * i, start.YCoordinate)).ToList();
		foreach (var tile in path) {
			tile.baseTerrainType = tile.overlayTerrainType = start.baseTerrainType;
			tile.continent = start.continent;
		}
		var port = CityInteractions.BuildCity(path[0], us, "Port");
		var town = CityInteractions.BuildCity(path[^1], us, "Town");
		var plague = new ScenarioPlague { Strength = 50 };
		int Risk() => plague.ExposureRisk(gameData, town, [port]);
		Assert.Equal(0, Risk());
		plague.Strength = 80;
		Assert.True(Risk() > 0);
		town.location.continent++;
		Assert.Equal(0, Risk());
		town.location.continent--;
		plague.Strength = 50;
		var road = gameData.terrainImprovements.Single(t => t.key == Tile.TileOverlays.ROAD);
		foreach (var tile in path) tile.overlays.Add(road);
		gameData.InvalidateCachedTradeNetwork();
		Assert.True(Risk() > 0);
		path[3].overlays.Remove(road);
		gameData.InvalidateCachedTradeNetwork();
		Assert.Equal(0, Risk());
	}

	[Fact]
	public void PlagueExposureDoesNotDependOnScienceSpending() {
		var city = Found(us, "Port");
		var library = gameData.Buildings.First(b => b.name == "Library");
		library.researchBonus = 2;
		city.AddBuilding(library);
		var plague = new ScenarioPlague { Strength = 40 };
		us.taxRate = 10;
		us.scienceRate = us.luxuryRate = 0;
		int risk = plague.Risk(gameData, city);
		us.taxRate = 0;
		us.scienceRate = 10;
		Assert.True(city.CurrentCommerceYieldRaw().beakers >= 8);
		Assert.Equal(risk, plague.Risk(gameData, city));
	}

	[Fact]
	public void PlagueProtectsKingsAndSanitationReducesRisk() {
		var city = Found(us, "Port");
		city.AddDefaultCitizen(gameData);
		var troop = gameData.SpawnUnit(us, Unit("Warrior"), city.location);
		Assert.True(ScenarioPlague.Susceptible(troop));
		troop.unitType.isKing = true;
		Assert.False(ScenarioPlague.Susceptible(troop));
		var plague = new ScenarioPlague { Strength = 60 };
		var sanitation = gameData.techs.First(t => t.DisablesDiseases);
		us.knownTechs.Remove(sanitation.id);
		int risk = plague.Risk(gameData, city);
		us.knownTechs.Add(sanitation.id);
		Assert.True(risk > plague.Risk(gameData, city));
	}

	[Fact]
	public void ResistedExposurePersistsThroughSaveAndClearsAfterOutbreak() {
		var city = Found(us, "Port");
		city.AddDefaultCitizen(gameData);
		gameData.timeOptions = new TimeOptions { startYear = 1000 };
		gameData.plague = new ScenarioPlague {
			Strength = 100, Duration = 100, MaxOccurrences = 1, Occurrences = 1, ActiveUntil = 1100,
			Resisted = [city.id]
		};
		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		loaded.turn = 1;
		loaded.plague.DoTurn(loaded);
		Assert.Contains(city.id, loaded.plague.Resisted);
		Assert.Empty(loaded.plague.Affected);
		loaded.turn = 3;
		loaded.plague.DoTurn(loaded);
		Assert.Empty(loaded.plague.Resisted);
		Assert.Contains(city.id, gameData.plague.Resisted);
	}

	[Fact]
	public void HistoryAndImportedWinnerSurviveEmptyLeaderSlotsAndReload() {
		us.victoryPoints = 150;
		us.UpdateHistory(gameData);
		us.victoryPoints = 210;
		us.UpdateHistory(gameData);
		var save = SaveGame.FromGameData(gameData);
		var leaders = save.Players.Select((p, i) => new QueryCiv3.Sav.LEAD { PlayerID = i + 1, RaceID = i }).ToList();
		int winner = save.Players.FindIndex(p => p.id == rival.id) + 1;
		leaders.Insert(0, new QueryCiv3.Sav.LEAD { PlayerID = 0, RaceID = -1 });
		ImportCiv3.ImportGameResult(save, new QueryCiv3.Sav.GAME { Winner = winner, VictoryType = 3 }, leaders.ToArray());
		Assert.Equal(rival.id, save.Winner.id);
		var restored = save.Clone().ToGameData(fixture.behaviors);
		Assert.True(restored.gameOver);
		Assert.Equal(rival.id, restored.winner.id);
		Assert.Equal(3, SaveGame.FromGameData(restored).Civ3VictoryType);
		Assert.Equal([150, 210], restored.history[us.id.ToString()].TakeLast(2).Select(h => h.VP));
	}

	[Fact]
	public void UnknownWinnerNeverDefaultsToTheFirstPlayer() {
		var save = SaveGame.FromGameData(gameData);
		ImportCiv3.ImportGameResult(save, new QueryCiv3.Sav.GAME { Winner = 99, VictoryType = 7 }, []);
		Assert.True(save.GameOver);
		Assert.Null(save.Winner);
	}

	private City Found(Player owner, string name) {
		Tile site = gameData.map.tiles
			.Where(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null && t.unitsOnTile.Count == 0)
			.First(t => gameData.cities.All(c => c.location.DistanceTo(t) >= 4));
		return CityInteractions.BuildCity(site, owner, name);
	}

	[Fact]
	public void ScenarioStateSurvivesIosSaveFormat() {
		var city = Found(us, "Port");
		var spared = Found(rival, "Market");
		us.campaign = new CampaignPlan(rival.id, spared.id, city.id, 4, true, true, LastRelicConvoyMove: 12, FirstLandingTurn: 13);
		gameData.rules.FoodPerCitizen = 4;
		gameData.plague = new ScenarioPlague {
			Name = "Plague", Affected = [city.id], Resisted = [spared.id], ActiveUntil = 1200, Occurrences = 1
		};
		var carrier = gameData.SpawnUnit(us, Unit("Warrior"), city.location);
		carrier.flagOrigin = new FlagOrigin("Relic", rival.id, new TileLocation(6, 8));
		var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(SaveGame.FromGameData(gameData), IosSaveJson.Options);
		var loaded = System.Text.Json.JsonSerializer.Deserialize<SaveGame>(bytes, IosSaveJson.Options).ToGameData(fixture.behaviors);
		Assert.Equal(us.campaign, loaded.GetPlayer(us.id).campaign);
		Assert.Equal(4, loaded.cities.Single(c => c.id == city.id).FoodConsumedPerTurn());
		Assert.Contains(city.id, loaded.plague.Affected);
		Assert.Contains(spared.id, loaded.plague.Resisted);
		Assert.Equal(1200L, loaded.plague.ActiveUntil);
		Assert.Equal(carrier.flagOrigin, loaded.GetUnit(carrier.id).flagOrigin);
	}

	[Fact]
	public void PlagueUsesCalendarYearsAndKeepsItsHistoryAcrossReload() {
		var city = Found(us, "Port");
		city.AddDefaultCitizen(gameData);
		city.AddDefaultCitizen(gameData);
		gameData.timeOptions = new TimeOptions { startYear = 1000 };
		gameData.plague = new ScenarioPlague {
			EarliestStart = 1050, Strength = 100, Duration = 100, GracePeriod = 50, MaxOccurrences = 2
		};
		gameData.turn = 0;
		gameData.plague.DoTurn(gameData);
		Assert.Equal(3, city.residents.Count);
		gameData.turn = 1;
		gameData.plague.DoTurn(gameData);
		Assert.Equal(2, city.residents.Count);
		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var port = loaded.cities.Single(c => c.id == city.id);
		foreach (int turn in new[] { 1, 2, 3 }) {
			loaded.turn = turn;
			loaded.plague.DoTurn(loaded);
			Assert.Equal(2, port.residents.Count);
		}
		loaded.turn = 4;
		loaded.plague.DoTurn(loaded);
		Assert.Equal(1, port.residents.Count);
		port.AddDefaultCitizen(loaded);
		loaded.turn = 8;
		loaded.plague.DoTurn(loaded);
		Assert.Equal(2, port.residents.Count);
		Assert.Equal(2, loaded.plague.Occurrences);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void EscortDeliversOnceAfterReload(bool reverse) {
		var capital = Found(us, "Home");
		gameData.victoryConditions.CaptureTheFlag = !reverse;
		gameData.victoryConditions.ReverseCaptureTheFlag = reverse;
		gameData.rules.FlagGold = 200;
		gameData.rules.FlagPoints = 1000;
		gameData.rules.RespawnFlags = true;
		var source = EmptyLand();
		var worker = Unit("Worker");
		worker.flags.Add(SaveUnitPrototype.Flag.FlagUnit);
		var flag = gameData.SpawnUnit(us, worker, source);
		var escort = gameData.SpawnUnit(us, Unit("Warrior"), source);
		ScenarioFlags.Visit(gameData, escort);
		Assert.Null(escort.flagOrigin);
		gameData.rules.CaptureAnyFlag = true;
		ScenarioFlags.Visit(gameData, escort);
		Assert.NotNull(escort.flagOrigin);
		Assert.DoesNotContain(flag, gameData.mapUnits);
		var loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var carrier = loaded.GetUnit(escort.id);
		List<string> events = new();
		loaded.scenarioTrace = (_, detail) => events.Add(detail);
		var owner = carrier.owner;
		int before = owner.gold;
		var home = loaded.cities.Single(c => c.id == capital.id).location;
		carrier.location.unitsOnTile.Remove(carrier);
		carrier.location = home;
		home.unitsOnTile.Add(carrier);
		ScenarioFlags.Visit(loaded, carrier);
		if (reverse) {
			Assert.NotNull(carrier.flagOrigin);
			Assert.Equal(before, owner.gold);
			home.overlays.Add(loaded.terrainImprovements.Find(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
			ScenarioFlags.Visit(loaded, carrier);
		}
		ScenarioFlags.Visit(loaded, carrier);
		Assert.Null(carrier.flagOrigin);
		Assert.Equal(before + 200, owner.gold);
		Assert.StartsWith("delivered/", Assert.Single(events));
		Assert.Equal(1000, owner.victoryPoints);
		Assert.Single(loaded.map.tileAt(source.XCoordinate, source.YCoordinate).unitsOnTile.Where(u => u.unitType.isFlag));
	}

	[Fact]
	public async Task AiReturnsTreasureToAnOccupiedCapital() {
		gameData.victoryConditions.CaptureTheFlag = true;
		gameData.rules.CaptureAnyFlag = true;
		var home = Found(rival, "Destination").location;
		var start = home.neighbors.Values.First(t => t.IsLand() && t.unitsOnTile.Count == 0);
		var escort = gameData.SpawnUnit(rival, Unit("Warrior"), start);
		Unit("Worker").flags.Add(SaveUnitPrototype.Flag.FlagUnit);
		gameData.SpawnUnit(rival, Unit("Worker"), start);
		gameData.SpawnUnit(rival, Unit("Warrior"), home);
		ScenarioFlags.Visit(gameData, escort);
		C7GameData.UnitAI plan = C7Engine.AI.UnitAI.VictoryLocationAI.Deliver(escort, gameData);
		Assert.NotNull(plan);
		await plan.PlayTurn(rival, escort);
		Assert.Equal(home, escort.location);
		Assert.Null(escort.flagOrigin);
		Assert.Equal(1000, rival.victoryPoints);
	}

	[Fact]
	public void FallenEscortDropsCapturedFlagWithItsOriginalNationality() {
		gameData.victoryConditions.CaptureTheFlag = true;
		Found(us, "Home");
		Found(rival, "Rival");
		var source = EmptyLand();
		Unit("Worker").flags.Add(SaveUnitPrototype.Flag.FlagUnit);
		var flag = gameData.SpawnUnit(rival, Unit("Worker"), source);
		var escort = gameData.SpawnUnit(us, Unit("Warrior"), source);
		ScenarioFlags.Surrender(flag, us);
		ScenarioFlags.Visit(gameData, escort);
		Assert.Equal(rival.id, escort.flagOrigin.Owner);
		gameData.RemoveUnit(escort);
		var dropped = Assert.Single(source.unitsOnTile);
		Assert.True(dropped.unitType.isFlag);
		Assert.Equal(rival.id, dropped.flagOrigin.Owner);
		Assert.Equal(0, us.victoryPoints);
	}

	private Tile EmptyLand() {
		return gameData.map.tiles.First(t => t.IsLand() && t.cityAtTile == null && t.unitsOnTile.Count == 0
			&& gameData.cities.All(c => c.location.DistanceTo(t) >= 4));
	}

	private void MakeVictoryLocation(Tile tile) {
		tile.overlays.Add(gameData.terrainImprovements.Find(i => i.key == Tile.TileOverlays.VICTORY_LOCATION));
	}

	private UnitPrototype Unit(string name) => gameData.unitPrototypes.Find(p => p.name == name);

	[Fact]
	public void TheConquestsValuesComeFromTheRuleset() {
		Rules rules = fixture.ruleset.Rules;
		Assert.Equal(50000, rules.VictoryPointLimit);
		Assert.Equal(10, rules.WonderVictoryPoints);
		Assert.Equal(5, rules.UnitKillVictoryPoints);
		Assert.Equal(5, rules.AdvanceVictoryPoints);
		Assert.Equal(100, rules.CityConquestVictoryPoints);
		Assert.Equal(25, rules.VictoryLocationPoints);
		Assert.Contains(fixture.ruleset.TerrainImprovements, i => i.key == Tile.TileOverlays.VICTORY_LOCATION);
		Assert.Contains(gameData.victories, v => v is VictoryPointsVictory);
	}

	[Fact]
	public void AnAdvanceIsWorthItsCost() {
		Tech tech = gameData.techs.First(t => !us.knownTechs.Contains(t.id) && t.Cost > 0);

		us.AcquireTechs(gameData, [tech]);

		Assert.Equal(5 * tech.Cost, us.victoryPoints);
	}

	[Fact]
	public void ACapturedCityIsWorthItsPeople() {
		City town = Found(rival, "Troy");
		int citizens = town.residents.Count;
		Assert.True(citizens > 0);

		CityInteractions.CaptureCity(us, town);

		Assert.Equal(100 * citizens, us.victoryPoints);
	}

	[Fact]
	public void AGreatWonderIsWorthATenthOfItsShieldsTimesTen() {
		City city = Found(us, "Babylon");
		Building wonder = WonderVictory.GreatWonders(gameData).First(w => w.name == "The Pyramids");
		city.itemBeingProduced = wonder;
		city.SetStoredShields(us.ShieldCost(wonder));

		city.HandleCityProduction(gameData);

		Assert.Contains(wonder.name, gameData.GreatWondersBuilt);
		Assert.Equal(10 * wonder.shieldCost / 10, us.victoryPoints);
	}

	[Fact]
	public async Task AUnitDefeatedInBattleIsWorthATenthOfItsShields() {
		EngineStorage.animationsEnabled = false;
		us.DeclareWarOn(rival, 0);
		Tile there = EmptyLand();
		Tile next = there.neighbors.Values.First(t => t.IsLand() && t.cityAtTile == null && t.unitsOnTile.Count == 0);
		MapUnit spearman = gameData.SpawnUnit(rival, Unit("Spearman"), there);
		MapUnit attacker = gameData.SpawnUnit(us, Unit("Swordsman"), next);
		attacker.hitPointsRemaining = 1000;

		CombatResult result = await attacker.Fight(spearman);

		Assert.Equal(CombatResult.DefenderKilled, result);
		Assert.Equal(5 * spearman.unitType.shieldCost / 10, us.victoryPoints);
		Assert.Equal(0, rival.victoryPoints);
	}

	[Fact]
	public void AVictoryLocationScoresEachTurnItIsHeld() {
		Tile location = EmptyLand();
		MakeVictoryLocation(location);
		Assert.Contains(location, VictoryPoints.Locations(gameData));

		VictoryPoints.DoTurn(gameData);
		Assert.Equal(0, us.victoryPoints);

		// A worker can't hold it; a unit able to defend can.
		gameData.SpawnUnit(us, Unit("Worker"), location);
		VictoryPoints.DoTurn(gameData);
		Assert.Equal(0, us.victoryPoints);

		gameData.SpawnUnit(us, Unit("Spearman"), location);
		VictoryPoints.DoTurn(gameData);
		VictoryPoints.DoTurn(gameData);
		Assert.Equal(50, us.victoryPoints);
	}

	[Fact]
	public void ACityMayStandOnAVictoryLocation() {
		Tile location = EmptyLand();
		MakeVictoryLocation(location);

		City city = CityInteractions.BuildCity(location, us, "Delphi");
		Assert.Contains(location, VictoryPoints.Locations(gameData));

		CityInteractions.DestroyCity(city);
		Assert.Contains(location, VictoryPoints.Locations(gameData));
	}

	[Fact]
	public void ReachingTheLimitWins() {
		gameData.rules.VictoryPointLimit = 1000;
		us.victoryPoints = 950;
		Tile location = EmptyLand();
		MakeVictoryLocation(location);
		gameData.SpawnUnit(us, Unit("Spearman"), location);

		VictoryPoints.DoTurn(gameData);
		Assert.False(gameData.gameOver);
		VictoryPoints.DoTurn(gameData);

		Assert.True(gameData.gameOver);
		Assert.Equal(us, gameData.winner);
		Assert.Contains(EngineStorage.messagesToUI, m => m is MsgVictory v && v.victory is VictoryPointsVictory);
	}

	[Fact]
	public void AtTheEndTheMostPointsWinRatherThanTheBestScore() {
		gameData.history[us.id.ToString()] = [new HistTurnRecord { Score = 1000 }];
		gameData.history[rival.id.ToString()] = [new HistTurnRecord { Score = 10 }];
		us.victoryPoints = 100;
		rival.victoryPoints = 200;
		gameData.turn = gameData.timeOptions.turnLimit;

		TurnHandling.CheckVictory(gameData);

		Assert.True(gameData.gameOver);
		Assert.Equal(rival, gameData.winner);
	}

	[Fact]
	public void WithoutVictoryPointScoringNothingScores() {
		Start(on: false);
		Tech tech = gameData.techs.First(t => !us.knownTechs.Contains(t.id) && t.Cost > 0);
		us.AcquireTechs(gameData, [tech]);
		City town = Found(rival, "Troy");
		CityInteractions.CaptureCity(us, town);

		Assert.Equal(0, us.victoryPoints);
		Assert.DoesNotContain(gameData.victories, v => v is VictoryPointsVictory);
	}

	[Fact]
	public void PointsAndLocationsAreSaved() {
		us.victoryPoints = 1234;
		Tile location = EmptyLand();
		MakeVictoryLocation(location);

		C7GameData.GameData reloaded = SaveGame.FromGameData(gameData).ToGameData(fixture.behaviors);

		Assert.Equal(1234, reloaded.players.First(p => p.id == us.id).victoryPoints);
		Assert.Contains(VictoryPoints.Locations(reloaded), t => t.XCoordinate == location.XCoordinate && t.YCoordinate == location.YCoordinate);
	}

	// A new random game: each civilization's starting square is a victory
	// location (manual p. 177).
	[Fact]
	public void ANewGameMarksTheStartingSquares() {
		GameMode gameMode = GameMode.Load(PathUtils.GameModesDir, new GameMode.Config("civ3"));
		SaveGame save = gameMode.GetSave();
		save.Seed = 4242;
		WorldSize size = new() { width = 60, height = 60, numberOfCivs = 3, distanceBetweenCivs = 10, techRate = 160, optimalNumberOfCities = 14 };
		GameSetup setup = new() {
			playerCivilization = save.Civilizations.Find(c => c.name == "Rome"),
			difficulty = save.Difficulties.First(),
			worldCharacteristics = new WorldCharacteristics {
				landform = WorldCharacteristics.Landform.Pangaea,
				oceanCoverage = WorldCharacteristics.OceanCoverage.Percent_70,
				age = WorldCharacteristics.Age.Billion_4,
				climate = WorldCharacteristics.Climate.Normal,
				temperature = WorldCharacteristics.Temperature.Temperate,
				worldSize = size,
			},
			opponents = Enumerable.Repeat(new SelectedOpponent() { isRandom = true }, size.numberOfCivs - 1).ToList(),
			victoryConditions = new VictoryConditions { VictoryLocations = true },
		};
		EngineStorage.behaviors = gameMode.behaviors;
		setup.Populate(save);

		List<SaveTile> locations = save.Map.tiles.Where(t => t.overlays.Contains(Tile.TileOverlays.VICTORY_LOCATION)).ToList();
		Assert.Equal(size.numberOfCivs, locations.Count);
		foreach (SavePlayer player in save.Players.Where(p => !save.Civilizations.Find(c => c.name == p.civilization).isBarbarian)) {
			SaveUnit settler = save.Units.First(u => u.owner == player.id && u.prototype == save.Rules.StartUnitType1);
			Assert.Contains(locations, t => t.X == settler.currentLocation.X && t.Y == settler.currentLocation.Y);
		}
	}
}
