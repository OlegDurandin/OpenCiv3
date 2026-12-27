using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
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
		// A producer finishing exactly on an output turn can ship then.
		game.turn = game.timeOptions.turnLimit - 2;
		producer.unitFrequency = game.turn + 1;
		city.SetStoredShields(player.ShieldCost(producer) - 1);
		Assert.True(C7Engine.AI.ScenarioAI.BuildingBonus(game, city, producer) > 0);
		producer.unitFrequency++;
		Assert.Equal(0, C7Engine.AI.ScenarioAI.BuildingBonus(game, city, producer));
	}

	[SkippableFact]
	public void DiscoveryProducesTreasureWithRequiredResources() {
		var game = Scenario("6");
		var city = game.cities.First(c => c.IsCapital() && !c.owner.isBarbarians);
		var producer = game.Buildings.First(b => b.unitProduced?.isFlag == true && b.requiredResources.Any());
		Assert.True(producer.unitFrequency > 0);
		city.AddBuilding(producer);
		game.turn = producer.unitFrequency;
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
			await TurnHandling.AdvanceTurn();
			while (!game.gameOver) {
				int before = game.turn;
				Assert.True(before < game.timeOptions.turnLimit, $"No victory by turn {before}");
				TurnHandling.OnEndTurn(controller);
				controller.hasPlayedThisTurn = true;
				await TurnHandling.AdvanceTurn();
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
				var objectives = game.players.Where(p => !p.defeated && p.campaign != null)
					.Select(p => (player: p, city: game.GetPlayer(p.campaign.Enemy)?.cities.Find(c => c.id == p.campaign.Objective)))
					.Where(o => o.city != null)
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
				int best = game.players.Where(p => !p.defeated && !p.isBarbarians).Max(p => VictoryPoints.OfSide(game, p));
				Assert.Equal(best, VictoryPoints.OfSide(game, game.winner));
			}
		} finally {
			game.scenarioTrace = null;
			EngineStorage.messagesToUI.Clear();
			EngineStorage.uiControllerID = previous;
			EngineStorage.animationsEnabled = animations;
		}
	}
}
