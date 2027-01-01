using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;
using UnitOrder = QueryCiv3.Sav.UnitOrder;

namespace EngineTests.GameData;

// Optional, read-only comparison against a local collection of Conquests SAVs.
// Does not write save paths, city names or player names to the report.
public partial class ConquestsSnapshotTest(SaveGameFixture fixture) : IClassFixture<SaveGameFixture> {
	// Compare to the same raw records both on entering play and after a JSON
	// checkpoint. Neither path should begin another turn.
	private static void CheckSavedTurn(QueryCiv3.SavData raw, C7GameData.GameData game) {
		Assert.Equal(raw.Game.TurnNumber, game.turn);
		Assert.Equal(raw.Wrld.WorldSeed, game.seed);
		Assert.Equal(raw.Game.PreserveRandomSeed, game.victoryConditions.PreserveRandomSeed);
		Assert.True(game.UseCiv3Random);
		if (raw.Game.PreserveRandomSeed)
			Assert.Equal((ulong)unchecked((uint)raw.Game.RandomSeed), game.RandomState);
		var slots = Enumerable.Range(0, raw.Lead.Length).Where(i => raw.Lead[i].RaceID >= 0).ToArray();
		Assert.Equal(slots.Length, game.players.Count);
		var players = slots.Zip(game.players).ToDictionary(pair => pair.First, pair => pair.Second);
		var ranks = PeaceTalks.PowerRanks(game);
		foreach (int i in slots.Where(i => i > 0)) {
			if (raw.Lead[i].PowerRank > 0 && ranks.TryGetValue(players[i], out int rank))
				Assert.Equal(32 - raw.Lead[i].PowerRank, rank);
			if (!players[i].defeated) {
				foreach (int target in raw.LeadContTargetCity[i].Where(id => id >= 0)) {
					var city = raw.City.Single(c => c.ID == target);
					var objective = game.map.tileAt(city.X, city.Y).cityAtTile;
					Assert.Contains(objective.id, players[i].playerRelationships[objective.owner.id].importedWarTargets);
				}
			}
			var timers = raw.Lead[i].GetRefuseContactForTurns();
			foreach (int j in slots.Where(j => j > 0 && j != i)) {
				if (!players[i].playerRelationships.TryGetValue(players[j].id, out var relation)) continue;
				var record = raw.ReputationRelationship[i][j];
				Assert.Equal(record.WarDamage, relation.warDamage);
				Assert.Equal(record.WarGrievance, relation.warGrievance);
				var tribute = raw.Lead[i].TributeWith(j);
				Assert.Equal(tribute.credit, relation.tributeCredit);
				Assert.Equal(tribute.delay, relation.initiativeDelay);
				Assert.Equal(record.PassageAbuse, relation.passageAbuseCount);
				Assert.Equal(record.BrokenAlliance, relation.brokenAllianceCount);
				Assert.Equal(record.Gift, relation.giftGold);
				Assert.Equal(record.ICBM > 0, relation.nukedUs);
				Assert.Equal(timers[j] > 0 ? game.turn + timers[j] : -1, relation.refuseContactUntilTurn);
				Assert.Equal(record.CancelledDeal > 0, players[j].brokenDealPartners.Contains(players[i].id));
			}
		}
		if (raw.Rplt != null) {
			// Two opponents may use the same civilization. Founding a town
			// must still identify the actual participant in the replay.
			var founders = from i in Enumerable.Range(0, raw.Rplt.Length)
				from entry in raw.RpltRple[i]
				where entry.EventType == 1 && entry.Player > 0 && players.ContainsKey(entry.Player)
				select (raw.Rplt[i].TurnNumber, (int)entry.XLocation, (int)entry.YLocation, players[entry.Player].id);
			Assert.Equal(founders, game.replay.Where(e => e.Kind == ReplayKind.CityFounded).Select(e => (e.Turn, e.X, e.Y, e.Player)));
		}
		foreach (var (slot, player) in players) {
			Assert.Equal(!player.isBarbarians && !raw.Game.RemainingPlayers[slot], player.defeated);
			Assert.Equal(raw.Lead[slot].VictoryPoints, player.victoryPoints);
			Assert.Equal(raw.Lead[slot].Gold, player.gold);
			if (!player.isBarbarians && player.cities.Count > 0)
				Assert.Equal(raw.Lead[slot].AdvanceCount, player.knownTechs.Count);
			for (int k = 0; k < raw.KnownTechFlags.Length; k++)
				Assert.Equal(raw.KnownTechFlags[k][slot], player.knownTechs.Contains(game.techs[k].id));
			var history = game.history.GetValueOrDefault(player.id.ToString()) ?? [];
			int count = 0;
			for (int i = 0; i < raw.HistTurn.Length; i++) {
				int pos = Array.IndexOf(raw.TurnCiv[i], slot);
				if (pos == -1) continue;
				var entry = history[count++];
				Assert.Equal((raw.HistTurn[i].Date, raw.TurnScore[i][pos], raw.TurnPower[i][pos],
					raw.TurnCulture[i][pos], raw.TurnVP[i]?[pos] ?? 0),
					(entry.Date, entry.Score, entry.Power, entry.Culture, entry.VP));
			}
			Assert.Equal(count, history.Count);
		}

		// MovementUsed is measured in road steps. Max speed can depend on
		// passengers, the owner and active wonders.
		int rate = raw.Bic.Rule[0].MovementAlongRoads;
		Assert.True(rate > 0);
		Assert.Equal(1f / rate, game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.ROAD).movementCost);
		Assert.Equal(raw.Unit.Length, game.mapUnits.Count);
		var units = raw.Unit.Zip(game.mapUnits).ToDictionary(pair => pair.First.ID, pair => pair.Second);
		foreach (var (record, unit) in raw.Unit.Zip(game.mapUnits)) {
			Assert.Equal((record.X, record.Y), (unit.location.XCoordinate, unit.location.YCoordinate));
			Assert.Same(players[record.OwnerID], unit.owner);
			Assert.Equal(raw.Bic.Prto[record.UnitType].Name, unit.unitType.name);
			Assert.Equal(record.Fortified, unit.isFortified);
			bool route = record.Order is UnitOrder.RoadTo or UnitOrder.RailroadTo;
			bool journey = route || (record.Order == UnitOrder.GoTo && record.WorkerJob < 0
				&& (record.GoToX, record.GoToY) != (record.X, record.Y));
			if (journey && record.LoadedOnUnitId < 0
					&& (uint)record.GoToX < game.map.numTilesWide && (uint)record.GoToY < game.map.numTilesTall
					&& game.map.isTileAt(record.GoToX, record.GoToY))
				Assert.Same(game.map.tileAt(record.GoToX, record.GoToY), unit.automationTarget);
			else
				Assert.Null(unit.automationTarget);
			Assert.Equal(record.LoadedOnUnitId < 0 && (unit.automationTarget != null
				|| record.Order is UnitOrder.Explore or UnitOrder.CleanPollution
				|| (record.IsAutomated && !journey && !record.Fortified)), unit.isAutomated);
			if (record.Order == UnitOrder.Explore)
				Assert.Equal(MapUnit.AutomationMode.Explore, unit.automation);
			Assert.Equal(record.LoadedOnUnitId < 0 ? null : units[record.LoadedOnUnitId].id, unit.loadedOnUnitId);
			int maximum = unit.MaxMovementPoints();
			float left = maximum - record.MovementUsed / (float)rate;
			Assert.Equal(Math.Clamp(left, 0, maximum), unit.movementPoints.remaining, 5);
			Assert.Equal(record.WonWithoutPromotion, unit.wonWithoutPromotion);
			Assert.Equal(record.AttackedThisTurn, unit.hasAttackedThisTurn);
			Assert.Equal(record.GeneratedLeader, unit.hasProducedLeader);
			Assert.Equal(record.UsedDefensiveBombard ? 0 : 1, unit.defensiveBombardsRemaining);
			Assert.Same(record.WorkerJob < 0 ? null : game.Terraforms[record.WorkerJob], unit.WorkerJob);
			if (record.WorkerJob >= 0) {
				Assert.Equal(record.WorkerProgressTowardsJob, unit.WorkerProgressTowardsJob);
			}
		}

