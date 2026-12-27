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

	private C7GameData.GameData Load(string number, out string file, out string difficulty) {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		var folder = Path.Combine(Civ3Location.GetCiv3Path(), "Conquests", "Conquests");
		Skip.IfNot(Directory.Exists(folder), "Conquests folder missing.");
		file = Directory.GetFiles(folder, number + " *.biq").SingleOrDefault();
		Skip.If(file == null, $"Conquest {number} missing.");
		var save = ImportCiv3.ImportBiq(file, PathUtils.defaultBicPath,
			mod => Path.GetFullPath(Path.Combine(folder, mod.Replace('\\', '/'), "Text", "PediaIcons.txt")),
			_ => Path.Combine(folder, "..", "Text", "Civilopedia.txt"));
		save.Seed = 123456;
		save.VictoryConditions.PreserveRandomSeed = true;
		difficulty = save.GameDifficulty.Name;
		return save.ToGameData(fixture.behaviors);
	}

	private C7GameData.GameData Scenario(string number) {
		var game = Load(number, out _, out _);
		EngineStorage.InitializeGameDataForTests(game);
		return game;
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

	[SkippableFact]
	public void MesoamericanCaptiveNeedsRitualAndBenefitsFromAltar() {
		var game = Scenario("5");
		var founder = game.mapUnits.First(u => u.unitType.isSettler && !u.owner.isBarbarians);
		var player = founder.owner;
		var rival = game.players.First(p => !p.isBarbarians && p != player);
		var city = CityInteractions.BuildCity(founder.location, player, player.GetNextCityName());
		var captor = game.SpawnUnit(player, game.unitPrototypes.First(p => p.enslaves && p.IsLandUnit()), city.location);
		var loser = rival.units.First();
		int before = player.units.Count;
		for (int i = 0; i < 100 && player.units.Count == before; i++)
			captor.RollToEnslave(loser);
		Assert.Equal(before + 1, player.units.Count);
		var captive = player.units.Last();
		Assert.Equal(rival.civilization, captive.nationality);
		Assert.False(captive.movementPoints.canMove);
		captive.movementPoints.reset(1);
		var ritual = game.techs.Single(t => t.PermitsSacrifice);
		player.knownTechs.Remove(ritual.id);
		Assert.Equal(0, Sacrifice.Culture(captive));
		player.knownTechs.Add(ritual.id);
		int reward = Sacrifice.Culture(captive);
		Assert.True(reward > 0);
		city.AddBuilding(game.Buildings.First(b => b.doublesSacrifice));
		Assert.Equal(2 * reward, Sacrifice.Culture(captive));
		int culture = city.GetCulture();
		Assert.True(Sacrifice.Execute(captive, city, 2 * reward));
		Assert.False(Sacrifice.Execute(captive, city, 2 * reward));
		Assert.Equal(culture + 2 * reward, city.GetCulture());
	}

	[SkippableFact]
	public async Task PlayToVictory() {
		var number = Environment.GetEnvironmentVariable("OC3_CAMPAIGN");
		Skip.If(string.IsNullOrEmpty(number), "Set OC3_CAMPAIGN to a campaign number (1-9).");
		Assert.InRange(int.Parse(number), 1, 9);
		var game = Load(number, out var file, out var difficulty);
		var previous = EngineStorage.uiControllerID;
		bool animations = EngineStorage.animationsEnabled;
		EngineStorage.InitializeGameDataForTests(game);
		var controller = game.players.First(p => !p.isBarbarians && !p.defeated);
		foreach (var p in game.players) p.isHuman = false;
		var path = Environment.GetEnvironmentVariable("OC3_CAMPAIGN_LOG") ?? $"campaign-{number}.tsv";
		using var log = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
		log.WriteLine($"# {Path.GetFileName(file)} limit={game.timeOptions.turnLimit} seed={game.seed} difficulty={difficulty}");
		var events = new System.Collections.Generic.List<string>();
		game.scenarioTrace = (player, detail) => events.Add($"{player.civilization.name}/{detail}");
		log.WriteLine("turn\tcities\tunits\tplagues\tinfected\tflags\tescorts\tpoints\tlocations\tvictory\twinners\tobjectives\tevents");
		try {
			EngineStorage.animationsEnabled = false;
			EngineStorage.uiControllerID = controller.id;
			TurnHandling.OnBeginTurn();
			TurnHandling.InitTurnData();
			await TurnHandling.AdvanceTurn();
			while (!game.gameOver) {
				int before = game.turn;
				Assert.True(before < game.timeOptions.turnLimit, $"No victory by turn {before}");
				TurnHandling.OnEndTurn(controller);
				controller.hasPlayedThisTurn = true;
				await TurnHandling.AdvanceTurn();
				var result = EngineStorage.messagesToUI.OfType<MsgVictory>().SingleOrDefault();
				EngineStorage.messagesToUI.Clear();
				var holders = VictoryPoints.Locations(game).Select(t => VictoryPoints.Holder(t)?.civilization.name ?? "-");
				var objectives = game.players.Where(p => !p.defeated && p.campaign != null)
					.Select(p => (player: p, city: game.GetPlayer(p.campaign.Enemy)?.cities.Find(c => c.id == p.campaign.Objective)))
					.Where(o => o.city != null && VictoryPoints.IsLocation(o.city.location))
					.Select(o => $"{o.player.civilization.name}/{o.city.name}/{(o.player.campaign.Overseas ? "sea" : "land")}/{(o.player.campaign.Launched ? "attack" : "prepare")}");
				log.WriteLine(string.Join("\t", game.turn, game.cities.Count, game.mapUnits.Count,
					game.plague?.Occurrences ?? 0, game.plague?.Affected.Count ?? 0,
					game.mapUnits.Count(u => u.unitType.isFlag), game.mapUnits.Count(u => !u.unitType.isFlag && u.flagOrigin != null),
					game.players.Sum(p => (long)p.victoryPoints), string.Join(",", holders),
					result?.victory.GetType().Name, string.Join(",", game.Winners().Select(p => p.civilization.name)),
					string.Join(",", objectives), string.Join(" | ", events)));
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
