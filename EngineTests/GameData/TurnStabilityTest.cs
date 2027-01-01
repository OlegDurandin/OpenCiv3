using System;
using System.IO;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class TurnStabilityTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player player;
	private readonly City city;

	public TurnStabilityTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		player = game.players.Single(p => p.isHuman);
		Tile tile = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any());
		city = CityInteractions.BuildCity(tile, player, "Rome");
		EngineStorage.messagesToUI.Clear();
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	[Fact]
	public void PreplacedTownKeepsOpeningTradeButNotThePalaceAcrossReload() {
		game.turn = 0;
		var site = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.HasCity()
			&& !t.unitsOnTile.Any() && t.DistanceTo(city.location) >= 4);
		var palace = CityInteractions.BuildCity(site, player, "New capital");
		city.capital = false;
		palace.capital = true;
		player.initialTradeCenter = city.id;
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var owner = loaded.GetPlayer(player.id);
		var original = owner.cities.Single(c => c.id == city.id);
		var capital = owner.cities.Single(c => c.id == palace.id);
		Assert.True(capital.IsCapital());
		Assert.True(owner.HasCapitalTrade(original));
		Assert.False(owner.HasCapitalTrade(capital));
		loaded.turn++;
		Assert.False(owner.HasCapitalTrade(original));
		Assert.True(owner.HasCapitalTrade(capital));
	}

	[Theory]
	[InlineData(Government.HurryProductionType.ForcedLabor)]
	[InlineData(Government.HurryProductionType.PaidLabor)]
	public void HurryBarracksChargesOnlyOnce(Government.HurryProductionType type) {
		player.government = game.governments.First(g => g.hurryingType == type);
		player.gold = 1000;
		city.AddDefaultCitizen(game);
		city.SetItemBeingProduced(game.Buildings.First(b => b.name == "Barracks"));
		int cost = player.ShieldCost(city.itemBeingProduced);
		city.SetStoredShields(cost - 10);
		var details = city.GetHurryProductionDetails();
		Assert.Null(details.errorMessage);
		var order = new MsgDoHurryProduction(city, player, details);
		order.process();
		order.process();
		bool forced = type == Government.HurryProductionType.ForcedLabor;
		Assert.Equal(forced ? 1 : 2, city.residents.Count);
		Assert.Equal(forced ? game.rules.TurnPenaltyForEachHurrySacrifice : 0, city.turnsOfUnhappinessDueToPopRushing);
		Assert.Equal(forced ? 1000 : 1000 - 10 * game.rules.ShieldValueInGold, player.gold);
		Assert.Equal(cost, city.shieldsStored);
		Assert.NotNull(city.GetHurryProductionDetails().errorMessage);
		Assert.Single(EngineStorage.messagesToUI.OfType<MsgProductionHurried>());
	}

	[Fact]
	public void ForcedLaborRequiresEnoughResidentsAndTheConfirmedProject() {
		player.government = game.governments.First(g => g.hurryingType == Government.HurryProductionType.ForcedLabor);
		city.SetItemBeingProduced(game.Buildings.First(b => b.name == "Barracks"));
		city.SetStoredShields(player.ShieldCost(city.itemBeingProduced) - 10);
		Assert.NotNull(city.GetHurryProductionDetails().errorMessage);
		city.AddDefaultCitizen(game);
		var details = city.GetHurryProductionDetails();
		Assert.Equal(1, details.popCost);
		city.SetItemBeingProduced(game.Buildings.First(b => b.name == "Granary"));
		city.SetStoredShields(player.ShieldCost(city.itemBeingProduced) - 10);
		new MsgDoHurryProduction(city, player, details).process();
		Assert.Equal(2, city.residents.Count);
		Assert.Equal(1, city.GetHurryProductionDetails().popCost);
		Assert.Empty(EngineStorage.messagesToUI.OfType<MsgProductionHurried>());
	}

	[Fact]
	public void APreviousTestGamesAnimationCannotBlockTheNextCheckpoint() {
		var id = Guid.NewGuid();
		try {
			_ = EngineStorage.WaitForAnimationFinished(id);
			Assert.True(EngineStorage.HasPendingAnimations());
			EngineStorage.InitializeGameDataForTests(new C7GameData.GameData());
			Assert.False(EngineStorage.HasPendingAnimations());
		} finally {
			EngineStorage.pendingAnimations.Remove(id);
			EngineStorage.InitializeGameDataForTests(game);
		}
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async System.Threading.Tasks.Task IpadEndTurnPreservesOrdersBeforeAiOnlyWhenEnabled(bool enabled) {
		var root = Directory.CreateTempSubdirectory();
		var previousController = EngineStorage.uiControllerID;
		bool animations = EngineStorage.animationsEnabled;
		try {
			EngineStorage.uiControllerID = player.id;
			EngineStorage.animationsEnabled = false;
			game.turn = 28;
			player.gold = 137;
			city.name = "Новый город";
			foreach (var other in game.players.Where(p => p != player))
				other.hasPlayedThisTurn = true;
			await new MsgEndTurn { ResumeFolder = enabled ? root.FullName : null }.EndTurn();
			Assert.Equal(29, game.turn);
			string checkpoint = Autosave.LatestCheckpoint(root.FullName);
			if (!enabled) {
				Assert.Null(checkpoint);
				return;
			}
			Assert.NotNull(checkpoint);
			var restored = Autosave.ReadForContinue(root.FullName, checkpoint).Save.ToGameData(fixture.behaviors);
			var human = restored.players.Single(p => p.isHuman);
			Assert.Equal(28, restored.turn);
			Assert.False(human.hasPlayedThisTurn);
			Assert.Equal(137, human.gold);
			Assert.Equal("Новый город", human.cities.Single().name);
		} finally {
			EngineStorage.uiControllerID = previousController;
			EngineStorage.animationsEnabled = animations;
			root.Delete(true);
		}
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(3)]
	public void ReloadPreservesDisorderUntilTheNextCityUpdate(int turns) {
		city.isInCivilDisorder = turns > 0;
		city.turnsInCivilDisorder = turns;
		var loaded = Reload();
		var town = loaded.cities.Single(c => c.id == city.id);
		Assert.Equal(turns, town.turnsInCivilDisorder);
		Assert.Equal(turns > 0, town.isInCivilDisorder);
		Assert.Equal(turns > 0, town.CurrentProductionYield().useful == 0);
		town.owner.PersonalDifficulty(loaded).NumberOfCitizensBornContent = 10;
		town.owner.RecalculateCitizenMoods(loaded, goIntoDisorderIfUnhappy: true);
		Assert.False(town.isInCivilDisorder);
		Assert.Equal(0, town.turnsInCivilDisorder);
		Assert.True(town.CurrentProductionYield().useful > 0);
	}

	[Fact]
	public void ReloadPreservesDefensiveFireUntilNextTurn() {
		var catapult = game.unitPrototypes.First(p => p.name == "Catapult");
		game.SpawnUnit(player, catapult, city.location);
		var spent = player.units.Last();
		spent.defensiveBombardsRemaining = 0;
		game.SpawnUnit(player, catapult, city.location);
		var ready = player.units.Last();

		var loaded = Reload();
		var fired = loaded.mapUnits.Single(u => u.id == spent.id);
		Assert.Equal(0, fired.defensiveBombardsRemaining);
		Assert.Equal(1, loaded.mapUnits.Single(u => u.id == ready.id).defensiveBombardsRemaining);
		fired.OnBeginTurn();
		Assert.Equal(1, fired.defensiveBombardsRemaining);
	}

	[Fact]
	public void ImportedFacesSurviveReloadOnlyUntilTheNextMoodUpdate() {
		var save = SaveGame.FromGameData(game);
		var citizen = save.Cities.Single(c => c.id == city.id).residents.Single();
		citizen.importedMood = CityResident.Mood.Unhappy;
		var imported = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(imported);
		imported.onGameCreation();
		var loaded = Reload(imported);
		EngineStorage.InitializeGameDataForTests(loaded);
		loaded.onGameCreation();
		var town = loaded.cities.Single(c => c.id == city.id);
		var worker = town.residents.Single();
		Assert.Equal(CityResident.Mood.Unhappy, worker.mood);
		town.RecalculateCitizenMoods(loaded);
		Assert.False(worker.hasImportedMood);
		Assert.NotEqual(CityResident.Mood.Unhappy, worker.mood);
	}

	[Theory]
	[InlineData(false, 0)]
	[InlineData(true, 1)]
	public void AnarchyChargesOnlyWhenTheScenarioRequiresMaintenance(bool charge, int expected) {
		player.government = game.governments.First(g => g.transitionType);
		player.government.requiresMaintenance = charge;
		player.gold = 20;
		int before = player.CalculateGoldPerTurn();
		city.AddBuilding(game.Buildings.Single(b => b.name == "Temple"));
		Assert.Equal(expected, city.MaintenanceCosts());
		player.DoPerTurnFinanceUpdates(game);
		Assert.Equal(20 + before - expected, player.gold);
	}

	private C7GameData.GameData Reload(C7GameData.GameData source = null) {
		string path = Path.GetTempFileName();
		try {
			SaveGame.FromGameData(source ?? game).Save(path);
			return SaveGame.Load(path, s => s, s => s).ToGameData(fixture.behaviors);
		} finally {
			File.Delete(path);
		}
	}

	// Everything goes to science, so the treasury sees only the bills.
	private void EarnNothing() {
		player.taxRate = player.luxuryRate = 0;
		player.scienceRate = 10;
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void EmptyTreasuryAndMaintenanceDuringDisorderDoNotStopTheTurn(bool human) {
		game.gameDifficulty = game.difficulties[2];
		player.isHuman = human;
		player.gold = 0;
		city.isInCivilDisorder = true;
		EarnNothing();
		city.AddBuilding(game.Buildings.Single(b => b.name == "Temple"));
		Assert.Equal(-1, player.CalculateGoldPerTurn());

		player.DoPerTurnFinanceUpdates(game);

		// The forced sale leaves its price in the treasury.
		Assert.Equal(BuildingSales.Price(player, game.Buildings.Single(b => b.name == "Temple")), player.gold);
		Assert.Equal(1, player.LastSettlement.Value.Shortfall);
		Assert.True(city.IsCapital());
		Assert.Equal(0, city.MaintenanceCosts());
		player.DoPerTurnFinanceUpdates(game);
		Assert.Equal(0, player.LastSettlement.Value.Shortfall);
	}

	[Fact]
	public void PenaltyNeverDestroysThePalaceOrWondersWhenThereIsNothingElse() {
		game.gameDifficulty = game.difficulties[2];
		player.gold = 0;
		EarnNothing();
		city.AddBuilding(game.Buildings.Single(b => b.name == "Heroic Epic"));
		city.AddBuilding(game.Buildings.Single(b => b.name == "The Pyramids"));
		foreach (var cb in city.constructed_buildings) {
			cb.building.maintenanceCost = 1;
		}
		Assert.True(player.CalculateGoldPerTurn() < 0);
		player.DoPerTurnFinanceUpdates(game);
		Assert.Equal(0, player.gold);
		Assert.Equal(3, city.constructed_buildings.Count);
	}

	[Fact]
	public void OnlyTheEasiestLevelForgivesADeficit() {
		game.gameDifficulty = game.difficulties[0];
		player.gold = 0;
		EarnNothing();
		city.AddBuilding(game.Buildings.Single(b => b.name == "Temple"));
		player.DoPerTurnFinanceUpdates(game);
		Assert.Equal(0, player.gold);
		Assert.Equal(1, city.MaintenanceCosts());
		game.gameDifficulty = game.difficulties[1];
		player.DoPerTurnFinanceUpdates(game);
		Assert.Equal(0, city.MaintenanceCosts());
	}

	[Theory]
	[InlineData(0, 0)]
	[InlineData(1, 1)]
	[InlineData(2, 1)]
	public void DeficitDoesNotDisbandAnEntireArmyOrRewriteTheBudget(int difficulty, int losses) {
		game.gameDifficulty = game.difficulties[difficulty];
		player.gold = 0;
		player.scienceRate = 10;
		player.taxRate = 0;
		var warrior = game.unitPrototypes.Single(u => u.name == "Warrior");
		for (int i = 0; i < 10; i++) {
			city.AddUnit(warrior, game);
		}
		int count = player.units.Count;
		var budget = player.AggregateFlows();
		Assert.True(budget.Netflows() < -1);
		Assert.True(budget.beakers > 0);
		player.DoPerTurnFinanceUpdates(game);
		Assert.Equal(count - losses, player.units.Count);
		Assert.Equal(0, player.gold);
		Assert.Equal(10, player.scienceRate);
		Assert.Equal(budget.beakers, player.beakers);
	}

	[Fact]
	public void TreasuryCanCoverAnExactShortfall() {
		game.gameDifficulty = game.difficulties[2];
		player.gold = 1;
		EarnNothing();
		city.AddBuilding(game.Buildings.Single(b => b.name == "Temple"));
		player.DoPerTurnFinanceUpdates(game);
		Assert.Equal(0, player.gold);
		Assert.Equal(1, city.MaintenanceCosts());
	}

	[Fact]
	public void EveryDifficultyKeepsItsScoreMultiplierAcrossJson() {
		city.residents.Single().mood = CityResident.Mood.Happy;
		for (int i = 0; i < game.difficulties.Count; ++i) {
			game.gameDifficulty = game.difficulties[i];
			var loaded = Reload();
			Player human = loaded.players.Single(p => p.isHuman);
			human.cities.Single().residents.Single().mood = CityResident.Mood.Happy;
			Assert.Equal(ScoreVictory.ComputeTurnScore(player, game), ScoreVictory.ComputeTurnScore(human, loaded));
		}
	}

	[Fact]
	public void AverageKeepsFractionalProgressAcrossJson() {
		game.gameDifficulty = game.difficulties[0];
		city.residents.Single().mood = CityResident.Mood.Unhappy;
		player.UpdateHistory(game);
		int first = game.history[player.id.ToString()].Single().Score;
		city.residents.Single().mood = CityResident.Mood.Content;
		player.UpdateHistory(game);

		var loaded = Reload();
		Player human = loaded.players.Single(p => p.isHuman);
		human.cities.Single().residents.Single().mood = CityResident.Mood.Happy;
		human.UpdateHistory(loaded);
		Assert.Equal(first + 1, loaded.history[player.id.ToString()].Last().Score);
	}

	[Fact]
	public void LegacyHistoryContinuesFromItsRecordedAverage() {
		game.gameDifficulty = game.difficulties[0];
		int current = (int)ScoreVictory.ComputeTurnScore(player, game);
		var history = game.history[player.id.ToString()];
		history.Add(new HistTurnRecord { Score = current + 3 });
		history.Add(new HistTurnRecord { Score = current + 3 });
		player.UpdateHistory(game);
		Assert.Equal(current + 2, history.Last().Score);
	}

	[Fact]
	public void DisabledPreservationKeepsMapSeedButOmitsGameplayState() {
		game.victoryConditions.PreserveRandomSeed = false;
		C7GameData.GameData.rng.Next();
		Assert.Null(SaveGame.FromGameData(game).RandomState);
		var loaded = Reload();
		Assert.False(loaded.victoryConditions.PreserveRandomSeed);
		Assert.Equal(game.seed, loaded.seed);
		Assert.NotEqual(game.RandomState, loaded.RandomState);
	}

	[Fact]
	public void ConquestsCheckpointContinuesTheSavedGameplayStream() {
		var save = fixture.saveGame.Clone();
		save.Seed = 510823633;
		save.UseCiv3Random = true;
		save.RandomState = unchecked((uint)-2063954779);
		var imported = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(imported);
		var random = C7GameData.GameData.rng;
		Assert.Equal(8742 / 32768.0, random.NextDouble());
		Assert.Equal(26, random.Next(100));
		var checkpoint = SaveGame.FromGameData(imported);
		Assert.Equal(564463659UL, checkpoint.RandomState);
		var loaded = checkpoint.Clone().ToGameData(fixture.behaviors);
		Assert.Equal(save.Seed, loaded.seed);
		Assert.Equal(22531 / 32768.0, C7GameData.GameData.rng.NextDouble());
		Assert.Equal(31, C7GameData.GameData.rng.Next(100));
		Assert.Equal(8113 / 32768f, C7GameData.GameData.rng.NextSingle());
	}

	// Consecutive original autosaves, turns 26 through 30. These counts
	// describe the original game's draws, not how many orders our AI issues.
	[Theory]
	[InlineData(-2063954779, 166, 658678119)]
	[InlineData(658678119, 176, -643801161)]
	[InlineData(-643801161, 209, 720949140)]
	[InlineData(720949140, 189, -460087231)]
	public void ConquestsRollsReachTheNextSavedState(int before, int draws, int after) {
		var random = new GameRandom(unchecked((uint)before), conquests: true);
		for (int i = 0; i < draws; i++)
			random.NextDouble();
		Assert.Equal((ulong)unchecked((uint)after), random.State);
	}

	[Fact]
	public void OldSavesWithoutRandomStateStartFromTheMapSeed() {
		SaveGame old = fixture.saveGame.Clone();
		Assert.Null(old.RandomState);
		Assert.True(old.VictoryConditions.PreserveRandomSeed);
		var loaded = old.ToGameData(fixture.behaviors);
		Assert.Equal(new GameRandom((ulong)loaded.seed).Next(), C7GameData.GameData.rng.Next());
	}

	[Fact]
	public void ReloadContinuesTheRandomStream() {
		Random random = C7GameData.GameData.rng;
		for (int i = 0; i < 17; i++) {
			random.Next(100);
		}
		Reload();
		Random resumed = C7GameData.GameData.rng;
		Assert.NotSame(random, resumed);
		Assert.Equal(random.NextDouble(), resumed.NextDouble());
		Assert.Equal(random.Next(90, 110), resumed.Next(90, 110));
		Assert.Equal(random.Next(), resumed.Next());
		int[] a = Enumerable.Range(0, 20).ToArray();
		int[] b = a.ToArray();
		random.Shuffle(a);
		resumed.Shuffle(b);
		Assert.Equal(a, b);
	}
}