		ProductionOrder Order(int index, int type) {
			if (type == 2) return new(ProducibleType.UNIT, raw.Bic.Prto[index].Name);
			var b = raw.Bic.Bldg[index];
			return new(type == 0 || b.CivilopediaEntry == "BLDG_Wealth" ? ProducibleType.INFLOW : ProducibleType.BUILDING, b.Name);
		}
		Assert.Equal(raw.City.Length, game.cities.Count);
		var garrisons = raw.Unit.ToLookup(u => (u.X, u.Y), u => units[u.ID].id.ToString());
		foreach (var record in raw.City) {
			var tile = game.map.tileAt(record.X, record.Y);
			var city = tile.cityAtTile;
			Assert.NotNull(city);
			Assert.Same(players[record.Owner], city.owner);
			Assert.Equal((record.TotalFood, record.ShieldsCollected), (city.foodStored, city.shieldsStored));
			Assert.InRange(record.TurnsSafeFromFlips, 0, CultureFlip.SafeTurnsAfterTransfer);
			Assert.Equal(record.TurnsSafeFromFlips, city.turnsSafeFromFlips);
			Assert.Equal(Order(record.Constructing, record.ConstructingType), ProductionOrder.From(city.itemBeingProduced));
			Assert.Equal(record.GetProductionQueue().Select(q => Order(q.index, q.type)), city.ProductionQueue.Select(ProductionOrder.From));
			Assert.Equal(garrisons[(record.X, record.Y)].Order(), tile.unitsOnTile.Select(u => u.id.ToString()).Order());
		}
	}

	private static IEnumerable<object> Deals(C7GameData.GameData game) =>
		from player in game.players
		from relation in player.playerRelationships.OrderBy(pair => pair.Key.ToString())
		from deal in relation.Value.multiTurnDeals
		select new {
			owner = player.id, partner = relation.Key, deal.dealType, deal.dealSubType, deal.dealDetails,
			deal.goldPerTurn, deal.resourcePerTurn, deal.againstPlayer, deal.turnStartDeal, deal.turnEndDeal
		};

	private static IEnumerable<string> Saves(string folder) =>
		Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
			.Where(f => f.EndsWith(".sav", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal);

	// The normal turn loop pauses for human decisions. Close offers without
	// trading, agree to withdraw, decline tribute and abstain in elections.
	private static async Task FinishTurn() {
		EngineStorage.pendingMessages.Clear();
		EngineStorage.messagesToUI.Clear();
		var turn = TurnHandling.AdvanceTurn().WaitAsync(TimeSpan.FromMinutes(2));
		while (!turn.IsCompleted) {
			while (EngineStorage.TryDequeueNextMessageToUI(out var message)) {
				MessageToEngine answer = message switch {
					MsgShowTradeOffer => new MsgDiplomacyCompleted(),
					MsgLeaveTerritoryDemand => new MsgLeaveTerritoryAnswer(true),
					MsgTributeDemand => new MsgTributeAnswer(false),
					MsgCityWantsToJoin => new MsgCityWantsToJoinAnswer(true),
					MsgUNCallElection => new MsgUNCallElectionAnswer(false),
					MsgUNVote => new MsgUNVoteAnswer(null),
					_ => null
				};
				if (answer == null) continue;
				answer.send();
				EngineStorage.ProcessNextMessageToEngine();
				break;
			}
			await Task.WhenAny(turn, Task.Delay(10));
		}
		await turn;
	}

	[SkippableFact]
	public async Task ResumeImportedTurnAndCheckpointAgain() {
		string folder = Environment.GetEnvironmentVariable("OC3_SAVES");
		Skip.If(string.IsNullOrWhiteSpace(folder), "Set OC3_SAVES to a folder of playable Conquests saves.");
		int played = 0;
		var previous = EngineStorage.uiControllerID;
		bool animations = EngineStorage.animationsEnabled;
		try {
			EngineStorage.animationsEnabled = false;
			foreach (var path in Saves(folder)) {
				var save = ImportCiv3.ImportSav(path, PathUtils.defaultBicPath, _ => PathUtils.defaultPediaIconsPath,
					_ => PathUtils.defaultCivilopediaTextPath);
				if (save.GameOver) continue;
				var game = save.ToGameData(fixture.behaviors);
				EngineStorage.InitializeGameDataForTests(game);
				game.onGameCreation();
				var human = game.players.Single(p => p.isHuman);
				var counts = game.history.ToDictionary(pair => pair.Key, pair => pair.Value.Count);
				EngineStorage.uiControllerID = human.id;
				// Do not reset moves or attack flags on a partially played turn.
				foreach (var unit in human.units.Where(u => u.automationTarget != null).ToList())
					await unit.PerformBusyAction();
				TurnHandling.OnEndTurn(human);
				human.hasPlayedThisTurn = true;
				await FinishTurn();
				Assert.Equal(save.TurnNumber + 1, game.turn);
				var next = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
				EngineStorage.InitializeGameDataForTests(next);
				next.onGameCreation();
				Assert.Equal(game.turn, next.turn);
				Assert.True(next.UseCiv3Random);
				if (game.victoryConditions.PreserveRandomSeed)
					Assert.Equal(game.RandomState, next.RandomState);
				else
					Assert.Null(SaveGame.FromGameData(next).RandomState);
				Assert.Equal(Deals(game), Deals(next));
				Assert.Equal(game.cities.Count, next.cities.Count);
				foreach (var (city, loaded) in game.cities.Zip(next.cities)) {
					Assert.Equal((city.id, city.owner.id, city.foodStored, city.shieldsStored),
						(loaded.id, loaded.owner.id, loaded.foodStored, loaded.shieldsStored));
					Assert.Equal(ProductionOrder.From(city.itemBeingProduced), ProductionOrder.From(loaded.itemBeingProduced));
					Assert.Equal(city.ProductionQueue.Select(ProductionOrder.From), loaded.ProductionQueue.Select(ProductionOrder.From));
				}
				Assert.Equal(game.mapUnits.Select(UnitState), next.mapUnits.Select(UnitState));
				foreach (var p in game.players.Where(p => !p.isBarbarians)) {
					var history = next.history[p.id.ToString()];
					Assert.Equal(counts[p.id.ToString()] + 1, history.Count);
					var last = game.history[p.id.ToString()].Last();
					Assert.Equal((last.Score, last.CumulativeScore, last.VP), (history.Last().Score, history.Last().CumulativeScore, history.Last().VP));
				}
				EngineStorage.messagesToUI.Clear();
				played++;
			}
			Skip.If(played == 0, "No unfinished Conquests games found.");
			Console.WriteLine($"Advanced and reloaded {played} Conquests games.");
		} finally {
			EngineStorage.uiControllerID = previous;
			EngineStorage.animationsEnabled = animations;
			EngineStorage.messagesToUI.Clear();
		}

		static object UnitState(MapUnit unit) => new {
			unit.id, owner = unit.owner.id, unit.location.XCoordinate, unit.location.YCoordinate,
			unit.loadedOnUnitId, unit.isFortified, unit.isAutomated, unit.automation, unit.movementPoints.remaining,
			unit.hasAttackedThisTurn, unit.defensiveBombardsRemaining, job = unit.WorkerJob?.Id, unit.WorkerProgressTowardsJob,
			target = unit.automationTarget?.Id
		};
	}

	private static (byte[] bytes, byte[] rules, QueryCiv3.SavData raw) ReadTradeFixture() {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		string path = Path.Combine(Environment.GetEnvironmentVariable("OC3_TEST_DATA") ?? PathUtils.getDataPath(""),
			"saves", "multi-turn-deals", "MultiTurnDeal_Save_B.SAV");
		Skip.IfNot(File.Exists(path), "Requires the local B trade fixture.");
		var rules = QueryCiv3.Util.ReadFile(PathUtils.defaultBicPath);
		var bytes = QueryCiv3.Util.ReadFile(path);
		return (bytes, rules, new QueryCiv3.SavData(bytes, rules));
	}

	[SkippableFact]
	public void ImportedReportsPointToTheOffenderAndSurviveACheckpoint() {
		var (_, _, raw) = ReadTradeFixture();
		ref var record = ref raw.ReputationRelationship[2][1];
		record = new() { WarDeclarationCount = 2, Tribute = 2, Concessions = 1, Refusals = 3,
			WarGrievance = 14, AttitudeBonus28 = 3, AttitudePenalty48 = 1 };
		record.CancelledDeal = record.BrokenAlliance = record.PassageAbuse = 1;
		record.WarDamage = 11;
		record.Gift = 40;
		record.ICBM = 1;
		var save = ImportCiv3.ImportSav(raw, _ => PathUtils.defaultPediaIconsPath, _ => PathUtils.defaultCivilopediaTextPath);
		var game = save.ToGameData(fixture.behaviors);
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		var offender = loaded.players[1];
		var victim = loaded.players[2];
		var report = victim.playerRelationships[offender.id];
		Assert.Equal(1, offender.dealsBroken);
		Assert.Equal(victim.id, Assert.Single(offender.brokenDealPartners));
		Assert.False(Reputation.TrustedWithCredit(offender, victim));
		Assert.True(Reputation.KnowsPassageAbuse(victim, offender, loaded));
		Assert.Equal(11, report.warDamage);
		Assert.Equal(14, report.warGrievance);
		Assert.Equal(8 + 4 + 8 + 2 + 4 - 1 + 3 - 1 + 1, report.attitudeMemory);
		Assert.Equal(40, report.giftGold);
		Assert.True(report.nukedUs);
		Assert.True(offender.usedNuclearWeapons);
		Assert.False(victim.usedNuclearWeapons);
	}

	[SkippableTheory]
	[InlineData(true, 0, "Domination")]
	[InlineData(false, 3, "Diplomatic")]
	public async Task ContinuingAFinishedSavKeepsItsResult(bool humanWon, int code, string title) {
		var (bytes, rules, raw) = ReadTradeFixture();
		var winner = raw.Lead.First(l => l.RaceID >= 0 && l.PlayerID > 0 && (l.PlayerID == 1) == humanWon);
		int offset = bytes.AsSpan().IndexOf(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref raw.Game, 1)));
		Assert.True(offset >= 0);
		BitConverter.GetBytes(code).CopyTo(bytes, offset + 52);
		BitConverter.GetBytes(winner.PlayerID).CopyTo(bytes, offset + 56);
		var changed = new QueryCiv3.SavData(bytes, rules);
		var save = ImportCiv3.ImportSav(changed, _ => PathUtils.defaultPediaIconsPath, _ => PathUtils.defaultCivilopediaTextPath);
		Assert.True(save.GameOver);
		Assert.Equal(humanWon, save.Winner.human);
		var previous = EngineStorage.uiControllerID;
		bool animations = EngineStorage.animationsEnabled;
		try {
			EngineStorage.animationsEnabled = false;
			var game = save.ToGameData(fixture.behaviors);
			EngineStorage.InitializeGameDataForTests(game);
			game.onGameCreation();
			var human = game.players.Single(p => p.isHuman);
			Assert.Equal(humanWon, game.Winners().Contains(human));
			Assert.Equal(title, game.Civ3ResultTitle);
			EngineStorage.uiControllerID = human.id;
			TurnHandling.OnEndTurn(human);
			human.hasPlayedThisTurn = true;
			await FinishTurn();
			Assert.Equal(save.TurnNumber + 1, game.turn);
			var next = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
			Assert.True(next.gameOver);
			Assert.Equal(save.Winner.id, next.winner.id);
			Assert.Equal(code, next.civ3VictoryType);
			Assert.Equal(title, next.Civ3ResultTitle);
		} finally {
			EngineStorage.uiControllerID = previous;
			EngineStorage.animationsEnabled = animations;
			EngineStorage.messagesToUI.Clear();
		}
	}

	[SkippableFact]
	public void AllNinePendingOrdersAreSeparateFromTheActiveProject() {
		var (bytes, rules, raw) = ReadTradeFixture();
		int city = Array.FindIndex(raw.City, c => c.Owner == 1 && c.ShieldsCollected > 0);
		Assert.True(city >= 0);
		int worker = Array.FindIndex(raw.Bic.Prto, p => p.CivilopediaEntry == "PRTO_Worker");
		int granary = Array.FindIndex(raw.Bic.Bldg, b => b.CivilopediaEntry == "BLDG_Granary");
		int wealth = Array.FindIndex(raw.Bic.Bldg, b => b.CivilopediaEntry == "BLDG_Wealth");
		Assert.True(worker >= 0 && granary >= 0 && wealth >= 0);
		// CITY is split around variable-length arrays. Locate only its fixed prefix.
		int offset = bytes.AsSpan().IndexOf(MemoryMarshal.AsBytes(raw.City.AsSpan(city, 1))[..64]);
		Assert.True(offset >= 0);
		int[] queue = [9, worker, 2, worker, 2, granary, 1, worker, 2, worker, 2,
			worker, 2, worker, 2, worker, 2, wealth, 1];
		MemoryMarshal.AsBytes(queue.AsSpan()).CopyTo(bytes.AsSpan(offset + 416));
		var changed = new QueryCiv3.SavData(bytes, rules);
		Assert.Equal(9, changed.City[city].QueueSlotsUsed);
		var save = ImportCiv3.ImportSav(changed, _ => PathUtils.defaultPediaIconsPath, _ => PathUtils.defaultCivilopediaTextPath);
		var game = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		game.onGameCreation();
		CheckSavedTurn(changed, game);
		var checkpoint = SaveGame.FromGameData(game);
		var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(checkpoint, IosSaveJson.Options);
		var loaded = System.Text.Json.JsonSerializer.Deserialize<SaveGame>(json, IosSaveJson.Options).ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		loaded.onGameCreation();
		CheckSavedTurn(changed, loaded);
		var orders = loaded.cities[city].ProductionQueue;
		Assert.Equal(9, orders.Count);
		Assert.Same(orders[0], orders[1]);
		Assert.IsType<Building>(orders[2]);
		Assert.IsType<Inflow>(orders[8]);
	}

	[SkippableFact]
	public void SpentDefensiveShotSurvivesSavImportAndCheckpoint() {
		var (bytes, rules, raw) = ReadTradeFixture();
		int index = Array.FindIndex(raw.Unit, u => raw.Bic.Prto[u.UnitType].BombardStrength > 0);
		Assert.True(index >= 0);
		// The fixture has no spent shots. Mark one UNIT in memory and parse it again.
		int offset = bytes.AsSpan().IndexOf(MemoryMarshal.AsBytes(raw.Unit.AsSpan(index, 1)));
		Assert.True(offset >= 0);
		bytes[offset + 48] |= 0x40;
		var changed = new QueryCiv3.SavData(bytes, rules);
		var save = ImportCiv3.ImportSav(changed, _ => PathUtils.defaultPediaIconsPath, _ => PathUtils.defaultCivilopediaTextPath);
		var game = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		game.onGameCreation();
		Assert.Same(game.mapUnits[index], Assert.Single(game.mapUnits, u => u.defensiveBombardsRemaining == 0));
		var resumed = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(resumed);
		resumed.onGameCreation();
		var shooter = resumed.mapUnits[index];
		Assert.Equal(0, shooter.defensiveBombardsRemaining);
		shooter.OnBeginTurn();
		Assert.Equal(1, shooter.defensiveBombardsRemaining);
	}

	[SkippableFact]
	public async Task WorkerAndScoutReachTheSquaresRecordedInTheNextSav() {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		string folder = Path.Combine(Environment.GetEnvironmentVariable("OC3_TEST_DATA") ?? PathUtils.getDataPath(""),
			"saves", "multi-turn-deals");
		string before = Path.Combine(folder, "MultiTurnDeal_Save_B.SAV");
		string after = Path.Combine(folder, "MultiTurnDeal_Save_C.SAV");
		Skip.IfNot(File.Exists(before) && File.Exists(after), "Requires the local B and C trade fixtures.");
		var rules = QueryCiv3.Util.ReadFile(PathUtils.defaultBicPath);
		var first = new QueryCiv3.SavData(QueryCiv3.Util.ReadFile(before), rules);
		var second = new QueryCiv3.SavData(QueryCiv3.Util.ReadFile(after), rules);
		Assert.Equal(first.Game.TurnNumber + 1, second.Game.TurnNumber);
		int index = Array.FindIndex(first.Unit, u => u.OwnerID == 1 && u.GoToX == 51 && u.GoToY == 111);
		Assert.True(index >= 0);
		var expected = Assert.Single(second.Unit, u => u.ID == first.Unit[index].ID);
		var save = ImportCiv3.ImportSav(first, _ => PathUtils.defaultPediaIconsPath, _ => PathUtils.defaultCivilopediaTextPath);
		var game = save.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		game.onGameCreation();
		bool animations = EngineStorage.animationsEnabled;
		try {
			EngineStorage.animationsEnabled = false;
			// The AI workers have road orders in B. Two advance one step and
			// one starts building on its present square before continuing.
			var builders = Enumerable.Range(0, first.Unit.Length)
				.Where(i => first.Unit[i].Order == UnitOrder.RoadTo).ToList();
			Assert.Equal(3, builders.Count);
			foreach (int i in builders) {
				var builder = game.mapUnits[i];
				var following = Assert.Single(second.Unit, u => u.ID == first.Unit[i].ID);
				Assert.Equal(MapUnit.AutomationMode.RoadTo, builder.automation);
				if (!builder.movementPoints.canMove) builder.OnBeginTurn();
				await builder.PerformBusyAction();
				Assert.Same(game.map.tileAt(following.X, following.Y), builder.location);
				Assert.Same(game.map.tileAt(following.GoToX, following.GoToY), builder.automationTarget);
				Assert.Same(following.WorkerJob < 0 ? null : game.Terraforms[following.WorkerJob], builder.WorkerJob);
			}
			// The scout reaches its orders' endpoint with movement left.
			// In C it is no longer automated and has no onward destination.
			int scoutIndex = Array.FindIndex(first.Unit, u => u.OwnerID == 1 && u.GoToX == 28 && u.GoToY == 132);
			Assert.True(scoutIndex >= 0);
			var scout = game.mapUnits[scoutIndex];
			var arrived = Assert.Single(second.Unit, u => u.ID == first.Unit[scoutIndex].ID);
			await scout.PerformBusyAction();
			Assert.Same(game.map.tileAt(arrived.X, arrived.Y), scout.location);
			Assert.True(scout.movementPoints.canMove);
			Assert.Equal(arrived.IsAutomated, scout.isAutomated);
			Assert.Null(scout.automationTarget);

			var worker = game.mapUnits[index];
			Assert.Same(game.map.tileAt(55, 107), worker.location);
			await worker.PerformBusyAction();
			Assert.Same(game.map.tileAt(expected.X, expected.Y), worker.location);
			Assert.Same(game.map.tileAt(expected.GoToX, expected.GoToY), worker.automationTarget);
			Assert.Null(worker.WorkerJob);
			var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
			EngineStorage.InitializeGameDataForTests(loaded);
			var resumed = loaded.GetUnit(worker.id);
			await resumed.PerformBusyAction();
			Assert.Same(loaded.map.tileAt(expected.X, expected.Y), resumed.location);
			resumed.OnBeginTurn();
			await resumed.PerformBusyAction();
			Assert.Same(loaded.map.tileAt(expected.GoToX, expected.GoToY), resumed.location);
			Assert.Null(resumed.WorkerJob);
			Assert.False(resumed.isAutomated);
		} finally {
			EngineStorage.animationsEnabled = animations;
			EngineStorage.messagesToUI.Clear();
		}
	}

	// Compare the transport modes without changing the running trade network.
	private static HashSet<Tile> RoadAccess(Player player, Tile start) {
		var reached = new HashSet<Tile> { start };
		var queue = new Queue<Tile>();
		queue.Enqueue(start);
		while (queue.TryDequeue(out var here)) {
			foreach (Tile next in here.neighbors.Values) {
				if (!Tile.IsTileValid(next) || next.IsWater() || !next.IsRoaded()) continue;
				var owner = next.OwningPlayer();
				if (owner != null && owner != player && PlayerRelationship.AtWar(owner, player)) continue;
				if (reached.Add(next)) queue.Enqueue(next);
			}
		}
		return reached;
	}

	// Recalculate the same cities with GAME instead of LEAD difficulty.
	// Restore the player's rates before computing any other comparisons.
	private static Dictionary<City, (int gold, int waste)> GlobalLosses(Player player, C7GameData.GameData game) {
		int? saved = player.corruptionDifficultyIndex;
		try {
			player.corruptionDifficultyIndex = -1;
			player.DoCorruptionCalculations(game);
			return player.cities.ToDictionary(c => c, c =>
				(c.CurrentCommerceYieldRaw().corrupted, c.CurrentProductionYield().corrupt));
		} finally {
			player.corruptionDifficultyIndex = saved;
			player.DoCorruptionCalculations(game);
		}
	}

	// A different tie break can only help if both cities still have the
	// right losses after exchanging ranks. Probe a pair without changing
	// the saved order, worked tiles, trade network or palace locations.
	private static (int gold, int waste) ProbeLosses(City city, C7GameData.GameData game, int rank, bool celebrate) {
		int currentRank = city.rankIndex;
		bool currentCelebration = city.celebratingWeLoveTheKingDay;
		try {
			city.rankIndex = rank;
			city.celebratingWeLoveTheKingDay = celebrate;
			city.CalculateCorruption(game);
			return (city.CurrentCommerceYieldRaw().corrupted, city.CurrentProductionYield().corrupt);
		} finally {
			city.rankIndex = currentRank;
			city.celebratingWeLoveTheKingDay = currentCelebration;
			city.CalculateCorruption(game);
		}
	}

	// Rebuild the support bill from raw units, residents and rules, independent
	// of imported player lists. This is a rules check, not a recorded debit.
	private static int SupportFromSave(QueryCiv3.SavData raw, int slot, bool human) {
		var leader = raw.Lead[slot];
		var government = raw.Bic.Govt[leader.Government];
		if (government.FreeUnits == -1) return 0;
		var difficulty = raw.Bic.Diff[raw.Game.DifficultyID];
		var rules = raw.Bic.Rule[0];
		int paid = raw.Unit.Count(u => u.OwnerID == slot && u.Nationality == leader.RaceID
			&& raw.Bic.Prto[u.UnitType].RequireSupport != 0);
		paid -= government.FreeUnits;
		if (!human) paid -= difficulty.AdditionalFreeSupport;
		for (int i = 0; i < raw.City.Length; i++) {
			if (raw.City[i].Owner != slot) continue;
			int size = raw.CityCtzn[i].Length;
			paid -= size <= rules.MaximumLevel1CitySize ? government.FreeUnitsPerTown
				: size <= rules.MaximumLevel2CitySize ? government.FreeUnitsPerCity : government.FreeUnitsPerMetropolis;
			if (!human) paid -= difficulty.UnitSupportBonusForEachSettlement;
		}
		return Math.Max(0, paid) * government.UnitCost;
	}

	[SkippableFact]
	public void CompareStoredYieldsAndHistory() {
		string output = Environment.GetEnvironmentVariable("OC3_SNAPSHOT_LOG");
		Skip.If(string.IsNullOrWhiteSpace(output), "Set OC3_SNAPSHOT_LOG to a new TSV file.");
		string folder = Environment.GetEnvironmentVariable("OC3_SAVES")
			?? Path.Combine(QueryCiv3.Civ3Location.GetCiv3Path(), "Conquests", "Saves");
		using var log = new StreamWriter(File.Open(output, FileMode.CreateNew, FileAccess.Write));
		log.WriteLine("file turn owner x y rank distance connected gov grossGold gold calcGold grossShields waste calcWaste mood calcMood maintenance calcMaintenance corruption optimal power calcPower cities techs treasury strength population tiles units baseG baseS percent police lux loadedMood capital wltkd slot first palace center route capRoute human mapOCN difficultyOCN reducers centers wasteRate nominalMaintenance chargesUpkeep transition roadAccess globalGold globalWaste tourist netGold science calcScience taxes calcTaxes luxGold calcLuxGold supportFromRules calcSupport rankPeers rankSwapMatch celebrationMatch celebrationRegression food calcFood eaten calcEaten surplus calcSurplus culture calcCulture accumulated calcAccumulated disorder resisting netShields calcNetShields histVP liveVP".Replace(' ', '\t'));
		int number = 0;
		var rules = QueryCiv3.Util.ReadFile(PathUtils.defaultBicPath);
		foreach (var file in Saves(folder)) {
			number++;
			var raw = new QueryCiv3.SavData(QueryCiv3.Util.ReadFile(file), rules);
			var save = ImportCiv3.ImportSav(file, PathUtils.defaultBicPath, _ => PathUtils.defaultPediaIconsPath,
				_ => PathUtils.defaultCivilopediaTextPath);
			var game = save.ToGameData(fixture.behaviors);
			EngineStorage.InitializeGameDataForTests(game);
			game.onGameCreation();
			CheckSavedTurn(raw, game);
			TechEffectsTest.CheckConquestsRules(raw.Bic, game);
			var checkpoint = SaveGame.FromGameData(game).Clone();
			var powers = new Demographics.PowerTable(game);
			foreach (var p in game.players.Where(p => p.cities.Count > 0)) {
				int estimate = powers.For(p);
				var sample = game.history?.GetValueOrDefault(p.id.ToString())?.LastOrDefault();
				int power = sample?.Power ?? 0;
				int tiles = game.map.tiles.Count(t => t.OwningPlayer() == p);
				var capital = p.cities.FirstOrDefault(k => k.IsCapital());
				var global = GlobalLosses(p, game);
				int? supportFromRules = null;
				int support = p.TotalUnitsAllowedUnitsAndSupportCostRaw().Item3;
				var origin = (capital ?? p.cities[0]).location;
				var roads = RoadAccess(p, origin);
				var byDistance = p.cities.ToLookup(c => c.location.RankDistanceTo(origin));
				foreach (var c in p.cities) {
					var t = c.location;
					int index = Array.FindIndex(raw.City, a => a.X == t.XCoordinate && a.Y == t.YCoordinate);
					Assert.True(index >= 0);
					var r = raw.City[index];
					Assert.Equal(raw.Bic.Govt[raw.Lead[r.Owner].Government].RequiresMaintenance != 0,
						p.government.ChargesBuildingUpkeep);
					supportFromRules ??= SupportFromSave(raw, r.Owner, p.isHuman);
					var prod = c.CurrentProductionYield();
					int Route(Tile a) => raw.Tile[game.map.tiles.IndexOf(a)].TradeGroup(r.Owner);
					// CITY's luxury allocation excludes the happiness of specialists.
					var v = c.CurrentCommerceYieldRaw();
					string Faces() => string.Join(",", Enumerable.Range(0, 3).Select(i => c.residents.Count(x => x.IsLaborer && (int)x.mood == i)));
					string loaded = Faces();
					c.RecalculateCitizenMoods(game);
					var moods = Enumerable.Range(0, 3);
					var expected = string.Join(",", moods.Select(i => raw.CityCtzn[index].Count(x => x.Type == i)));
					var actual = Faces();
					Assert.Equal(expected, loaded);
					int shields = t.ProductionYield(c, c.itemBeingProduced).yield + c.residents.Where(x => x.tileWorked != Tile.NONE)
						.Sum(x => x.tileWorked.ProductionYield(c, c.itemBeingProduced).yield);
					var peers = byDistance[t.RankDistanceTo(origin)];
					bool swapMatch = false;
					var stored = (r.CorruptGoldPerTurn, r.CorruptShieldsPerTurn);
					bool mismatch = stored != (v.corrupted, prod.corrupt);
					bool celebrationMatch = false, celebrationRegression = false;
					if (mismatch || c.celebratingWeLoveTheKingDay) {
						var toggled = ProbeLosses(c, game, c.rankIndex, !c.celebratingWeLoveTheKingDay);
						celebrationMatch = mismatch && toggled == stored;
						celebrationRegression = !mismatch && toggled != stored;
					}
					if (mismatch) {
						foreach (var peer in peers) {
							if (peer == c || ProbeLosses(c, game, peer.rankIndex, c.celebratingWeLoveTheKingDay) != stored)
								continue;
							var other = raw.City.First(a => a.X == peer.location.XCoordinate && a.Y == peer.location.YCoordinate);
							if (ProbeLosses(peer, game, c.rankIndex, peer.celebratingWeLoveTheKingDay)
									== (other.CorruptGoldPerTurn, other.CorruptShieldsPerTurn)) {
								swapMatch = true;
								break;
							}
						}
					}
					if (mismatch || c.celebratingWeLoveTheKingDay)
						Assert.Equal((v.corrupted, prod.corrupt), (c.CurrentCommerceYieldRaw().corrupted, c.CurrentProductionYield().corrupt));
					log.WriteLine(string.Join("\t", new object[] { number, game.turn, r.Owner, r.X, r.Y, c.rankIndex,
						p.citiesWithCorruptionWonders.Select(k => k.location.RankDistanceTo(t)).DefaultIfEmpty(-1).Min(), game.GetTradeNetwork().ConnectedToCapital(p, c),
						p.government.corruptionType, r.CommercePerTurn, r.CorruptGoldPerTurn, v.corrupted, r.ShieldsPerTurn,
						r.CorruptShieldsPerTurn, prod.corrupt, expected, actual, r.MaintenanceGPT, c.MaintenanceCostsRaw(),
						c.corruption, p.GetAdjustedOptimalCityNumber(game), power, estimate, p.cities.Count,
						p.knownTechs.Count, p.gold, p.CalculateMilitaryStrength(), p.cities.Sum(x => x.residents.Count), tiles, p.units.Count,
						c.TileCommerce(p.government), shields, p.PersonalDifficulty(game).CorruptionPercentage,
						c.PoliceReduction(), c.GetLuxuries(game).Count, loaded, c.IsCapital(), c.celebratingWeLoveTheKingDay,
						r.ID, index == Array.FindIndex(raw.City, a => a.Owner == r.Owner),
						c.ActiveBuildings().Any(b => b.isCenterOfEmpire), t.CommerceYield(c).yield, Route(t), capital == null ? -2 : Route(capital.location),
						p.isHuman, game.map.optimalNumberOfCities, p.PersonalDifficulty(game).PercentageOfOptimalCities,
						c.ActiveBuildings().Count(b => b.reducesCorruption), p.citiesWithCorruptionWonders.Count, c.waste,
						c.NominalMaintenance(p.government), p.government.ChargesBuildingUpkeep, p.government.transitionType, roads.Contains(t),
						global[c].gold, global[c].waste, WonderEffects.TouristCommerce(c),
						r.UncorruptGoldPerTurn, r.ScienceGoldPerTurn, v.beakers, r.TreasuryGoldPerTurn, v.taxes,
						r.LuxuryGoldPerTurn, v.happiness - c.residents.Sum(x => x.citizenType.Luxuries),
						supportFromRules, support, peers.Count() - 1, swapMatch, celebrationMatch, celebrationRegression,
						r.FoodPerTurn, c.CurrentFoodYield(), r.FoodPerTurnForPopulation, c.FoodConsumedPerTurn(),
						r.ExcessFoodPerTurn, c.FoodGrowthPerTurn(), r.CulturePerTurn, c.GetCulturePerTurn(),
						r.GetCulturePerLeader()[r.Owner], c.GetCulture(), r.CivilDisorder, c.ResisterCount(),
						r.ShieldsPerTurn - r.CorruptShieldsPerTurn, prod.useful,
						raw.Game.VictoryLocations ? sample?.VP : null, p.victoryPoints }
						.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture))));
				}
			}
			var resumed = checkpoint.ToGameData(fixture.behaviors);
			EngineStorage.InitializeGameDataForTests(resumed);
			resumed.onGameCreation();
			CheckSavedTurn(raw, resumed);
			Assert.Equal(Deals(game), Deals(resumed));
		}
		Assert.True(number > 0);
	}
}
